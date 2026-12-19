using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    private async Task EnsureUnlocked(Position position, Guid source)
    {
        var locks = await Stock<StockDocument>().Where(d => d.WarehouseId == position.Warehouse.Id &&
            d.Id != source && d.Kind == "count" && d.Status == "counting" && d.Freeze).ToListAsync(Ct);
        if (locks.Any(d => d.Scope == "full" || d.Scope == "category" && d.CategoryId == position.Product.CategoryId ||
            Parse<Line>(d.Lines).Any(l => l.VariantId == position.Variant.Id))) throw Conflict("inventory_locked");
    }

    private async Task Count(StockDocument doc, Warehouse w, string action, Command? input)
    {
        var lines = Parse<Line>(doc.Lines).ToList();
        if (action == "start" && doc.Status == "open")
        {
            if (await Stock<StockDocument>().AnyAsync(d => d.WarehouseId == w.Id && d.Kind == "count" &&
                d.Status == "counting", Ct)) throw Conflict("inventory_locked");
            if (doc.Scope != "selected")
            {
                var variants = await (from v in Rows<Variant>() join p in Rows<Product>() on v.ProductId equals p.Id
                    where p.ControlsStock && (doc.Scope == "full" || p.CategoryId == doc.CategoryId)
                    select new { v.Id, v.ProductId }).ToListAsync(Ct);
                foreach (var v in variants) lines.Add(new Line(Ids.New(), v.ProductId, v.Id, 0, []));
            }
            var expected = await Stock<StockBalance>().Where(b => b.WarehouseId == w.Id)
                .ToDictionaryAsync(b => b.VariantId, b => b.Quantity, Ct);
            lines = lines.Select(x => x with { Expected = expected.GetValueOrDefault(x.VariantId) }).ToList();
            doc.Status = "counting";
            doc.StartedAt = DateTime.UtcNow;
        }
        else if (action == "items" && doc.Status == "counting" && input != null)
        {
            foreach (var item in Items(input))
            {
                if (item.CountedQuantity is not decimal qty) throw Invalid("countedQuantity");
                var pos = await PositionFor(w, item.ProductId, item.VariantId);
                if (qty != 0) await CheckQuantity(pos, qty);
                var index = lines.FindIndex(x => x.VariantId == pos.Variant.Id);
                if (index < 0) throw Invalid("productId");
                lines[index] = lines[index] with { Counted = qty, CountedAt = DateTime.UtcNow, CountedBy = db.Scope.ActorId,
                    Lots = item.Lots ?? [] };
            }
        }
        else if (action == "close" && doc.Status == "counting")
        {
            foreach (var line in lines.Where(x => x.Counted.HasValue && x.Counted != x.Expected))
            {
                var pos = await PositionFor(w, line.ProductId, line.VariantId);
                var delta = line.Counted!.Value - line.Expected!.Value;
                await Move(pos, delta, null, "inventory", doc.Id, "count", line.Lots, doc.Notes);
            }
            doc.Status = "closed";
            doc.CompletedAt = DateTime.UtcNow;
        }
        else throw Conflict();
        doc.Lines = Serialize(lines);
    }
}
