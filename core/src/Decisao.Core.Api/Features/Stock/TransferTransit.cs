using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockDocumentsEndpoints
{
    private static void MapTransitRoutes(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/stock/transfers/{id:guid}").WithTags("StockTransfers");
        group.MapPost("/dispatch", TransitAsync).WithSummary("Dispatch stock to another store").Produces<JsonObject>();
        group.MapPost("/receive", TransitAsync).WithSummary("Receive items in transit").Produces<JsonObject>();
        group.MapPost("/loss", TransitAsync).WithSummary("Record a loss in transit").Produces<JsonObject>();
    }

    private static decimal Value(ChildRow row, string field) =>
        row.Get(TransferSpec.Children[0], field) is decimal value ? value : 0m;

    private static decimal Pending(ChildRow row) => Value(row, "quantity") - Value(row, "received") - Value(row, "lost");

    internal static List<LotQty> Slice(IEnumerable<LotQty> lots, decimal offset, decimal length)
    {
        var taken = new List<LotQty>();
        foreach (var lot in lots)
        {
            if (offset >= lot.Quantity) { offset -= lot.Quantity; continue; }
            var quantity = Math.Min(length, lot.Quantity - offset);
            if (quantity <= 0) break;
            taken.Add(lot with { Quantity = quantity });
            length -= quantity;
            offset = 0;
        }
        return taken;
    }

    private static void PresentTransit(CrudRecord record, JsonObject view)
    {
        if (view["items"] is not JsonArray items) return;
        for (var i = 0; i < items.Count; i++)
        {
            var row = record.Children[0][i];
            var amount = record.GetString("status") == "in_transit" ? Pending(row) : 0m;
            var item = items[i]!.AsObject();
            item.Remove("dispatchCost");
            item["inTransit"] = amount.ToString("F4", CultureInfo.InvariantCulture);
            var lots = StockService.ItemLots(TransferSpec.Children[0], row);
            item["pendingLots"] = JsonNode.Parse(StockService.LotsJson(Slice(lots, Value(row, "quantity") - amount, amount)));
        }
    }

    private static async Task<IResult> TransitAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, TransferGuard, ct);
        var action = ctx.Request.Path.Value!.TrimEnd('/').Split('/')[^1].ToLowerInvariant();
        var loss = action == "loss";
        if (loss) caller.Require("stock.adjust");
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId,
            TransferSpec, id, true, ct) ?? throw ProblemException.NotFound();
        var from = existing.GetGuid("fromWarehouseId")!.Value;
        var to = existing.GetGuid("toWarehouseId")!.Value;
        var origin = await CheckWarehouseAsync(tx, caller, from, ct);
        var destination = await CheckWarehouseAsync(tx, caller, to, ct);
        if (origin == destination) throw ProblemException.Conflict("local_transfer", "Conclua a transferência local.");
        var transfer = existing.Clone();
        var spec = TransferSpec.Children[0];
        var rows = transfer.Children[0];
        var status = transfer.GetString("status")!;
        OperationReceipt? receipt = null;
        if (action == "dispatch")
        {
            if (status == "in_transit" || status == "completed")
                return Results.Text(GenericCrudEngine.PresentRecord(caller, transfer).ToJsonString(), "application/json");
            if (status != "draft") throw GenericCrudEngine.InvalidDocumentStatus(status, "expedir");
            await StockService.CheckItemLotsAsync(tx, transfer, 0, true, ct);
            var lines = rows.Select(row => new StockLine((Guid)row.Get(spec, "productId")!,
                Value(row, "quantity"), Lots: StockService.ItemLots(spec, row))).ToArray();
            var balances = await StockService.LockBalancesAsync(tx, lines.Select(l => l.ProductId), from, ct);
            if (lines.Any(l => balances[l.ProductId].Available < l.Quantity))
                throw ProblemException.Conflict("insufficient_stock", "Saldo insuficiente.");
            var moved = await StockService.MoveLinesAsync(tx, from, StockService.DirectionOut,
                new("transfer_out", "stock_transfer", id), lines, false, ct);
            for (var i = 0; i < rows.Count; i++)
                rows[i].Set(spec, "dispatchCost", moved[i]?.UnitCost ?? throw ProblemException.Invalid("items", "Produto sem estoque."));
            transfer.Set("status", "in_transit");
        }
        else
        {
            var body = await GenericCrudEngine.ReadJsonObjectAsync(ctx, ct);
            receipt = new(caller, OperationReceipt.Id(body), "transfer_" + action, id, body);
            if (await receipt.ReplayAsync(tx, ct) is { } prior) return prior;
            if (status != "in_transit") throw GenericCrudEngine.InvalidDocumentStatus(status, "receber");
            var reason = loss ? OperationReceipt.Reason(body) : null;
            var lines = new List<StockLine>();
            var seen = new HashSet<Guid>();
            foreach (var item in OperationReceipt.Lines(body))
            {
                var product = OperationReceipt.Id(item, "productId");
                var row = rows.FirstOrDefault(r => (Guid)r.Get(spec, "productId")! == product);
                if (row == null || !seen.Add(product) || item["variantId"] != null)
                    throw ProblemException.Invalid("productId", "Item inválido ou duplicado.");
                var quantity = OperationReceipt.Number(item, "quantity");
                if (quantity <= 0 || quantity > Pending(row) || OperationReceipt.Number(item, "expectedPending") != Pending(row))
                    throw ProblemException.Conflict("pending_changed", "Saldo em trânsito alterado.");
                var lots = Slice(StockService.ItemLots(spec, row), Value(row, "quantity") - Pending(row), quantity);
                if (loss && !lots.Select(l => (l.Code, l.Quantity)).SequenceEqual(
                    StockService.LotsOf(item["lots"], "lots").Select(l => (l.Code, l.Quantity))))
                    throw ProblemException.Conflict("pending_changed", "Lotes em trânsito alterados.");
                var field = loss ? "lost" : "received";
                row.Set(spec, field, Value(row, field) + quantity);
                lines.Add(new(product, quantity, Value(row, "dispatchCost"), Lots: lots));
            }
            if (loss)
            {
                await tx.AuditAsync("TransferLoss", OperationReceipt.Id(body), AuditRevType.Create,
                    new JsonObject { ["transferId"] = id, ["notes"] = reason, ["items"] = body["items"]!.DeepClone() }.ToJsonString(), ct);
            }
            else
            {
                var moved = await StockService.MoveLinesAsync(tx, to, StockService.DirectionIn,
                    new("transfer_in", "stock_transfer", id), lines, false, ct);
                if (moved.Any(m => m == null)) throw ProblemException.Conflict("product_changed", "Confira os produtos.");
            }
            if (rows.All(r => Pending(r) == 0))
            {
                transfer.Set("status", "completed");
                transfer.Set("completedAt", tx.Now);
            }
        }
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, transfer, ct);
        var result = GenericCrudEngine.PresentRecord(caller, transfer);
        if (receipt != null) return await receipt.FinishAsync(tx, result, ct);
        await tx.CommitAsync(ct);
        return Results.Text(result.ToJsonString(), "application/json");
    }
}
