using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class InventoryService
{
    /// <summary>Identifies counts that must hide expected stock from the operator.</summary>
    private static bool BlindCount(StockDocument doc) =>
        doc.Kind == "count" && doc.Scope?.StartsWith("blind:",StringComparison.Ordinal) == true;
    /// <summary>Extracts the physical count scope independently of blind-count mode.</summary>
    private static string? CountScope(StockDocument doc) => BlindCount(doc) ? doc.Scope![6..] : doc.Scope;

    private sealed record Freeze(string? Scope, Guid? Category, HashSet<Guid> Variants);
    private readonly Dictionary<(Guid Warehouse, Guid Source), Freeze[]> freezes = [];

    /// <summary>Read and decode frozen counts once per source document under the stock lock.</summary>
    private async Task EnsureUnlocked(Position position, Guid source)
    {
        var key = (position.Warehouse.Id, source);
        if (!freezes.TryGetValue(key, out var locks))
        {
            var rows = await Stock<StockDocument>().Where(d => d.WarehouseId == position.Warehouse.Id &&
                d.Id != source && d.Kind == "count" && (d.Status == "counting" || d.Status == "pending_approval") &&
                d.Freeze).ToListAsync(Ct);
            freezes[key] = locks = rows.Select(d => new Freeze(CountScope(d), d.CategoryId,
                Parse<Line>(d.Lines).Select(l => l.VariantId).ToHashSet())).ToArray();
        }
        if (locks.Any(d => d.Scope == "full" || d.Scope == "category" && d.Category == position.Product.CategoryId ||
            d.Variants.Contains(position.Variant.Id))) throw Conflict("inventory_locked");
    }

    /// <summary>Applies a stock count transition and reconciles differences at posting.</summary>
    private async Task Count(StockDocument doc, Warehouse w, string action, Command? input)
    {
        var lines = Parse<Line>(doc.Lines).ToList();
        if (action == "start" && doc.Status == "open")
        {
            if (await Stock<StockDocument>().AnyAsync(d => d.WarehouseId == w.Id && d.Kind == "count" &&
                (d.Status == "counting" || d.Status == "pending_approval"), Ct)) throw Conflict("inventory_locked");
            if (CountScope(doc) != "selected")
            {
                var variants = await (from v in Rows<Variant>() join p in Rows<Product>() on v.ProductId equals p.Id
                    where p.ControlsStock && (CountScope(doc) == "full" || p.CategoryId == doc.CategoryId)
                    select new { v.Id, v.ProductId }).ToListAsync(Ct);
                foreach (var v in variants) lines.Add(new Line(Ids.New(), v.ProductId, v.Id, 0, []));
            }
            var expected = await Stock<StockBalance>().Where(b => b.WarehouseId == w.Id)
                .ToDictionaryAsync(b => b.VariantId, b => b.Quantity, Ct);
            lines = lines.Select(x => x with { Expected = expected.GetValueOrDefault(x.VariantId) }).ToList();
            doc.Status = "counting";
            doc.StartedAt = UtcNow;
        }
        else if (action == "items" && doc.Status == "counting" && input != null)
        {
            foreach (var item in Items(input))
            {
                if (item.CountedQuantity is not decimal qty) throw Invalid("countedQuantity");
                var pos = await PositionFor(w, item.ProductId, item.VariantId);
                if (qty != 0) CheckQuantity(pos, qty);
                var index = lines.FindIndex(x => x.VariantId == pos.Variant.Id);
                if (index < 0) throw Invalid("productId");
                lines[index] = lines[index] with { Counted = qty, CountedAt = UtcNow, CountedBy = db.Scope.ActorId,
                    Lots = item.Lots ?? [] };
            }
        }
        else if (action == "submit" && doc.Status == "counting" && BlindCount(doc))
        {
            if (lines.Count == 0 || lines.Any(x => x.Counted == null)) throw Conflict("incomplete_count");
            if (input?.Notes?.Trim() is not { Length: >= 5 and <= 500 } reason) throw Invalid("notes");
            doc.Notes = reason;
            doc.Status = "pending_approval";
        }
        else if (action == "recount" && doc.Status == "pending_approval")
        {
            Require("stock.adjust");
            lines = lines.Select(x => x with { Counted = null, CountedAt = null, CountedBy = null, Lots = [] }).ToList();
            doc.Status = "counting";
        }
        else if ((action == "close" && doc.Status == "counting" && !BlindCount(doc)) ||
            (action == "approve" && doc.Status == "pending_approval" && BlindCount(doc)))
        {
            if (action == "approve") Require("stock.adjust");
            foreach (var line in lines.Where(x => x.Counted.HasValue && x.Counted != x.Expected))
            {
                var pos = await PositionFor(w, line.ProductId, line.VariantId);
                var delta = line.Counted!.Value - line.Expected!.Value;
                await Move(pos, delta, null, "inventory", doc.Id, "count", line.Lots, doc.Notes);
            }
            doc.Status = "closed";
            doc.CompletedAt = UtcNow;
        }
        else throw Conflict();
        doc.Lines = Serialize(lines);
    }
}
