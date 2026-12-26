using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public sealed record StockLine(
    Guid ProductId,
    decimal Quantity,
    decimal? UnitCost = null,
    string? Notes = null,
    IReadOnlyList<LotQty>? Lots = null);

public sealed record StockMoveSource(
    string Reason,
    string? SourceType = null,
    Guid? SourceId = null,
    Guid? ReversalOf = null,
    bool LotsOptional = false);

public sealed record StockMovedResult(Guid MovementId, decimal UnitCost, decimal BalanceAfter = 0m);

public static partial class StockService
{
    public const string DirectionIn = "in";
    public const string DirectionOut = "out";

    private static string FormatTrimmed(decimal value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);

    public static async Task<StockMovedResult?[]> MoveLinesAsync(
        DbWriteTx tx,
        Guid warehouseId,
        string direction,
        StockMoveSource source,
        IReadOnlyList<StockLine> lines,
        bool allowNegative,
        CancellationToken ct,
        IReadOnlyDictionary<Guid, ProductStockInfo>? validatedProducts = null)
    {
        var moved = new StockMovedResult?[lines.Count];
        if (lines.Count == 0) return moved;

        var products = validatedProducts ?? await LoadProductsAsync(tx, lines.Select(l => l.ProductId), ct);

        var orderedIndices = Enumerable.Range(0, lines.Count)
            .OrderBy(i => lines[i].ProductId)
            .ToArray();

        var stockedIds = new List<Guid>(lines.Count);
        foreach (var i in orderedIndices)
        {
            var line = lines[i];
            if (!products.TryGetValue(line.ProductId, out var product))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
            if (!product.IsStocked)
                continue;
            if (line.Quantity <= 0m)
                throw ProblemException.Invalid($"items[{i}].quantity", "A quantidade deve ser maior que zero.");
            CheckLots(product, line.Quantity, line.Lots ?? [], required: !source.LotsOptional, $"items[{i}].lots");
            stockedIds.Add(product.Id);
        }

        if (stockedIds.Count == 0)
            return moved;

        if (direction == DirectionOut && !allowNegative)
            allowNegative = await IsNegativeStockAllowedAsync(tx, ct);

        var balances = await LockBalancesAsync(tx, stockedIds, warehouseId, ct);
        var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (direction == DirectionOut) await ReservedLots.CheckAsync(tx, warehouseId, lines, false, ct);
        var entriesForAvgCost = new Dictionary<Guid, decimal>();
        var lotWorks = new List<LotMovement>();

        var batch = new StockMovementBatch(stockedIds.Count);

        foreach (var i in orderedIndices)
        {
            var line = lines[i];
            var product = products[line.ProductId];
            if (!product.IsStocked) continue;

            var balance = balances[product.Id];
            var qty = Scale(line.Quantity, 4);

            if (direction == DirectionOut && !allowNegative && balance.Available < qty)
            {
                shortages[$"items[{i}]"] =
                [
                    $"{product.Sku}: disponível {FormatTrimmed(balance.Available)}, necessário {FormatTrimmed(qty)}."
                ];
                continue;
            }

            var (nextQty, nextAvg, unitCost) = ComputeMovement(balance.Quantity, balance.AverageCost, direction, qty, line.UnitCost);
            if (direction == DirectionOut && source.SourceType == "purchase_return")
            {
                unitCost = line.UnitCost!.Value;
                nextAvg = AverageAfterReturn(balance, qty, unitCost, nextQty);
            }
            balance.Quantity = nextQty;
            balance.AverageCost = nextAvg;

            var movementId = Guid.CreateVersion7();
            batch.Add(movementId, balance, qty, unitCost, line.Notes);
            moved[i] = new StockMovedResult(movementId, unitCost, balance.Quantity);
            if (product.IsTracked && line.Lots is { Count: > 0 })
                lotWorks.Add(new LotMovement(i, product, movementId, line.Lots));
            if (direction == DirectionIn)
                entriesForAvgCost[product.Id] = balance.AverageCost;
        }

        if (shortages.Count > 0)
            throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais itens não têm saldo disponível.", shortages);

        await batch.WriteAsync(tx, warehouseId, direction, source, balances.Values, ct);

        // Warehouse balances alone cannot serialize a serial number entering two warehouses.
        // Take the product locks before looking up lots and hold them through cost aggregation.
        var entryIds = entriesForAvgCost.Keys.ToArray();
        if (entryIds.Length > 0)
            await LockEntryProductsAsync(tx, entryIds, ct);

        if (lotWorks.Count > 0)
            await MoveLotsAsync(tx, warehouseId, direction, lotWorks, allowNegative, ct);

        if (entryIds.Length > 0)
            await RecomputeProductAverageCostsAsync(tx, entryIds, entriesForAvgCost, ct);

        return moved;
    }
}
