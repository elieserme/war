using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class InventoryService
{
    /// <summary>Determines the permission required for a stock document operation.</summary>
    private static string Permission(string kind) => kind switch
    {
        "transfer" => "stock.transfer", "count" => "stock.inventory", _ => "stock.adjust"
    };
    /// <summary>Builds the stock document response for the current operator.</summary>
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
        var blind = BlindCount(doc);
        var hide = blind && doc.Status != "closed" && !(doc.Status == "pending_approval" && can("stock.adjust"));
        return new { doc.Id, doc.Number, code = $"{doc.Kind.ToUpperInvariant()}-{doc.Number:D6}", doc.Status,
            doc.WarehouseId, fromWarehouseId = doc.WarehouseId, toWarehouseId = doc.DestinationId,
            scope = CountScope(doc), blind, doc.CategoryId, doc.Notes, doc.CreatedAt, doc.StartedAt, doc.CompletedAt,
            closedAt = doc.CompletedAt, doc.ExpiresAt, doc.Reference, doc.Freeze,
            items = lines.Select(l => new { l.Id, l.ProductId, l.VariantId, quantity = Qty(l.Quantity),
                received = Qty(l.Received), lost = Qty(l.Lost), lossReason = l.Notes,
                pendingLots = doc.Status == "in_transit"
                    ? Slice(l.Lots,l.Received+l.Lost,l.Quantity-l.Received-l.Lost).Select(BatchView)
                    : doc.Status == "active" ? Slice(l.Lots,l.Consumed,l.Quantity-l.Consumed).Select(BatchView) : null,
                consumed = Qty(l.Consumed), remaining = Qty(doc.Status == "active" ? l.Quantity - l.Consumed : 0),
                inTransit = Qty(doc.Status == "in_transit" ? l.Quantity - l.Received - l.Lost : 0),
                expectedQuantity = Qty(hide ? null : l.Expected), countedQuantity = Qty(l.Counted), l.CountedAt, l.CountedBy,
                difference = Qty(hide ? null : l.Counted - l.Expected), lots = l.Lots.Select(BatchView) }) };
    }

    /// <summary>Restricts documents to warehouses the caller can access.</summary>
    private IQueryable<StockDocument> VisibleDocuments(string kind) => Stock<StockDocument>()
        .Where(x => x.Kind == kind && Sites().Any(w => w.Id == x.WarehouseId) &&
            (x.DestinationId == null || Sites().Any(w => w.Id == x.DestinationId)));

    /// <summary>Lists stock documents after visibility and request filters.</summary>
    internal async Task<IResult> Documents(string kind, Guid? id = null)
    {
        Require(Permission(kind));
        var query = VisibleDocuments(kind);
        if (id.HasValue) return Results.Ok(DocumentView(await query.SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing()));
        if (Query("status") is string status) query = query.Where(x => x.Status == status);
        if (Filter("warehouseId") is Guid site) query = query.Where(x => x.WarehouseId == site || x.DestinationId == site);
        var page = await QueryPageAsync(query.OrderByDescending(x => x.Number));
        return Results.Ok(page.Select(DocumentView));
    }

    /// <summary>Validates and records a new stock operation with its replay identity.</summary>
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
            doc.Scope = input.Blind ? "blind:"+input.Scope : input.Scope;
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

    /// <summary>Consumes only the requested portion of a reservation.</summary>
    private async Task ConsumePart(StockDocument doc,Warehouse site,Command input)
    {
        if (input.Id == null) throw Invalid("id");
        var request = input with { WarehouseId = site.Id, Reference = doc.Id.ToString() };
        if (await Replay("partial_consumption",request) != null) return;
        if (doc.Status != "active") throw Conflict();
        var operation = await NewDoc("partial_consumption",request,site.Id,"completed");
        var lines = Parse<Line>(doc.Lines);
        var used = new List<Line>();
        foreach (var item in Items(input))
        {
            if (item.Lots?.Length > 0) throw Invalid("lots");
            var pos = await PositionFor(site,item.ProductId,item.VariantId);
            var index = Array.FindIndex(lines,x => x.VariantId == pos.Variant.Id);
            if (index < 0 || used.Any(x => x.VariantId == pos.Variant.Id)) throw Invalid("variantId");
            var line = lines[index];
            var qty = await Units(pos,item);
            if (item.ExpectedPending.HasValue && item.ExpectedPending != line.Quantity-line.Consumed)
                throw Conflict("stale_pending");
            if (qty > line.Quantity-line.Consumed) throw Conflict("excess_consumption");
            var batches = Slice(line.Lots,line.Consumed,qty);
            await Allocate(pos,qty,batches,"release",doc.Kind);
            pos.Balance.Reserved -= qty;
            await Move(pos,-qty,null,"consumption",doc.Id,doc.Kind,batches);
            lines[index] = line with { Consumed = line.Consumed+qty };
            used.Add(new Line(Ids.New(),item.ProductId,pos.Variant.Id,qty,batches));
        }
        operation.Lines = Serialize(used);
        operation.CompletedAt = DateTime.UtcNow;
        doc.Lines = Serialize(lines);
        if (lines.All(x => x.Quantity == x.Consumed))
        {
            doc.Status = "consumed";
            doc.CompletedAt = DateTime.UtcNow;
        }
    }

    /// <summary>Returns held quantities to available stock.</summary>
    private async Task Release(StockDocument doc, Warehouse site, string status)
    {
        foreach (var line in Parse<Line>(doc.Lines))
        {
            var pos = await PositionFor(site, line.ProductId, line.VariantId);
            var remaining = line.Quantity - line.Consumed;
            if (remaining == 0) continue;
            var batches = Slice(line.Lots,line.Consumed,remaining);
            await Allocate(pos, remaining, batches, "release", doc.Kind);
            if (doc.Kind == "block") pos.Balance.Blocked -= remaining;
            else pos.Balance.Reserved -= remaining;
            if (status == "consumed")
                await Move(pos, -remaining, null, "consumption", doc.Id, doc.Kind, batches);
        }
        if (status == "consumed")
            doc.Lines = Serialize(Parse<Line>(doc.Lines).Select(x => x with { Consumed = x.Quantity }));
        doc.Status = status;
        doc.CompletedAt = DateTime.UtcNow;
    }

    // Materialize due releases in the read transaction so the feed and the reported balance agree.
    /// <summary>Expires overdue reservations at visible warehouses before stock reads.</summary>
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

    /// <summary>Releases expired reservations before another operation uses the balance.</summary>
    internal async Task Expire(Warehouse w)
    {
        var expired = await Stock<StockDocument>().Where(x => x.WarehouseId == w.Id && x.Status == "active" &&
            x.ExpiresAt <= DateTime.UtcNow).ToListAsync(Ct);
        foreach (var doc in expired.Where(x => x.Status == "active")) await Release(doc, w, "expired");
    }

    /// <summary>Checks and executes the requested stock document transition.</summary>
    internal async Task<IResult> Action(string kind, Guid id, string action, Command? input)
    {
        Require(Permission(kind));
        await Lock();
        var doc = await VisibleDocuments(kind).SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        var w = await SiteFor(doc.WarehouseId);
        await Expire(w);
        if (kind == "reservation" && action == "consume" && input?.Items != null)
        {
            await ConsumePart(doc,w,input);
            return Results.Ok(DocumentView(doc));
        }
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
        else if (action == "cancel" && doc.Status is "open" or "counting" or "pending_approval" or "draft")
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
