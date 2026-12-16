using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;

namespace Decisao.Api.Features.Stock;

/// <summary>A warehouse where a lot is</summary>
public sealed record StockLotPlaceResponse(Guid WarehouseId, string WarehouseCode, string WarehouseName, Guid StoreId, string StoreName,
    [property: Scale(4)] decimal Quantity);

/// <summary>A lot or serial number of a product, with where it is (the balance in each warehouse)</summary>
public sealed record StockLotResponse(Guid Id, Guid ProductId, string Sku, string Name, string Kind, string Code, DateOnly? ExpirationDate,
    DateOnly? ManufacturingDate, bool Expired, [property: Scale(4)] decimal Quantity, string? Location,
    IReadOnlyList<StockLotPlaceResponse> Balances, DateTime CreatedAt);

/// <summary>A movement of the lot, with its document and the partner of it</summary>
public sealed record StockLotEventResponse(Guid MovementId, DateTime OccurredAt, string Direction, string Reason,
    [property: Scale(4)] decimal Quantity, Guid WarehouseId, string WarehouseCode, string WarehouseName, Guid StoreId, string StoreName,
    string? SourceType, Guid? SourceId, string? DocumentCode, string? PartnerRole, Guid? PartnerId, string? PartnerName,
    string? PartnerDocument, Guid? ReversalOf, string? Notes, Guid? CreatedBy);

/// <summary>The lot and its path, oldest first: from the purchase to the customer</summary>
public sealed record StockLotTraceResponse(StockLotResponse Lot, IReadOnlyList<StockLotEventResponse> Events);

public sealed class LotFilter
{
    public Guid? Product { get; init; }
    public Guid? Warehouse { get; init; }
    public Guid? Store { get; init; }
    public string? Q { get; init; }
    public string? Code { get; init; }
    public string? Kind { get; init; }

    /// <summary>With a positive balance (in the warehouse or store of the filter, when given)</summary>
    public bool InStock { get; init; }

    /// <summary>Expiring until the day (the expired included)</summary>
    public DateOnly? ExpiresBefore { get; init; }

    public IReadOnlyCollection<Guid>? Ids { get; init; }

    /// <summary>400 for a kind that is not lot or serial</summary>
    public static LotFilter Of(QueryParams p)
    {
        var kind = p.Get("kind")?.Trim();
        if (!string.IsNullOrEmpty(kind) && kind is not (Tracking.Lot or Tracking.Serial))
        {
            throw Problem.BadRequest("Valor inválido no filtro 'kind'.").ToException();
        }
        return new LotFilter
        {
            Product = p.Uuid("productId"), Warehouse = p.Uuid("warehouseId"), Store = p.Uuid("storeId"), Q = p.Get("q"),
            Code = p.Get("code"), Kind = string.IsNullOrEmpty(kind) ? null : kind, InStock = p.Flag("inStock"),
            ExpiresBefore = p.Date("expiresBefore"),
        };
    }
}

