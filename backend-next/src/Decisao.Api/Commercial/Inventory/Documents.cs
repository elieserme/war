using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    private static string Permission(string kind) => kind switch
    {
        "transfer" => "stock.transfer", "count" => "stock.inventory", _ => "stock.adjust"
    };
    private object DocumentView(StockDocument doc)
    {
        if (doc.Kind == "review")
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<Command>(doc.Lines)!;
            return new { doc.Id, doc.Status, doc.WarehouseId, doc.CreatedAt, doc.CompletedAt, doc.Reference,
                request.Reason, items = Items(request).Select(x => new { x.ProductId, x.VariantId, x.Direction,
                    quantity = Qty(x.Quantity), newQuantity = Qty(x.NewQuantity), x.PackageId, x.Notes }) };
        }
        var lines = Parse<Line>(doc.Lines);
        return new { doc.Id, doc.Number, code = $"{doc.Kind.ToUpperInvariant()}-{doc.Number:D6}", doc.Status,
            doc.WarehouseId, fromWarehouseId = doc.WarehouseId, toWarehouseId = doc.DestinationId,
            doc.Scope, doc.CategoryId, doc.Notes, doc.CreatedAt, doc.StartedAt, doc.CompletedAt,
            closedAt = doc.CompletedAt, doc.ExpiresAt, doc.Reference, doc.Freeze,
            items = lines.Select(l => new { l.Id, l.ProductId, l.VariantId, quantity = Qty(l.Quantity),
                received = Qty(l.Received), inTransit = Qty(doc.Status == "in_transit" ? l.Quantity - l.Received : 0),
                expectedQuantity = Qty(l.Expected), countedQuantity = Qty(l.Counted), l.CountedAt, l.CountedBy,
                difference = Qty(l.Counted - l.Expected), lots = l.Lots.Select(BatchView) }) };
    }

    private IQueryable<StockDocument> VisibleDocuments(string kind) => Stock<StockDocument>()
        .Where(x => x.Kind == kind && Sites().Any(w => w.Id == x.WarehouseId) &&
            (x.DestinationId == null || Sites().Any(w => w.Id == x.DestinationId)));

    internal async Task<IResult> Documents(string kind, Guid? id = null)
    {
        Require(Permission(kind));
        var query = VisibleDocuments(kind);
        if (id.HasValue) return Results.Ok(DocumentView(await query.SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing()));
        if (Query("status") is string status) query = query.Where(x => x.Status == status);
        if (Filter("warehouseId") is Guid site) query = query.Where(x => x.WarehouseId == site || x.DestinationId == site);
        var page = await StockPage(query.OrderByDescending(x => x.Number));
        return Results.Ok(page.Select(DocumentView));
    }

    internal async Task<IResult> CreateDocument(string kind, Command input)
    {
        Require(Permission(kind));
        await Lock();
        if (await Replay(kind, input) is { } prior) return Results.Ok(DocumentView(prior));
        var w = await SiteFor(kind == "transfer" ? input.FromWarehouseId : input.WarehouseId);
        await Expire(w);
        var status = kind switch { "transfer" => "draft", "count" => "open", _ => "active" };
        var doc = await NewDoc(kind, input, w.Id, status);
        if (kind == "transfer")
        {
            if (input.ToWarehouseId == w.Id) throw Invalid("toWarehouseId");
            doc.DestinationId = (await SiteFor(input.ToWarehouseId)).Id;
        }
        if (kind == "count")
        {
            if (input.Scope is not ("full" or "category" or "selected")) throw Invalid("scope");
            if (input.Scope == "category")
            {
                if (input.CategoryId == null) throw Invalid("categoryId");
                await Reference<Category>(input.CategoryId, "categoryId");
            }
            if (input.Scope != "selected" && input.Items?.Length > 0) throw Invalid("items");
            doc.Scope = input.Scope;
            doc.CategoryId = input.CategoryId;
            doc.Freeze = input.Freeze;
        }
        if (kind is "reservation" or "block")
        {
            doc.ExpiresAt = input.ExpiresAt?.ToUniversalTime();
            if (doc.ExpiresAt <= DateTime.UtcNow) throw Invalid("expiresAt");
        }
        var lines = new List<Line>();
        if (kind != "count" || input.Scope == "selected")
        {
            foreach (var item in Items(input))
            {
                var pos = await PositionFor(w, item.ProductId, item.VariantId);
                if (lines.Any(x => x.VariantId == pos.Variant.Id)) throw Invalid("items");
                var qty = kind == "count" ? 0 : await Units(pos, item);
                var lots = item.Lots ?? [];
                if (lots.Any(x => x == null)) throw Invalid("lots");
                if (kind is "reservation" or "block")
                {
                    if (pos.Balance.Available < qty) throw Conflict("insufficient_stock");
                    lots = await Allocate(pos, qty, lots, "hold", kind);
                    if (kind == "block") pos.Balance.Blocked += qty;
                    else pos.Balance.Reserved += qty;
                }
                lines.Add(new Line(Ids.New(), item.ProductId, pos.Variant.Id, qty, lots));
            }
        }
        doc.Lines = Serialize(lines);
        return Results.Json(DocumentView(doc), statusCode: 201);
    }

    private async Task Release(StockDocument doc, Warehouse site, string status)
    {
        foreach (var line in Parse<Line>(doc.Lines))
        {
            var pos = await PositionFor(site, line.ProductId, line.VariantId);
            await Allocate(pos, line.Quantity, line.Lots, "release", doc.Kind);
            if (doc.Kind == "block") pos.Balance.Blocked -= line.Quantity;
            else pos.Balance.Reserved -= line.Quantity;
            if (status == "consumed")
                await Move(pos, -line.Quantity, null, "consumption", doc.Id, doc.Kind, line.Lots);
        }
        doc.Status = status;
        doc.CompletedAt = DateTime.UtcNow;
    }

    // Materialize due releases in the read transaction so the feed and the reported balance agree.
    internal async Task RefreshHolds()
    {
        if (!can("stock.read")) return;
        var due = Stock<StockDocument>().Where(x => x.Status == "active" && x.ExpiresAt <= DateTime.UtcNow);
        var sites = await Sites().Where(w => due.Any(x => x.WarehouseId == w.Id)).ToListAsync(Ct);
        if (sites.Count == 0) return;
        await Lock();
        foreach (var site in sites) await Expire(site);
        await db.SaveChangesAsync(Ct);
    }

    private async Task Expire(Warehouse w)
    {
        var expired = await Stock<StockDocument>().Where(x => x.WarehouseId == w.Id && x.Status == "active" &&
            x.ExpiresAt <= DateTime.UtcNow).ToListAsync(Ct);
        foreach (var doc in expired.Where(x => x.Status == "active")) await Release(doc, w, "expired");
    }

    internal async Task<IResult> Action(string kind, Guid id, string action, Command? input)
    {
        Require(Permission(kind));
        await Lock();
        var doc = await VisibleDocuments(kind).SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        var w = await SiteFor(doc.WarehouseId);
        await Expire(w);
        if (kind is "reservation" or "block")
        {
            if (doc.Status == "expired") return Results.Ok(DocumentView(doc));
            if (doc.Status != "active") throw Conflict();
            var state = action switch
            {
                "cancel" or "release" => "released", "consume" when kind == "reservation" => "consumed",
                _ => throw Conflict()
            };
            await Release(doc, w, state);
        }
        else if (action == "cancel" && doc.Status is "open" or "counting" or "draft")
        {
            doc.Status = "cancelled";
            doc.CompletedAt = DateTime.UtcNow;
        }
        else if (kind == "count") await Count(doc, w, action, input);
        else if (kind == "transfer") await Transfer(doc, w, action, input);
        else if (kind == "review" && action == "retry" && doc.Status == "pending")
        {
            var cmd = System.Text.Json.JsonSerializer.Deserialize<Command>(doc.Lines)!;
            await AdjustLines(cmd, doc, w);
            doc.Status = "resolved";
            doc.CompletedAt = DateTime.UtcNow;
        }
        else throw Conflict();
        return Results.Ok(DocumentView(doc));
    }
}
