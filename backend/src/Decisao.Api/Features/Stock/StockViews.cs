using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Stock;

/// <summary>The balance of a product in a warehouse; averageCost is null without products.view_cost</summary>
public sealed record BalanceResponse(
    Guid ProductId, string Sku, string Name, Guid WarehouseId, string WarehouseCode, string WarehouseName, Guid StoreId,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(4)] decimal Reserved,
    [property: Scale(4)] decimal Available,
    [property: Scale(4)] decimal? AverageCost,
    [property: Scale(4)] decimal MinStock,
    DateTime? LastMovementAt);

/// <summary>A movement of the kardex; the costs are null without products.view_cost</summary>
public sealed record MovementResponse(
    Guid Id, Guid ProductId, string Sku, string Name, Guid WarehouseId, string WarehouseCode, string Direction, string Reason,
    [property: Scale(4)] decimal Quantity,
    [property: Scale(4)] decimal? UnitCost,
    [property: Scale(2)] decimal? TotalCost,
    [property: Scale(4)] decimal BalanceAfter,
    [property: Scale(4)] decimal? AverageCostAfter,
    string? SourceType, Guid? SourceId, Guid? ReversalOf, string? Notes, DateTime OccurredAt, Guid? CreatedBy,
    IReadOnlyList<MovementLotResponse> Lots);

/// <summary>A lot (or serial number) a movement moved</summary>
public sealed record MovementLotResponse(Guid LotId, string Code, [property: Scale(4)] decimal Quantity);

public sealed class BalanceFilter
{
    public Guid? Warehouse { get; init; }
    public Guid? Store { get; init; }
    public Guid? Product { get; init; }
    public Guid? Category { get; init; }
    public string? Q { get; init; }
    public bool BelowMin { get; init; }
    public bool NonZero { get; init; }

    public static BalanceFilter Of(QueryParams p) => new()
    {
        Warehouse = p.Uuid("warehouseId"), Store = p.Uuid("storeId"), Product = p.Uuid("productId"), Category = p.Uuid("categoryId"),
        Q = p.Get("q"), BelowMin = p.Flag("belowMin"), NonZero = p.Flag("nonZero"),
    };
}

public sealed class MovementFilter
{
    public Guid? Product { get; init; }
    public Guid? Warehouse { get; init; }
    public Guid? Source { get; init; }
    public string? Reason { get; init; }
    public string? Direction { get; init; }
    public string? SourceType { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public IReadOnlyCollection<Guid>? Ids { get; init; }

    public static MovementFilter Of(QueryParams p, Guid? product = null) => new()
    {
        Product = product ?? p.Uuid("productId"), Warehouse = p.Uuid("warehouseId"), Source = p.Uuid("sourceId"),
        Reason = Text(p, "reason"), Direction = Text(p, "direction"), SourceType = Text(p, "sourceType"),
        From = p.Date("dateFrom"), To = p.Date("dateTo"),
    };

    private static string? Text(QueryParams p, string name) => string.IsNullOrWhiteSpace(p.Get(name)) ? null : p.Get(name);
}

/// <summary>The balances and movements as the lists answer them</summary>
public static class StockViews
{
    public sealed class BalanceRow
    {
        public required StockBalance B { get; init; }
        public required Product P { get; init; }
        public required Warehouse W { get; init; }
    }

    public sealed class MovementRow
    {
        public required StockMovement M { get; init; }
        public required string Sku { get; init; }
        public required string Name { get; init; }
        public required string WarehouseCode { get; init; }
    }

