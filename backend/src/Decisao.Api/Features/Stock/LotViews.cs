using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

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
    private sealed class LotRow
    {
        public required Domain.Entities.StockLot L { get; init; }
        public required string Sku { get; init; }
        public required string Name { get; init; }
        public string? Barcode { get; init; }
        public string? Location { get; init; }
    }

    private static IQueryable<LotRow> Query(AppDbContext db, LotFilter f)
    {
        var query = from l in db.StockLots.AsNoTracking()
                    join p in db.Products.AsNoTracking() on l.ProductId equals p.Id
                    select new LotRow { L = l, Sku = p.Sku, Name = p.Name, Barcode = p.Barcode, Location = p.Location };
        if (f.Product is { } product)
        {
            query = query.Where(r => r.L.ProductId == product);
        }
        if (f.Kind is { } kind)
        {
            query = query.Where(r => r.L.Kind == kind);
        }
        if (f.Code?.Trim() is { Length: > 0 } code)
        {
            query = query.Where(r => r.L.Code == code);
        }
        if (f.Q?.Trim() is { Length: > 0 } text)
        {
            var pattern = "%" + ListQuery.EscapeLike(text) + "%";
            query = query.Where(r => EF.Functions.Like(AppDbContext.SearchText(r.L.Code), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.Name), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.Sku), AppDbContext.SearchText(pattern), "!")
                || EF.Functions.Like(AppDbContext.SearchText(r.Barcode), AppDbContext.SearchText(pattern), "!"));
        }
        if (f.ExpiresBefore is { } day)
        {
            query = query.Where(r => r.L.ExpirationDate <= day);
        }
        if (f.Ids is { } ids)
        {
            query = query.Where(r => ids.Contains(r.L.Id));
        }
        if (f.InStock || f.Warehouse is not null || f.Store is not null)
        {
            var (warehouse, store, inStock) = (f.Warehouse, f.Store, f.InStock);
            var scope = from b in db.StockLotBalances.AsNoTracking()
                        join w in db.Warehouses.AsNoTracking() on b.WarehouseId equals w.Id
                        where (warehouse == null || b.WarehouseId == warehouse) && (store == null || w.StoreId == store)
                            && (inStock ? b.Quantity > 0 : b.Quantity != 0)
                        select b.LotId;
            query = query.Where(r => scope.Contains(r.L.Id));
        }
        return query;
    }

    /// <summary>The lots of the filter, the first to expire first, and how many there are</summary>
    public static async Task<(List<StockLotResponse> Items, long Total)> List(AppDbContext db, LotFilter f, int? page, int? size,
        CancellationToken ct)
    {
        var query = Query(db, f);
        var total = await query.LongCountAsync(ct);
        var ordered = query.OrderBy(r => r.L.ExpirationDate == null).ThenBy(r => r.L.ExpirationDate).ThenBy(r => r.Name)
            .ThenBy(r => r.L.Code).ThenBy(r => r.L.Id);
        var rows = page is { } p && size is { } s ? await ordered.Skip(p * s).Take(s).ToListAsync(ct) : await ordered.ToListAsync(ct);
        var ids = rows.Select(r => r.L.Id).ToList();
        var places = (await (from b in db.StockLotBalances.AsNoTracking()
                             join w in db.Warehouses.AsNoTracking() on b.WarehouseId equals w.Id
                             join st in db.Stores.AsNoTracking() on w.StoreId equals st.Id
                             where ids.Contains(b.LotId) && b.Quantity != 0
                             orderby b.LotId, w.Code, b.Id
                             select new { b.LotId, Place = new StockLotPlaceResponse(b.WarehouseId, w.Code, w.Name, w.StoreId, st.Name, b.Quantity) })
                .ToListAsync(ct)).GroupBy(x => x.LotId).ToDictionary(g => g.Key, g => g.Select(x => x.Place).ToList());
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

    /// <summary>
    /// Every movement of the lot, oldest first: the quantity of the lot, the warehouse, the
    /// document (its code) and the partner of it (the supplier of a purchase, the customer of a
    /// sale or of a service order)
    /// </summary>
    public static async Task<List<StockLotEventResponse>> Trace(AppDbContext db, Guid lot, CancellationToken ct)
    {
        var rows = await (from ml in db.StockMovementLots.AsNoTracking()
                          join m in db.StockMovements.AsNoTracking() on ml.MovementId equals m.Id
                          join w in db.Warehouses.AsNoTracking() on m.WarehouseId equals w.Id
                          join st in db.Stores.AsNoTracking() on w.StoreId equals st.Id
                          where ml.LotId == lot
                          orderby m.OccurredAt, m.Id
                          select new { M = m, ml.Quantity, WarehouseCode = w.Code, WarehouseName = w.Name, w.StoreId, StoreName = st.Name })
            .ToListAsync(ct);
        List<Guid> Sources(string type) => rows.Where(r => r.M.SourceType == type && r.M.SourceId != null)
            .Select(r => r.M.SourceId!.Value).Distinct().ToList();
        var (receiptIds, saleIds, orderIds, transferIds, countIds) =
            (Sources("purchase_receipt"), Sources("sales_order"), Sources("service_order"), Sources("stock_transfer"), Sources("inventory_count"));
        var receipts = await db.PurchaseReceipts.AsNoTracking().Where(x => receiptIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.SupplierId }).ToDictionaryAsync(x => x.Id, ct);
        var sales = await db.SalesOrders.AsNoTracking().Where(x => saleIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.CustomerId, x.CustomerName, x.CustomerDocument }).ToDictionaryAsync(x => x.Id, ct);
        var orders = await db.ServiceOrders.AsNoTracking().Where(x => orderIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code, x.CustomerId }).ToDictionaryAsync(x => x.Id, ct);
        var transfers = await db.StockTransfers.AsNoTracking().Where(x => transferIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code }).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var counts = await db.InventoryCounts.AsNoTracking().Where(x => countIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Code }).ToDictionaryAsync(x => x.Id, x => x.Code, ct);
        var partnerIds = receipts.Values.Select(r => (Guid?)r.SupplierId).Concat(sales.Values.Select(s => s.CustomerId))
            .Concat(orders.Values.Select(o => (Guid?)o.CustomerId)).OfType<Guid>().Distinct().ToList();
        var partners = await db.Partners.AsNoTracking().Where(p => partnerIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.Document }).ToDictionaryAsync(p => p.Id, ct);
        return rows.Select(r =>
        {
            var m = r.M;
            string? code = null, role = null, name = null, document = null;
            Guid? partner = null;
            var source = m.SourceId ?? Guid.Empty;
            switch (m.SourceType)
            {
                case "purchase_receipt" when receipts.TryGetValue(source, out var receipt):
                    (code, role, partner) = (receipt.Code, "supplier", receipt.SupplierId);
                    break;
                case "sales_order" when sales.TryGetValue(source, out var sale):
                    (code, role, partner, name, document) = (sale.Code, "customer", sale.CustomerId, sale.CustomerName, sale.CustomerDocument);
                    break;
                case "service_order" when orders.TryGetValue(source, out var order):
                    (code, role, partner) = (order.Code, "customer", order.CustomerId);
                    break;
                case "stock_transfer" when transfers.TryGetValue(source, out var transfer):
                    code = transfer;
                    break;
                case "inventory_count" when counts.TryGetValue(source, out var count):
                    code = count;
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
