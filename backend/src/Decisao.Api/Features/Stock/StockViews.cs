using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Infrastructure.Persistence;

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
    public sealed record BalanceRow(Guid ProductId, string Sku, string Name, Guid WarehouseId, string WarehouseCode, string WarehouseName,
        Guid StoreId, decimal Quantity, decimal Reserved, decimal AverageCost, decimal MinStock, DateTime? LastMovementAt);

    public sealed class MovementRow
    {
        public required StockMovement M { get; init; }
        public required string Sku { get; init; }
        public required string Name { get; init; }
        public required string WarehouseCode { get; init; }
    }

    /// <summary>The balances of the filter, by product name, and how many there are (page null: all of them)</summary>
    public static async Task<(List<BalanceRow> Rows, long Total)> Balances(Sql sql, BalanceFilter f, int? page = null, int? size = null,
        CancellationToken ct = default)
    {
        var where = new SqlText(" from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id"
            + " join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id where b.tenant_id = ").Value(sql.TenantId);
        if (f.Warehouse is { } warehouse)
        {
            where.Append($" and b.warehouse_id = {warehouse}");
        }
        if (f.Store is { } store)
        {
            where.Append($" and w.store_id = {store}");
        }
        if (f.Product is { } product)
        {
            where.Append($" and b.product_id = {product}");
        }
        if (f.Category is { } category)
        {
            var tree = (await ProductCategoryResource.Subtree(sql.Db, category)).ToArray();
            where.Append($" and p.category_id = any({tree})");
        }
        if (f.Q?.Trim() is { Length: > 0 } text)
        {
            var pattern = where.Param("%" + ListQuery.EscapeLike(text) + "%");
            where.Push(" and (" + ListQuery.Searched("p.name", pattern) + " or " + ListQuery.Searched("p.sku", pattern)
                + " or " + ListQuery.Searched("p.barcode", pattern) + ")");
        }
        if (f.BelowMin)
        {
            where.Push(" and b.quantity < p.min_stock");
        }
        if (f.NonZero)
        {
            where.Push(" and b.quantity <> 0");
        }
        var total = page is null ? -1 : await sql.Scalar<long>(new SqlText("select count(*)").Also(t => Crud.Append(t, where)), ct);
        var list = new SqlText("select b.product_id, p.sku, p.name, b.warehouse_id, w.code, w.name, w.store_id, b.quantity, b.reserved_quantity,"
            + " b.average_cost, p.min_stock, b.last_movement_at").Also(t => Crud.Append(t, where)).Push(" order by p.name, w.code, b.id");
        if (page is { } n && size is { } s)
        {
            list.Push(" limit ").Value(s).Push(" offset ").Value(n * s);
        }
        var rows = await sql.Rows(list, r => new BalanceRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetGuid(3), r.GetString(4),
            r.GetString(5), r.GetGuid(6), r.GetDecimal(7), r.GetDecimal(8), r.GetDecimal(9), r.GetDecimal(10),
            r.IsDBNull(11) ? null : r.GetFieldValue<DateTime>(11)), ct);
        return (rows, total < 0 ? rows.Count : total);
    }

    public static BalanceResponse View(BalanceRow r, bool withCost) => new(r.ProductId, r.Sku, r.Name, r.WarehouseId,
        r.WarehouseCode, r.WarehouseName, r.StoreId, r.Quantity, r.Reserved, r.Quantity - r.Reserved,
        withCost ? r.AverageCost : null, r.MinStock, r.LastMovementAt);

    /// <summary>The movements of the filter, newest first, and how many there are (page null: all of them)</summary>
    public static async Task<(List<MovementRow> Rows, long Total)> Movements(Sql sql, MovementFilter f, int? page = null, int? size = null,
        CancellationToken ct = default)
    {
        var where = new SqlText(" from stock_movement t join product p on p.tenant_id = t.tenant_id and p.id = t.product_id"
            + " join warehouse w on w.tenant_id = t.tenant_id and w.id = t.warehouse_id where t.tenant_id = ").Value(sql.TenantId);
        if (f.Product is { } product)
        {
            where.Append($" and t.product_id = {product}");
        }
        if (f.Warehouse is { } warehouse)
        {
            where.Append($" and t.warehouse_id = {warehouse}");
        }
        if (f.Reason is { } reason)
        {
            where.Append($" and t.reason = {reason}");
        }
        if (f.Direction is { } direction)
        {
            where.Append($" and t.direction = {direction}");
        }
        if (f.SourceType is { } sourceType)
        {
            where.Append($" and t.source_type = {sourceType}");
        }
        if (f.Source is { } source)
        {
            where.Append($" and t.source_id = {source}");
        }
        if (f.From is { } from)
        {
            where.Append($" and t.occurred_at >= {Clock.StartOfDay(from)}");
        }
        if (f.To is { } to)
        {
            where.Append($" and t.occurred_at < {Clock.StartOfDay(to.AddDays(1))}");
        }
        if (f.Ids is { } ids)
        {
            where.Append($" and t.id = any({ids.ToArray()})");
        }
        var total = page is null ? -1 : await sql.Scalar<long>(new SqlText("select count(*)").Also(t => Crud.Append(t, where)), ct);
        var map = Table<StockMovement>.Map;
        var list = new SqlText("select p.sku, p.name, w.code, " + map.Select("t")).Also(t => Crud.Append(t, where))
            .Push(" order by t.occurred_at desc, t.id desc");
        if (page is { } n && size is { } s)
        {
            list.Push(" limit ").Value(s).Push(" offset ").Value(n * s);
        }
        var rows = await sql.Rows(list, r => new MovementRow
        {
            Sku = r.GetString(0), Name = r.GetString(1), WarehouseCode = r.GetString(2), M = map.Read(r, 3),
        }, ct);
        return (rows, total < 0 ? rows.Count : total);
    }

    public static MovementResponse View(MovementRow r, bool withCost, IReadOnlyList<MovementLotResponse>? lots = null) => new(r.M.Id, r.M.ProductId, r.Sku, r.Name, r.M.WarehouseId,
        r.WarehouseCode, r.M.Direction, r.M.Reason, r.M.Quantity, withCost ? r.M.UnitCost : null, withCost ? r.M.TotalCost : null,
        r.M.BalanceAfter, withCost ? r.M.AverageCostAfter : null, r.M.SourceType, r.M.SourceId, r.M.ReversalOf, r.M.Notes,
        r.M.OccurredAt, r.M.CreatedBy, lots ?? []);

    /// <summary>The movements with the lots each one moved</summary>
    public static async Task<List<MovementResponse>> Views(Sql sql, IReadOnlyList<MovementRow> rows, bool withCost,
        CancellationToken ct)
    {
        var ids = rows.Select(r => r.M.Id).ToArray();
        var lots = ids.Length == 0
            ? []
            : (await sql.Rows($"""
                select ml.movement_id, ml.lot_id, l.code, ml.quantity from stock_movement_lot ml
                join stock_lot l on l.tenant_id = ml.tenant_id and l.id = ml.lot_id
                where ml.tenant_id = {sql.TenantId} and ml.movement_id = any({ids})
                order by ml.movement_id, l.code
                """, r => (MovementId: r.GetGuid(0), LotId: r.GetGuid(1), Code: r.GetString(2), Quantity: r.GetDecimal(3)), ct))
                .GroupBy(x => x.MovementId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<MovementLotResponse>)g.Select(x => new MovementLotResponse(x.LotId, x.Code, x.Quantity)).ToList());
        return rows.Select(r => View(r, withCost, lots.GetValueOrDefault(r.M.Id))).ToList();
    }

    /// <summary>The given movements, in the given order</summary>
    public static async Task<List<MovementResponse>> Of(Sql sql, IReadOnlyList<Guid> ids, bool withCost, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var (rows, _) = await Movements(sql, new MovementFilter { Ids = ids }, ct: ct);
        return await Views(sql, ids.SelectMany(id => rows.Where(r => r.M.Id == id)).ToList(), withCost, ct);
    }
}
