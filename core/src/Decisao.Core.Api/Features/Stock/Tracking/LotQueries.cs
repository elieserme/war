using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockEndpoints
{
    private static async Task<IResult> ListLotsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var paging = PageRequest.Parse(ctx.Request.Query);
        var productId = ParseOptionalGuid(ctx.Request.Query, "productId");
        var warehouseId = ParseOptionalGuid(ctx.Request.Query, "warehouseId");
        var storeId = ParseOptionalGuid(ctx.Request.Query, "storeId");
        var q = (ctx.Request.Query["q"].FirstOrDefault() ?? string.Empty).Trim();
        var code = (ctx.Request.Query["code"].FirstOrDefault() ?? string.Empty).Trim();
        var kind = (ctx.Request.Query["kind"].FirstOrDefault() ?? string.Empty).Trim();
        var inStock = IsFlagTrue(ctx.Request.Query, "inStock");
        var expiresBefore = ParseOptionalDate(ctx.Request.Query, "expiresBefore");
        if (kind.Length > 0 && kind is not ("lot" or "serial"))
            throw ProblemException.BadRequest("Valor inválido no filtro 'kind'.");

        var (items, total) = await QueryLotsAsync(
            db, caller, productId, warehouseId, storeId, q, code, kind, inStock, expiresBefore, null, paging, ct);

        PaginationHeaders.Apply(ctx, paging, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> GetLotAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "stock.read", ct);
        var (items, _) = await QueryLotsAsync(
            db, caller, null, null, null, string.Empty, string.Empty, string.Empty, false, null, [id], null, ct);
        if (items.Count == 0) throw ProblemException.NotFound();
        return Results.Json(items[0]!.AsObject(), AppJsonContext.Default.JsonObject);
    }

    private static async Task<(JsonArray Items, long Total)> QueryLotsAsync(
        DbSession db,
        ITenantContext caller,
        Guid? productId,
        Guid? warehouseId,
        Guid? storeId,
        string q,
        string code,
        string kind,
        bool inStock,
        DateOnly? expiresBefore,
        Guid[]? ids,
        PageRequest? paging,
        CancellationToken ct)
    {
        const string fromSql = " from stock_lot l join active_product p on p.company_uuid = l.company_uuid and p.id = l.product_id";
        return await db.ReadInScopeAsync(caller, async (conn, token) =>
        {
            var where = new SqlQueryBuilder(" where l.tenant_id = ").BindActiveTenant(caller, "l.");
            if (productId.HasValue) where.Push(" and l.product_id = ").Bind(productId.Value);
            if (kind.Length > 0) where.Push(" and l.kind = ").Bind(kind);
            if (code.Length > 0) where.Push(" and l.code = ").Bind(code);
            if (q.Length > 0)
            {
                var pattern = SqlQueryBuilder.SearchPattern(q);
                where.Push(" and (public.search_text(l.code) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.name) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.sku) like public.search_text(").Bind(pattern)
                     .Push(") escape '!' or public.search_text(p.barcode) like public.search_text(").Bind(pattern)
                     .Push(") escape '!')");
            }
            if (expiresBefore.HasValue)
                where.Push(" and l.expiration_date <= ").Bind(expiresBefore.Value);
            if (ids is { Length: > 0 })
                where.Push(" and l.id = any(").Bind(ids).Push(")");
            if (inStock || warehouseId.HasValue || storeId.HasValue)
            {
                where.Push(" and exists (select 1 from stock_lot_balance lb join active_warehouse w on w.company_uuid = lb.company_uuid and w.id = lb.warehouse_id where lb.company_uuid = l.company_uuid and lb.lot_id = l.id");
                if (warehouseId.HasValue) where.Push(" and lb.warehouse_id = ").Bind(warehouseId.Value);
                if (storeId.HasValue) where.Push(" and w.store_id = ").Bind(storeId.Value);
                where.Push(inStock ? " and lb.quantity > 0)" : " and lb.quantity <> 0)");
            }

            var batch = new PgReadBatch(conn);
            if (paging.HasValue)
                batch.Add("select count(*)" + fromSql + where.Sql, where.Parameters);

            var limitSql = paging.HasValue ? $" offset {paging.Value.Offset} limit {paging.Value.Size}" : string.Empty;
            batch.Add($"""
                select l.id, l.product_id, p.sku, p.name, p.location, l.kind, l.code, l.expiration_date,
                       l.manufacturing_date, l.created_at
                {fromSql}{where.Sql}
                order by l.expiration_date nulls last, p.name, l.code, l.id{limitSql}
                """, where.Parameters);

            long total;
            var rows = new List<(Guid Id, Guid ProductId, string Sku, string Name, string? Location, string Kind, string Code, DateOnly? Exp, DateOnly? Man, DateTimeOffset CreatedAt)>();
            await using (var r = await batch.ExecuteReaderAsync(token))
            {
                total = await ReadPageTotalAsync(r, paging, token);
                while (await r.ReadAsync(token))
                {
                    rows.Add((
                        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
                        r.IsDBNull(4) ? null : r.GetString(4),
                        r.GetString(5), r.GetString(6),
                        r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7),
                        r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8),
                        r.GetFieldValue<DateTimeOffset>(9)));
                }
            }

            var balancesByLot = new Dictionary<Guid, List<(Guid WarehouseId, string Code, string Name, Guid StoreId, string StoreName, decimal Qty)>>();
            if (rows.Count > 0)
            {
                var bCmd = conn.Sql("""
                    select lb.lot_id, lb.warehouse_id, w.code, w.name, w.store_id, s.name, lb.quantity
                    from stock_lot_balance lb
                    join active_warehouse w on w.company_uuid = lb.company_uuid and w.id = lb.warehouse_id
                    join active_store s on s.company_uuid = w.company_uuid and s.id = w.store_id
                    where lb.tenant_id = $1 and lb.company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and lb.lot_id = any($3) and lb.quantity <> 0
                    order by lb.lot_id, w.code, lb.id
                    """);
                await using var br = await bCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, rows.Select(x => x.Id).ToArray()], cancellationToken: token);
                while (await br.ReadAsync(token))
                {
                    var lid = br.GetGuid(0);
                    if (!balancesByLot.TryGetValue(lid, out var list)) balancesByLot[lid] = list = [];
                    list.Add((br.GetGuid(1), br.GetString(2), br.GetString(3), br.GetGuid(4), br.GetString(5), br.GetDecimal(6)));
                }
            }

            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var arr = new JsonArray();
            foreach (var l in rows)
            {
                var qty = 0m;
                var balArr = new JsonArray();
                if (balancesByLot.TryGetValue(l.Id, out var bList))
                {
                    foreach (var b in bList)
                    {
                        qty += b.Qty;
                        balArr.Add((JsonNode)new JsonObject
                        {
                            ["warehouseId"] = b.WarehouseId.ToString(),
                            ["warehouseCode"] = b.Code,
                            ["warehouseName"] = b.Name,
                            ["storeId"] = b.StoreId.ToString(),
                            ["storeName"] = b.StoreName,
                            ["quantity"] = FormatScale(b.Qty, 4)
                        });
                    }
                }
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = l.Id.ToString(),
                    ["productId"] = l.ProductId.ToString(),
                    ["sku"] = l.Sku,
                    ["name"] = l.Name,
                    ["kind"] = l.Kind,
                    ["code"] = l.Code,
                    ["expirationDate"] = l.Exp?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["manufacturingDate"] = l.Man?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["expired"] = l.Exp.HasValue && l.Exp.Value < today,
                    ["quantity"] = FormatScale(qty, 4),
                    ["location"] = l.Location,
                    ["balances"] = balArr,
                    ["createdAt"] = l.CreatedAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
                });
            }

            return (arr, total);
        }, ct);
    }
}
