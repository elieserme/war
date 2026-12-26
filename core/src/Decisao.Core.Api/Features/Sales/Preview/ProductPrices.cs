using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static Task<Dictionary<Guid, ProductCalcInfo>> LoadPreviewProductsAsync(
        DbSession db, CallerContext caller, HashSet<Guid> productIds, CancellationToken ct) =>
        db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var map = new Dictionary<Guid, ProductCalcInfo>(productIds.Count);
            var batch = DbSession.CreateScopedRead(conn, caller);
            batch.Add("""
                select p.id, p.sku, p.name, p.active, p.allow_fraction, p.sale_price,
                       p.promo_price, p.promo_starts_at, p.promo_ends_at, coalesce(u.code, 'UN')
                from active_product p
                left join active_unit u on u.tenant_id = p.tenant_id and u.company_uuid = p.company_uuid and u.id = p.unit_id
                where p.tenant_id = $1 and p.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and p.id = any($3)
                """, [caller.TenantId, caller.CompanyUuid, productIds.ToArray()]);

            await using var r = await batch.ExecuteReaderAsync(token);
            await r.NextResultAsync(token);
            while (await r.ReadAsync(token))
            {
                map[r.GetGuid(0)] = new ProductCalcInfo(
                    Sku: r.GetString(1),
                    Name: r.GetString(2),
                    Active: r.GetBoolean(3),
                    AllowFraction: r.GetBoolean(4),
                    SalePrice: r.GetDecimal(5),
                    PromoPrice: r.IsDBNull(6) ? null : r.GetDecimal(6),
                    PromoStartsAt: r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
                    PromoEndsAt: r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
                    UnitCode: r.GetString(9));
            }
            return map;
        }, ct);

    private sealed record ProductCalcInfo(
        string Sku,
        string Name,
        bool Active,
        bool AllowFraction,
        decimal SalePrice,
        decimal? PromoPrice,
        DateTimeOffset? PromoStartsAt,
        DateTimeOffset? PromoEndsAt,
        string UnitCode);
}
