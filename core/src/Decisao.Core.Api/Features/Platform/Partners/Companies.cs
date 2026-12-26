using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> ListPartnerCompaniesAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerCompaniesCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> ListPartnerCompaniesCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cnt = conn.Sql("select count(*) from subscription where partner_id = $1");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([partnerId], tok) ?? 0L);

            var cmd = conn.Sql("""
                select c.id, c.trade_name, c.status, p.name, s.status, s.partner_since, c.created_at,
                       (select coalesce(sum(pc.amount), 0) from partner_commission pc where pc.partner_id = $1 and pc.company_id = c.id)
                from subscription s
                join company c on c.id = s.company_id
                join plan p on p.id = s.plan_id
                where s.partner_id = $1
                order by s.partner_since is null, s.partner_since desc, c.id
                limit $2 offset $3
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([partnerId, page.Size, page.Offset], cancellationToken: tok);
            while (await r.ReadAsync(tok))
            {
                var cid = r.GetString(0);
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = cid,
                    ["cnpj"] = cid,
                    ["tradeName"] = r.GetString(1),
                    ["status"] = r.GetString(2),
                    ["plan"] = r.GetString(3),
                    ["subscriptionStatus"] = r.GetString(4),
                    ["partnerSince"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["createdAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
                    ["earned"] = PlatformShared.FormatMoney(r.GetDecimal(7))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }
}