/// <summary>
/// Where the lots and serial numbers are, and the path of each one (04 §6.3): the lots of a
/// filter, the first to expire first (FEFO), with the balance in each warehouse; the trace is
/// every movement of a lot, oldest first, each with its document and the supplier or the customer of it
/// </summary>
public static class LotViews
{
    /// <summary>The lots of the filter, the first to expire first, and how many there are</summary>
    public static async Task<(List<StockLotResponse> Items, long Total)> List(AppDbContext db, LotFilter f, int? page, int? size,
        CancellationToken ct)
    {
        var sql = db.Sql;
        var where = new SqlText(" from stock_lot t join product p on p.tenant_id = t.tenant_id and p.id = t.product_id where t.tenant_id = ")
            .Value(sql.TenantId);
        if (f.Product is { } product)
        {
            where.Append($" and t.product_id = {product}");
        }
        if (f.Kind is { } kind)
        {
            where.Append($" and t.kind = {kind}");
        }
        if (f.Code?.Trim() is { Length: > 0 } code)
        {
            where.Append($" and t.code = {code}");
        }
        if (f.Q?.Trim() is { Length: > 0 } text)
        {
            var pattern = where.Param("%" + ListQuery.EscapeLike(text) + "%");
            where.Push(" and (" + string.Join(" or ", new[] { "t.code", "p.name", "p.sku", "p.barcode" }
                .Select(c => ListQuery.Searched(c, pattern))) + ")");
        }
        if (f.ExpiresBefore is { } day)
        {
            where.Append($" and t.expiration_date <= {day}");
        }
        if (f.Ids is { } ids)
        {
            where.Append($" and t.id = any({ids.ToArray()})");
        }
        if (f.InStock || f.Warehouse is not null || f.Store is not null)
        {
            where.Push(" and exists (select 1 from stock_lot_balance b join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id"
                + " where b.tenant_id = t.tenant_id and b.lot_id = t.id and b.quantity " + (f.InStock ? "> 0" : "<> 0"));
            if (f.Warehouse is { } warehouse)
            {
                where.Append($" and b.warehouse_id = {warehouse}");
            }
            if (f.Store is { } store)
            {
                where.Append($" and w.store_id = {store}");
            }
            where.Push(")");
        }
        var total = await sql.Scalar<long>(new SqlText("select count(*)").Also(x => Crud.Append(x, where)), ct);
        var map = Infrastructure.Persistence.Table<Domain.Entities.StockLot>.Map;
        var list = new SqlText("select p.sku, p.name, p.location, " + map.Select("t")).Also(x => Crud.Append(x, where))
            .Push(" order by t.expiration_date is null, t.expiration_date, p.name, t.code, t.id");
        if (page is { } n && size is { } s)
        {
            list.Push(" limit ").Value(s).Push(" offset ").Value(n * s);
        }
        var rows = await sql.Rows(list, r => (Sku: r.GetString(0), Name: r.GetString(1), Location: r.IsDBNull(2) ? null : r.GetString(2),
            L: map.Read(r, 3)), ct);
        var lotIds = rows.Select(r => r.L.Id).ToArray();
        var places = (await sql.Rows($"""
                select b.lot_id, b.warehouse_id, w.code, w.name, w.store_id, st.name, b.quantity from stock_lot_balance b
                join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
                join store st on st.tenant_id = w.tenant_id and st.id = w.store_id
                where b.tenant_id = {sql.TenantId} and b.lot_id = any({lotIds}) and b.quantity <> 0
                order by b.lot_id, w.code, b.id
                """, r => (LotId: r.GetGuid(0), Place: new StockLotPlaceResponse(r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetGuid(4),
                r.GetString(5), r.GetDecimal(6))), ct))
            .GroupBy(x => x.LotId).ToDictionary(g => g.Key, g => g.Select(x => x.Place).ToList());
        var today = Clock.Today();
        var items = rows.Select(r =>
        {
            var list = places.GetValueOrDefault(r.L.Id) ?? [];
            return new StockLotResponse(r.L.Id, r.L.ProductId, r.Sku, r.Name, r.L.Kind, r.L.Code, r.L.ExpirationDate, r.L.ManufacturingDate,
                r.L.ExpirationDate is { } e && e < today, list.Sum(b => b.Quantity), r.Location, list, r.L.CreatedAt);
        }).ToList();
        return (items, total);
    }

    /// <summary>The lot; 404 when it is not of the company</summary>
    public static async Task<StockLotResponse> One(AppDbContext db, Guid id, CancellationToken ct) =>
        (await List(db, new LotFilter { Ids = [id] }, null, null, ct)).Items.FirstOrDefault() ?? throw Problem.NotFound().ToException();

    private sealed record Source(string? Code, Guid? Partner, string? Name, string? Document);

