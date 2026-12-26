using System.Globalization;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> ListBalancesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var storeId = ParseOptionalGuid(ctx.Request.Query, "storeId");
        var categoryId = ParseOptionalGuid(ctx.Request.Query, "categoryId");
        var productIds = ParseGuidList(ctx.Request.Query, "productId", MaxProductIds);
        var q = (ctx.Request.Query["q"].FirstOrDefault() ?? string.Empty).Trim();
        var belowMin = IsFlagTrue(ctx.Request.Query, "belowMin");
        var nonZero = IsFlagTrue(ctx.Request.Query, "nonZero");

        var (items, total) = await QueryBalancesAsync(
            db, caller, warehouseId, storeId, categoryId, productIds, q, belowMin, nonZero, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetProductStockAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var exists = await ProductsEndpoints.ExistsAsync(db, caller, id, ct);
        if (!exists) throw ProblemException.NotFound();

        var (items, _) = await QueryBalancesAsync(
            db, caller, null, null, null, [id], string.Empty, false, false, null, withCost, ct);

        return Results.Ok(items);
    }

    private static async Task<(StockBalanceItemResponse[] Items, long Total)> QueryBalancesAsync(
        DbSession db,
        CallerContext caller,
        Guid? warehouseId,
        Guid? storeId,
        Guid? categoryId,
        Guid[] productIds,
        string q,
        bool belowMin,
        bool nonZero,
        PageRequest? paging,
        bool withCost,
        CancellationToken ct)
    {
        const string fromSql = """
            from stock_balance b
            join active_product p on p.tenant_id = b.tenant_id and p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            """;

        return await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where b.tenant_id = ").BindTenant(caller, "b.");
            if (warehouseId.HasValue) where.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
            if (storeId.HasValue) where.Push(" and w.store_id = ").Bind(storeId.Value);
            if (caller.HasStoreRestriction) where.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            if (productIds.Length > 0) where.Push(" and b.product_id = any(").Bind(productIds).Push(")");
            if (categoryId.HasValue)
            {
                // Evaluate the tree once, avoiding a product lookup per balance/category pair under RLS.
                where.Push(" and p.category_id = any(array");
                ProductsEndpoints.PushSubcategoriesSql(where, caller, categoryId.Value);
                where.Push(")");
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = SqlQueryBuilder.SearchPattern(q);
                where.Push(" and (public.search_text(p.name) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.sku) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.barcode) like public.search_text(").Bind(pattern)
                     .Push(") escape '!')");
            }
            if (belowMin) where.Push(" and b.quantity < p.min_stock");
            if (nonZero) where.Push(" and b.quantity <> 0");

            var batch = DbSession.CreateScopedRead(conn, caller);
            if (paging.HasValue)
                batch.Add($"select count(*) {fromSql} {where.Sql}", where.Parameters);

            var limitClause = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            batch.Add($"""
                select b.product_id, p.sku, p.name, b.warehouse_id, w.code, w.name, w.store_id,
                       b.quantity, b.reserved_quantity, b.average_cost, p.min_stock, b.last_movement_at
                {fromSql}
                {where.Sql}
                order by p.name, w.code, b.id
                {limitClause}
                """, where.Parameters);

            var list = new List<StockBalanceItemResponse>();
            await using var r = await batch.ExecuteReaderAsync(token);
            await r.NextResultAsync(token);
            var total = await ReadPageTotalAsync(r, paging, token);
            while (await r.ReadAsync(token))
            {
                var qty = r.GetDecimal(7);
                var reserved = r.GetDecimal(8);
                var avgCost = r.GetDecimal(9);
                var minStock = r.GetDecimal(10);
                list.Add(new StockBalanceItemResponse(
                    r.GetGuid(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetGuid(3),
                    r.GetString(4),
                    r.GetString(5),
                    r.GetGuid(6),
                    FormatScale(qty, 4),
                    FormatScale(reserved, 4),
                    FormatScale(qty - reserved, 4),
                    withCost ? FormatScale(avgCost, 4) : null,
                    FormatScale(minStock, 4),
                    r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)));
            }
            return (list.ToArray(), total);
        }, ct);
    }
}
