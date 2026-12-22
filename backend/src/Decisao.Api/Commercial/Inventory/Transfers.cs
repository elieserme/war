using Decisao.Domain;
using Decisao.Domain.Inventory;

namespace Decisao.Api.Commercial;

internal sealed partial class InventoryService
{
    /// <summary>Applies shipment and receipt transitions across the transfer warehouses.</summary>
    private async Task Transfer(StockDocument doc, Warehouse from, string action, Command? input)
    {
        var to = await SiteFor(doc.DestinationId!.Value);
        var local = from.StoreId == to.StoreId;
        var lines = Parse<Line>(doc.Lines);
        if (doc.Status == "draft" && action == (local ? "complete" : "dispatch"))
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var source = await PositionFor(from, line.ProductId, line.VariantId);
                var sent = await Move(source, -line.Quantity, null, "transfer_out", doc.Id, "transfer",
                    line.Lots, doc.Notes, internalTransfer: local);
                var batches = Parse<Batch>(sent.Lots);
                if (local)
                {
                    var target = await PositionFor(to, line.ProductId, line.VariantId);
                    await Move(target, line.Quantity, sent.UnitCost, "transfer_in", doc.Id, "transfer",
                        batches, doc.Notes, internalTransfer: true);
                }
                lines[i] = line with { Lots = batches, UnitCost = sent.UnitCost, Received = local ? line.Quantity : 0 };
            }
            doc.StartedAt = DateTime.UtcNow;
        }
        else if (action is ("receive" or "loss") && !local && doc.Status is ("in_transit" or "completed") && input != null)
        {
            // Each receipt has its own stable operation ID, including partial deliveries.
            if (input.Id == null) throw Invalid("id");
            var loss = action == "loss";
            if (loss)
            {
                Require("stock.adjust");
                if (input.Notes?.Trim() is not { Length: >= 5 and <= 500 }) throw Invalid("notes");
            }
            var operation = loss ? "transfer_loss" : "receipt";
            var receipt = input with { Reference = doc.Id.ToString(), WarehouseId = to.Id };
            if (await Replay(operation, receipt) != null) return;
            if (doc.Status == "completed") throw Conflict();
            var record = await NewDoc(operation, receipt, to.Id, "completed");
            var details = new List<Line>();
            foreach (var item in Items(input))
            {
                var pos = await PositionFor(to, item.ProductId, item.VariantId);
                var index = Array.FindIndex(lines, x => x.VariantId == pos.Variant.Id);
                if (index < 0) throw Invalid("variantId");
                var line = lines[index];
                var qty = await Units(pos, item);
                if (item.ExpectedPending.HasValue && item.ExpectedPending != line.Quantity-line.Received-line.Lost)
                    throw Conflict("stale_pending");
                if (qty > line.Quantity - line.Received - line.Lost) throw Conflict("excess_receipt");
                var batches = Slice(line.Lots, line.Received + line.Lost, qty);
                details.Add(new Line(Ids.New(),item.ProductId,pos.Variant.Id,qty,batches,line.UnitCost));
                if (loss)
                {
                    // Dispatch already removed the units from the origin.
                    if (batches.Length > 0 && (item.Lots == null ||
                        !batches.Select(x => (x.Code,x.Quantity)).SequenceEqual(item.Lots.Select(x =>
                            x == null ? throw Invalid("lots") : (x.Code,x.Quantity))))) throw Invalid("lots");
                    lines[index] = line with { Lost = line.Lost + qty, Notes = input.Notes!.Trim() };
                    continue;
                }
                await Move(pos, qty, line.UnitCost, "transfer_in", doc.Id, "transfer", batches, doc.Notes);
                lines[index] = line with { Received = line.Received + qty };
            }
            record.Lines = Serialize(details);
            record.CompletedAt = DateTime.UtcNow;
        }
        else throw Conflict();
        doc.Lines = Serialize(lines);
        doc.Status = lines.All(x => x.Received + x.Lost == x.Quantity) ? "completed" : "in_transit";
        if (doc.Status == "completed") doc.CompletedAt = DateTime.UtcNow;
    }

    /// <summary>Selects a quantity range from the original batch allocation for partial transfers.</summary>
    private static Batch[] Slice(Batch[] lines, decimal offset, decimal quantity)
    {
        if (quantity <= 0) return [];
        var result = new List<Batch>();
        foreach (var lot in lines)
        {
            if (offset >= lot.Quantity) { offset -= lot.Quantity; continue; }
            var take = Math.Min(lot.Quantity - offset, quantity);
            result.Add(lot with { Quantity = take });
            offset = 0;
            quantity -= take;
            if (quantity == 0) break;
        }
        return result.ToArray();
    }
}