    /// <summary>
    /// Every movement of the lot, oldest first: the quantity of the lot, the warehouse, the
    /// document (its code) and the partner of it (the supplier of a purchase, the customer of a
    /// sale or of a service order)
    /// </summary>
    public static async Task<List<StockLotEventResponse>> Trace(AppDbContext db, Guid lot, CancellationToken ct)
    {
        var sql = db.Sql;
        var tenant = sql.TenantId;
        var map = Infrastructure.Persistence.Table<Domain.Entities.StockMovement>.Map;
        var rows = await sql.Rows(new SqlText("select ml.quantity, w.code, w.name, w.store_id, st.name, " + map.Select("m")
                + " from stock_movement_lot ml join stock_movement m on m.tenant_id = ml.tenant_id and m.id = ml.movement_id"
                + " join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id"
                + " join store st on st.tenant_id = w.tenant_id and st.id = w.store_id where ml.tenant_id = ")
                .Value(tenant).Append($" and ml.lot_id = {lot} order by m.occurred_at, m.id"),
            r => (Quantity: r.GetDecimal(0), WarehouseCode: r.GetString(1), WarehouseName: r.GetString(2), StoreId: r.GetGuid(3),
                StoreName: r.GetString(4), M: map.Read(r, 5)), ct);
        Guid[] Sources(string type) => rows.Where(r => r.M.SourceType == type && r.M.SourceId != null)
            .Select(r => r.M.SourceId!.Value).Distinct().ToArray();
        static Guid? OptGuid(System.Data.Common.DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
        static string? OptText(System.Data.Common.DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
        async Task<Dictionary<Guid, Source>> Read(string type, string select)
        {
            var ids = Sources(type);
            if (ids.Length == 0)
            {
                return [];
            }
            return (await sql.Rows(new SqlText("select id, " + select + " from " + type + " where tenant_id = ").Value(tenant)
                    .Append($" and id = any({ids})"),
                r => (Id: r.GetGuid(0), Source: new Source(OptText(r, 1), r.FieldCount > 2 ? OptGuid(r, 2) : null,
                    r.FieldCount > 3 ? OptText(r, 3) : null, r.FieldCount > 4 ? OptText(r, 4) : null)), ct))
                .ToDictionary(x => x.Id, x => x.Source);
        }
        var receipts = await Read("purchase_receipt", "code, supplier_id");
        var sales = await Read("sales_order", "code, customer_id, customer_name, customer_document");
        var orders = await Read("service_order", "code, customer_id");
        var transfers = await Read("stock_transfer", "code");
        var counts = await Read("inventory_count", "code");
        var partnerIds = receipts.Values.Concat(sales.Values).Concat(orders.Values).Select(s => s.Partner).OfType<Guid>().Distinct().ToArray();
        var partners = (await sql.Rows($"select id, name, document from partner where tenant_id = {tenant} and id = any({partnerIds})",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Document: OptText(r, 2)), ct)).ToDictionary(p => p.Id);
        return rows.Select(r =>
        {
            var m = r.M;
            string? code = null, role = null, name = null, document = null;
            Guid? partner = null;
            var source = m.SourceId ?? Guid.Empty;
            switch (m.SourceType)
            {
                case "purchase_receipt" when receipts.TryGetValue(source, out var receipt):
                    (code, role, partner) = (receipt.Code, "supplier", receipt.Partner);
                    break;
                case "sales_order" when sales.TryGetValue(source, out var sale):
                    (code, role, partner, name, document) = (sale.Code, "customer", sale.Partner, sale.Name, sale.Document);
                    break;
                case "service_order" when orders.TryGetValue(source, out var order):
                    (code, role, partner) = (order.Code, "customer", order.Partner);
                    break;
                case "stock_transfer" when transfers.TryGetValue(source, out var transfer):
                    code = transfer.Code;
                    break;
                case "inventory_count" when counts.TryGetValue(source, out var count):
                    code = count.Code;
                    break;
            }
            if (partner is { } p && partners.TryGetValue(p, out var found))
            {
                (name, document) = (found.Name, found.Document ?? document);
            }
            return new StockLotEventResponse(m.Id, m.OccurredAt, m.Direction, m.Reason, r.Quantity, m.WarehouseId, r.WarehouseCode,
                r.WarehouseName, r.StoreId, r.StoreName, m.SourceType, m.SourceId, code, role, partner, name, document, m.ReversalOf, m.Notes,
                m.CreatedBy);
        }).ToList();
    }
}

/// <summary>GET /v1/stock/lots: finds the lots and serial numbers, with where each one is; the first to expire first</summary>
public sealed class ListLots(AppDbContext db) : EndpointWithoutRequest<List<StockLotResponse>>
{
    public override void Configure()
    {
        Get("/v1/stock/lots");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller("stock.read");
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var (items, total) = await LotViews.List(db, LotFilter.Of(parameters), page, size, ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(items, ct);
    }
}

/// <summary>GET /v1/stock/lots/{id}: the lot (or serial number) and where it is</summary>
public sealed class GetLot(AppDbContext db) : Endpoint<RecordPath, StockLotResponse>
{
    public override void Configure()
    {
        Get("/v1/stock/lots/{recordId}");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        await this.Caller("stock.read");
        await Send.OkAsync(await LotViews.One(db, id, ct), ct);
    }
}

/// <summary>GET /v1/stock/lots/{id}/trace: the lot and its path, every movement with its document and partner</summary>
public sealed class TraceLot(AppDbContext db) : Endpoint<RecordPath, StockLotTraceResponse>
{
    public override void Configure()
    {
        Get("/v1/stock/lots/{recordId}/trace");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var id = Ids.FromPath(path.RecordId);
        await this.Caller("stock.read");
        var lot = await LotViews.One(db, id, ct);
        await Send.OkAsync(new StockLotTraceResponse(lot, await LotViews.Trace(db, id, ct)), ct);
    }
}
