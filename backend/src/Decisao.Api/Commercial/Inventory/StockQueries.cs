using System.Globalization;
using Decisao.Domain;
using Decisao.Domain.Inventory;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Reads inventory pagination limits from the request.</summary>
    private (int Skip, int Size) Paging()
    {
        var size = int.TryParse(Query("size"), out var n) ? Math.Clamp(n, 1, 1000) : 50;
        var page = int.TryParse(Query("page"), out var p) ? Math.Clamp(p, 0, 1000000) : 0;
        return (size * page, size);
    }
    /// <summary>Builds a page of inventory results for the client.</summary>
    private IResult PageStock<T>(T[] items)
    {
        var (skip, size) = Paging();
        http.Response.Headers["X-Total-Count"] = items.Length.ToString(CultureInfo.InvariantCulture);
        return Results.Ok(items.Skip(skip).Take(size));
    }
    /// <summary>Applies paging before materializing the inventory query.</summary>
    private async Task<T[]> StockPage<T>(IQueryable<T> query)
    {
        var (skip, size) = Paging();
        http.Response.Headers["X-Total-Count"] = (await query.CountAsync(Ct)).ToString(CultureInfo.InvariantCulture);
        return await query.Skip(skip).Take(size).ToArrayAsync(Ct);
    }
    /// <summary>Creates a store in the current company.</summary>
    internal async Task<IResult> AddStore(NewStore input)
    {
        Require("stores.create");
        if (!allStores) throw Problem(403, "forbidden");
        await Lock();
        var store = new Store(Tenant, Company, Text(input.Name, "name", 150));
        var index = await db.Stores.CountAsync(Ct) + 1;
        db.Add(store);
        db.Add(new Warehouse(Tenant, Company, store.Id, "Principal") { Code = $"D{index:D2}" });
        return Results.Json(new { store.Id, store.Name, active = true }, statusCode: 201);
    }

    /// <summary>Lists warehouses under the caller's store grants.</summary>
    internal async Task<IResult> Warehouses(Guid? id = null)
    {
        Require("warehouses.read");
        if (id.HasValue) return Results.Ok(Site(await SiteFor(id.Value, false)));
        var query = Sites();
        if (Filter("storeId") is Guid store) query = query.Where(x => x.StoreId == store);
        if (bool.TryParse(Query("isDefault"), out var primary)) query = query.Where(x => x.IsDefault == primary);
        if (bool.TryParse(Query("active"), out var active)) query = query.Where(x => x.Active == active);
        return Results.Ok((await StockPage(query.OrderBy(x => x.Name).ThenBy(x => x.Id))).Select(Site));
    }

    /// <summary>Checks for stock or outstanding activity that prevents warehouse changes.</summary>
    private async Task<bool> Occupied(Guid id) =>
        await Finance<WorkOrder>().AnyAsync(x => x.WarehouseId == id && x.Status != "cancelled" && x.Status != "delivered", Ct) ||
        await Purchases<Purchase>().AnyAsync(x => x.WarehouseId == id &&
            (x.Status == "draft" || x.Status == "sent" || x.Status == "partially_received"), Ct) ||
        await Stock<StockBalance>().AnyAsync(b => b.WarehouseId == id && b.Quantity > 0, Ct) ||
        await Stock<StockDocument>().AnyAsync(x => (x.WarehouseId == id || x.DestinationId == id) &&
            (x.Status == "in_transit" || x.Status == "counting" || x.Status == "pending" || x.Status == "draft"), Ct);

    /// <summary>Validates warehouse settings against existing stock usage.</summary>
    internal async Task<IResult> SaveWarehouse(Guid? id, WarehouseInput input)
    {
        Require(id == null ? "warehouses.create" : "warehouses.update");
        await Lock();
        if (!await stores.AnyAsync(s => s.Id == input.StoreId, Ct)) throw Invalid("storeId");
        var name = Text(input.Name, "name", 150);
        var site = id.HasValue ? await SiteFor(id.Value, false) : new Warehouse(Tenant, Company, input.StoreId, name);
        if (site.StoreId != input.StoreId) throw Invalid("storeId");
        if (id.HasValue && site.IsDefault && !input.IsDefault) throw Conflict("default_warehouse");
        if (input.IsDefault && !input.Active || !input.Active && await Occupied(site.Id)) throw Conflict("warehouse_not_empty");
        if (input.IsDefault)
        {
            var old = await Sites().SingleOrDefaultAsync(x => x.StoreId == input.StoreId && x.IsDefault && x.Id != site.Id, Ct);
            if (old != null) old.IsDefault = false;
        }
        site.Code = Text(input.Code, "code", 40).ToUpperInvariant();
        site.Rename(name);
        site.Active = input.Active;
        site.AllowSale = input.AllowSale;
        site.IsDefault = input.IsDefault;
        site.Location = input.Location;
        if (!id.HasValue) db.Add(site);
        return id.HasValue ? Results.NoContent() : Results.Json(Site(site), statusCode: 201);
    }

    /// <summary>Retires a warehouse only after checking for outstanding stock.</summary>
    internal async Task<IResult> ArchiveWarehouse(Guid id)
    {
        Require("warehouses.delete");
        await Lock();
        var site = await SiteFor(id, false);
        if (site.IsDefault) throw Conflict("default_warehouse");
        if (await Occupied(id)) throw Conflict("warehouse_not_empty");
        site.Archived = true;
        site.Active = false;
        return Results.NoContent();
    }

    /// <summary>Updates the bin assigned to an existing stock balance.</summary>
    internal async Task<IResult> Location(Guid id, BinInput input)
    {
        Require("warehouses.update");
        await Lock();
        var row = await Stock<StockBalance>().SingleOrDefaultAsync(x => x.Id == id &&
            stores.Any(s => s.Id == x.StoreId), Ct) ?? throw Missing();
        await PositionFor(await SiteFor(row.WarehouseId), row.ProductId, row.VariantId);
        row.Location = input.Location?.Trim();
        return Results.NoContent();
    }

    /// <summary>Narrows product identifiers using inventory search filters.</summary>
    private Guid[] ProductIds(Guid? id)
    {
        if (id.HasValue) return [id.Value];
        return http.Request.Query["productId"].SelectMany(x => (x ?? "").Split(','))
            .Select(x => Guid.TryParse(x, out var key) ? key : throw Invalid("productId")).ToArray();
    }

    /// <summary>Lists visible stock positions with their availability.</summary>
    internal async Task<IResult> Balances(Guid? id = null)
    {
        Require("stock.read");
        if (id.HasValue) await Find<Product>(id.Value);
        var ids = ProductIds(id);
        var warehouse = Filter("warehouseId");
        var store = Filter("storeId");
        var variant = Filter("variantId");
        var query = from b in Stock<StockBalance>()
                    join w in Sites() on b.WarehouseId equals w.Id
                    join v in Rows<Variant>() on b.VariantId equals v.Id
                    join p in Rows<Product>() on v.ProductId equals p.Id
                    join cost in Stock<StockCost>() on new { b.StoreId, b.VariantId } equals new { cost.StoreId, cost.VariantId }
                    where (ids.Length == 0 || ids.Contains(p.Id)) && (warehouse == null || w.Id == warehouse) &&
                        (store == null || w.StoreId == store) && (variant == null || v.Id == variant)
                    orderby p.Name, b.Id
                    select new { b, w, v.Sku, p.Name, p.MinStock, cost.Average };
        var page = await StockPage(query);
        return Results.Ok(page.Select(x => new { x.b.Id, x.b.ProductId, x.b.VariantId, x.Sku, x.Name,
            x.b.WarehouseId, x.b.StoreId, warehouseCode = x.w.Code, warehouseName = x.w.Name, x.b.Location,
            quantity = Qty(x.b.Quantity), reserved = Qty(x.b.Reserved), blocked = Qty(x.b.Blocked),
            available = Qty(x.b.Available), averageCost = Costs ? Qty(x.Average) : null,
            minStock = Qty(x.MinStock), x.b.LastMovementAt }));
    }

    /// <summary>Restricts movements to accessible inventory locations.</summary>
    private IQueryable<Movement> VisibleMovements() =>
        Stock<Movement>().Where(x => stores.Any(s => s.Id == x.StoreId));

    /// <summary>Lists the movement history for the requested inventory filters.</summary>
    internal async Task<IResult> Movements(Guid? id = null)
    {
        Require("stock.read");
        if (id.HasValue) await Find<Product>(id.Value);
        var query = VisibleMovements();
        var ids = ProductIds(id);
        if (ids.Length > 0) query = query.Where(x => ids.Contains(x.ProductId));
        if (Filter("storeId") is Guid store) query = query.Where(x => x.StoreId == store);
        if (Filter("warehouseId") is Guid w) query = query.Where(x => x.WarehouseId == w);
        if (Filter("sourceId") is Guid source) query = query.Where(x => x.SourceId == source);
        if (Filter("variantId") is Guid variant) query = query.Where(x => x.VariantId == variant);
        if (Query("reason") is string reason) query = query.Where(x => x.Reason == reason);
        foreach (var key in new[] { "dateFrom", "dateTo" })
        {
            if (Query(key) is not string text) continue;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal |
                DateTimeStyles.AdjustToUniversal, out var date)) throw Problem(400, "bad_request");
            query = key == "dateFrom" ? query.Where(x => x.OccurredAt >= date) : query.Where(x => x.OccurredAt <= date);
        }
        var page = await StockPage(query.OrderByDescending(x => x.OccurredAt).ThenByDescending(x => x.Id));
        return Results.Ok(page.Select(MovementView));
    }
}