    public static async Task<IQueryable<BalanceRow>> Balances(AppDbContext db, BalanceFilter f)
    {
        var query = from b in db.StockBalances.AsNoTracking()
                    join p in db.Products.AsNoTracking() on b.ProductId equals p.Id
                    join w in db.Warehouses.AsNoTracking() on b.WarehouseId equals w.Id
                    select new BalanceRow { B = b, P = p, W = w };
        if (f.Warehouse is { } warehouse)
        {
            query = query.Where(r => r.B.WarehouseId == warehouse);
        }
        if (f.Store is { } store)
        {
            query = query.Where(r => r.W.StoreId == store);
        }
        if (f.Product is { } product)
        {
            query = query.Where(r => r.B.ProductId == product);
        }
        if (f.Category is { } category)
        {
            var tree = await ProductCategoryResource.Subtree(db, category);
            query = query.Where(r => r.P.CategoryId != null && tree.Contains(r.P.CategoryId.Value));
        }
        if (f.Q?.Trim() is { Length: > 0 } text)
        {
            var pattern = "%" + ListQuery.EscapeLike(text) + "%";
            query = query.Where(r => EF.Functions.Like(AppDbContext.SearchText(r.P.Name), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.P.Sku), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.P.Barcode), AppDbContext.SearchText(pattern), "!"));
        }
        if (f.BelowMin)
        {
            query = query.Where(r => r.B.Quantity < r.P.MinStock);
        }
        if (f.NonZero)
        {
            query = query.Where(r => r.B.Quantity != 0);
        }
        return query.OrderBy(r => r.P.Name).ThenBy(r => r.W.Code).ThenBy(r => r.B.Id);
    }

    public static BalanceResponse View(BalanceRow r, bool withCost) => new(r.B.ProductId, r.P.Sku, r.P.Name, r.B.WarehouseId,
        r.W.Code, r.W.Name, r.W.StoreId, r.B.Quantity, r.B.ReservedQuantity, r.B.Quantity - r.B.ReservedQuantity,
        withCost ? r.B.AverageCost : null, r.P.MinStock, r.B.LastMovementAt);

    public static IQueryable<MovementRow> Movements(AppDbContext db, MovementFilter f)
    {
        var query = from m in db.StockMovements.AsNoTracking()
                    join p in db.Products.AsNoTracking() on m.ProductId equals p.Id
                    join w in db.Warehouses.AsNoTracking() on m.WarehouseId equals w.Id
                    select new MovementRow { M = m, Sku = p.Sku, Name = p.Name, WarehouseCode = w.Code };
        if (f.Product is { } product)
        {
            query = query.Where(r => r.M.ProductId == product);
        }
        if (f.Warehouse is { } warehouse)
        {
            query = query.Where(r => r.M.WarehouseId == warehouse);
        }
        if (f.Reason is { } reason)
        {
            query = query.Where(r => r.M.Reason == reason);
        }
        if (f.Direction is { } direction)
        {
            query = query.Where(r => r.M.Direction == direction);
        }
        if (f.SourceType is { } sourceType)
        {
            query = query.Where(r => r.M.SourceType == sourceType);
        }
        if (f.Source is { } source)
        {
            query = query.Where(r => r.M.SourceId == source);
        }
        if (f.From is { } from)
        {
            var start = Clock.StartOfDay(from);
            query = query.Where(r => r.M.OccurredAt >= start);
        }
        if (f.To is { } to)
        {
            var end = Clock.StartOfDay(to.AddDays(1));
            query = query.Where(r => r.M.OccurredAt < end);
        }
        if (f.Ids is { } ids)
        {
            query = query.Where(r => ids.Contains(r.M.Id));
        }
        return query.OrderByDescending(r => r.M.OccurredAt).ThenByDescending(r => r.M.Id);
    }

    public static MovementResponse View(MovementRow r, bool withCost, IReadOnlyList<MovementLotResponse>? lots = null) => new(r.M.Id, r.M.ProductId, r.Sku, r.Name, r.M.WarehouseId,
        r.WarehouseCode, r.M.Direction, r.M.Reason, r.M.Quantity, withCost ? r.M.UnitCost : null, withCost ? r.M.TotalCost : null,
        r.M.BalanceAfter, withCost ? r.M.AverageCostAfter : null, r.M.SourceType, r.M.SourceId, r.M.ReversalOf, r.M.Notes,
        r.M.OccurredAt, r.M.CreatedBy, lots ?? []);

    /// <summary>The movements with the lots each one moved</summary>
    public static async Task<List<MovementResponse>> Views(AppDbContext db, IReadOnlyList<MovementRow> rows, bool withCost,
        CancellationToken ct)
    {
        var ids = rows.Select(r => r.M.Id).ToList();
        var lots = ids.Count == 0
            ? []
            : (await (from ml in db.StockMovementLots.AsNoTracking()
                      join l in db.StockLots.AsNoTracking() on ml.LotId equals l.Id
                      where ids.Contains(ml.MovementId)
                      orderby ml.MovementId, l.Code
                      select new { ml.MovementId, ml.LotId, l.Code, ml.Quantity }).ToListAsync(ct))
                .GroupBy(x => x.MovementId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<MovementLotResponse>)g.Select(x => new MovementLotResponse(x.LotId, x.Code, x.Quantity)).ToList());
        return rows.Select(r => View(r, withCost, lots.GetValueOrDefault(r.M.Id))).ToList();
    }

    /// <summary>The given movements, in the given order</summary>
    public static async Task<List<MovementResponse>> Of(AppDbContext db, IReadOnlyList<Guid> ids, bool withCost, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var rows = await Movements(db, new MovementFilter { Ids = ids }).ToListAsync(ct);
        return await Views(db, ids.SelectMany(id => rows.Where(r => r.M.Id == id)).ToList(), withCost, ct);
    }
}
