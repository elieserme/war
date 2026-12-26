using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> CreateAdjustmentAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var (warehouseId, reason, parsedItems) = await ReadAdjustmentAsync(ctx, ct);
        caller.Require("stock.adjust");

        var adjustmentId = Guid.CreateVersion7();
        var madeIds = new List<Guid>();

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            await StockService.RequireWarehouseAsync(tx, warehouseId, "warehouseId", ct);
            var productMap = await StockService.LoadProductsAsync(tx, parsedItems.Select(p => p.ProductId), ct);

            // Deterministic ordering by ProductId to prevent deadlocks
            var ordered = parsedItems.OrderBy(p => p.ProductId).ThenBy(p => p.Index).ToList();
            var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);

            foreach (var item in ordered)
            {
                var field = $"items[{item.Index}]";
                if (!productMap.TryGetValue(item.ProductId, out var product))
                    throw ProblemException.Invalid($"{field}.productId", "Produto não encontrado.");
                if (!product.IsStocked)
                    throw ProblemException.Invalid($"{field}.productId", $"{product.Sku} não controla estoque.");

                var direction = reason switch
                {
                    "loss" or "internal_use" => StockService.DirectionOut,
                    "initial" => StockService.DirectionIn,
                    _ => item.Direction ?? string.Empty
                };

                if (!string.IsNullOrEmpty(item.Direction) && !string.IsNullOrEmpty(direction) && item.Direction != direction)
                    throw ProblemException.Invalid($"{field}.direction", $"Este motivo só permite {direction}.");

                // Earlier lines can change this product's balance. Only reuse it within one line.
                StockBalanceRow? lockedBalance = null;
                var quantity = item.Quantity;
                if (item.NewQuantity.HasValue)
                {
                    var balances = await StockService.LockBalancesAsync(tx, [product.Id], warehouseId, ct);
                    lockedBalance = balances[product.Id];
                    var currentQty = lockedBalance.Quantity;
                    var diff = item.NewQuantity.Value - currentQty;
                    if (diff == 0m)
                        continue;

                    var byDiff = diff > 0m ? StockService.DirectionIn : StockService.DirectionOut;
                    if (!string.IsNullOrEmpty(direction) && direction != byDiff)
                        throw ProblemException.Invalid($"{field}.newQuantity", $"Este motivo só permite {direction}.");
                    direction = byDiff;
                    quantity = Math.Abs(diff);
                }
                else if (string.IsNullOrEmpty(direction) || !quantity.HasValue)
                {
                    throw ProblemException.Invalid(field, "Informe newQuantity, ou direction e quantity.");
                }

                var unitCost = item.UnitCost;
                if (!unitCost.HasValue && direction == StockService.DirectionIn)
                {
                    var bal = lockedBalance ?? (await StockService.LockBalancesAsync(tx, [product.Id], warehouseId, ct))[product.Id];
                    unitCost = bal.AverageCost > 0m ? bal.AverageCost : product.CostPrice;
                }

                var lots = StockService.LotsOf(item.LotsNode, $"{field}.lots");
                if (!product.IsTracked && lots.Count > 0)
                    throw ProblemException.Invalid($"{field}.lots", $"{product.Sku} não é rastreado por lote ou série.");

                try
                {
                    var source = new StockMoveSource(reason, "manual", adjustmentId, null);
                    var line = new StockLine(product.Id, quantity.Value, unitCost, item.Notes, lots);
                    var moved = await StockService.MoveLinesAsync(
                        tx, warehouseId, direction, source, [line], allowNegative: false, ct, validatedProducts: productMap);
                    if (moved[0] is not null)
                        madeIds.Add(moved[0]!.MovementId);
                }
                catch (ProblemException ex) when (ex.Code == "insufficient_stock")
                {
                    if (ex.FieldErrors is not null && ex.FieldErrors.Count > 0)
                    {
                        foreach (var (k, v) in ex.FieldErrors)
                            shortages[k.Replace("items[0]", field, StringComparison.Ordinal)] = v;
                    }
                    else
                    {
                        shortages[field] = [ex.Detail];
                    }
                }
                catch (ProblemException ex) when (ex.Status == 422 && ex.FieldErrors is not null)
                {
                    var remapped = new Dictionary<string, string[]>(StringComparer.Ordinal);
                    foreach (var (k, v) in ex.FieldErrors)
                        remapped[k.Replace("items[0]", field, StringComparison.Ordinal)] = v;
                    throw new ProblemException(ex.Status, ex.Code, ex.Title, ex.Detail, remapped);
                }
            }

            if (shortages.Count > 0)
                throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Estoque insuficiente para concluir a operação.", shortages);

            await tx.CommitAsync(ct);
        }

        StockMovementItemResponse[] movements = [];
        if (madeIds.Count > 0)
        {
            var (loaded, _) = await QueryMovementsAsync(
                db, caller, null, null, null, string.Empty, string.Empty, string.Empty, null, null, madeIds.ToArray(), null, caller.Can(ProductsEndpoints.ViewCostPermission), ct);
            var byId = loaded.ToDictionary(m => m.Id);
            movements = madeIds.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
        }

        var responseObj = new JsonObject
        {
            ["id"] = adjustmentId.ToString(),
            ["movements"] = JsonSerializer.SerializeToNode(movements, AppJsonContext.Default.StockMovementItemResponseArray)
        };
        return Results.Json(responseObj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }
}
