using System.Globalization;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> ListMovementsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var productId = ParseOptionalGuid(ctx.Request.Query, "productId");
        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var sourceId = ParseOptionalGuid(ctx.Request.Query, "sourceId");
        var reason = (ctx.Request.Query["reason"].FirstOrDefault() ?? string.Empty).Trim();
        var direction = (ctx.Request.Query["direction"].FirstOrDefault() ?? string.Empty).Trim();
        var sourceType = (ctx.Request.Query["sourceType"].FirstOrDefault() ?? string.Empty).Trim();
        var fromDate = ParseOptionalDate(ctx.Request.Query, "dateFrom") ?? ParseOptionalDate(ctx.Request.Query, "from");
        var toDate = ParseOptionalDate(ctx.Request.Query, "dateTo") ?? ParseOptionalDate(ctx.Request.Query, "to");

        var (items, total) = await QueryMovementsAsync(
            db, caller, productId, warehouseId, sourceId, reason, direction, sourceType, fromDate, toDate, null, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<IResult> GetProductMovementsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var withCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var exists = await ProductsEndpoints.ExistsAsync(db, caller, id, ct);
        if (!exists) throw ProblemException.NotFound();

        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var (items, total) = await QueryMovementsAsync(
            db, caller, id, warehouseId, null, string.Empty, string.Empty, string.Empty, null, null, null, paging, withCost, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Ok(items);
    }

    private static async Task<(StockMovementItemResponse[] Items, long Total)> QueryMovementsAsync(
        DbSession db,
        ITenantContext caller,
        Guid? productId,
        Guid? warehouseId,
        Guid? sourceId,
        string reason,
        string direction,
        string sourceType,
        DateOnly? fromDate,
        DateOnly? toDate,
        Guid[]? ids,
        PageRequest? paging,
        bool withCost,
        CancellationToken ct)
    {
        return await db.ReadInScopeAsync(caller, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where m.tenant_id = ").BindActiveTenant(caller, "m.");
            if (productId.HasValue) where.Push(" and m.product_id = ").Bind(productId.Value);
            if (warehouseId.HasValue) where.Push(" and m.warehouse_id = ").Bind(warehouseId.Value);
            if (sourceId.HasValue) where.Push(" and m.source_id = ").Bind(sourceId.Value);
            if (!string.IsNullOrEmpty(reason)) where.Push(" and m.reason = ").Bind(reason);
            if (!string.IsNullOrEmpty(direction)) where.Push(" and m.direction = ").Bind(direction);
            if (!string.IsNullOrEmpty(sourceType)) where.Push(" and m.source_type = ").Bind(sourceType);
            if (fromDate.HasValue) where.Push(" and m.occurred_at >= ").Bind(new DateTimeOffset(fromDate.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            if (toDate.HasValue) where.Push(" and m.occurred_at < ").Bind(new DateTimeOffset(toDate.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)));
            if (ids is not null) where.Push(" and m.id = any(").Bind(ids).Push(")");

            var batch = new PgReadBatch(conn);
            if (paging.HasValue)
                batch.Add($"select count(*) from stock_movement m {where.Sql}", where.Parameters);

            var limitClause = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            batch.Add($"""
                select m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code, m.direction, m.reason,
                       m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after,
                       m.source_type, m.source_id, m.reversal_of, m.notes, m.occurred_at, m.created_by
                from stock_movement m
                join active_product p on p.company_uuid = m.company_uuid and p.id = m.product_id
                join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
                {where.Sql}
                order by m.occurred_at desc, m.id desc
                {limitClause}
                """, where.Parameters);

            long total;
            var rawList = new List<(Guid Id, StockMovementItemResponse Dto)>();
            await using (var r = await batch.ExecuteReaderAsync(token))
            {
                total = await ReadPageTotalAsync(r, paging, token);
                while (await r.ReadAsync(token))
                {
                    var mid = r.GetGuid(0);
                    rawList.Add((mid, new StockMovementItemResponse(
                        mid,
                        r.GetGuid(1),
                        r.GetString(2),
                        r.GetString(3),
                        r.GetGuid(4),
                        r.GetString(5),
                        r.GetString(6),
                        r.GetString(7),
                        FormatScale(r.GetDecimal(8), 4),
                        withCost ? FormatScale(r.GetDecimal(9), 4) : null,
                        withCost ? FormatScale(r.GetDecimal(10), 2) : null,
                        FormatScale(r.GetDecimal(11), 4),
                        withCost ? FormatScale(r.GetDecimal(12), 4) : null,
                        r.IsDBNull(13) ? null : r.GetString(13),
                        r.IsDBNull(14) ? null : r.GetGuid(14),
                        r.IsDBNull(15) ? null : r.GetGuid(15),
                        r.IsDBNull(16) ? null : r.GetString(16),
                        r.GetFieldValue<DateTimeOffset>(17).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        r.IsDBNull(18) ? null : r.GetGuid(18),
                        [])));
                }
            }

            if (rawList.Count == 0)
                return ([], total);

            var lotMap = await LoadMovementLotsAsync(conn, caller, rawList.Select(x => x.Id).ToArray(), token);
            var finalItems = rawList.Select(x =>
                lotMap.TryGetValue(x.Id, out var lots) ? x.Dto with { Lots = [.. lots] } : x.Dto).ToArray();

            return (finalItems, total);
        }, ct);
    }

    private static async Task<Dictionary<Guid, List<StockMovementLotItem>>> LoadMovementLotsAsync(NpgsqlConnection conn, ITenantContext caller, Guid[] movementIds, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<StockMovementLotItem>>();
        var cmd = conn.Sql("""
            select ml.movement_id, ml.lot_id, l.code, ml.quantity
            from stock_movement_lot ml
            join stock_lot l on l.company_uuid = ml.company_uuid and l.id = ml.lot_id
            where ml.tenant_id = $1 and ml.company_uuid = $2
              and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
              and ml.movement_id = any($3)
            order by ml.movement_id, l.code
            """);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, movementIds], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(new StockMovementLotItem(r.GetGuid(1), r.GetString(2), FormatScale(r.GetDecimal(3), 4)));
        }
        return map;
    }
}
