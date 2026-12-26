using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> ListPartnerCommissionsAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        await EnsurePartnerExistsAsync(db, id, ct);
        return await ListPartnerCommissionsCoreAsync(ctx, db, id, ct);
    }

    private static async Task<IResult> ListPartnerCommissionsCoreAsync(HttpContext ctx, DbSession db, Guid partnerId, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var unpaidOnly = string.Equals(ctx.Request.Query["unpaid"].ToString().Trim(), "true", StringComparison.OrdinalIgnoreCase);

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var unpaidSql = unpaidOnly ? " and c.payout_id is null" : string.Empty;
            var cnt = conn.Sql($"select count(*) from partner_commission c where c.partner_id = $1{unpaidSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([partnerId], tok) ?? 0L);

            var cmd = conn.Sql($"""
                select c.id, c.company_id, c.company_name, c.invoice_id, i.number, i.period_start,
                       c.base, c.percent, c.amount, c.payout_id, c.created_at
                from partner_commission c
                join invoice i on i.id = c.invoice_id
                where c.partner_id = $1{unpaidSql}
                order by c.created_at desc, c.id
                limit $2 offset $3
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([partnerId, page.Size, page.Offset], cancellationToken: tok);
            while (await r.ReadAsync(tok))
            {
                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["companyId"] = r.GetString(1),
                    ["companyName"] = r.GetString(2),
                    ["invoiceId"] = r.GetGuid(3).ToString(),
                    ["invoiceNumber"] = r.GetInt64(4),
                    ["periodStart"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["base"] = PlatformShared.FormatMoney(r.GetDecimal(6)),
                    ["percent"] = PlatformShared.FormatMoney(r.GetDecimal(7)),
                    ["amount"] = PlatformShared.FormatMoney(r.GetDecimal(8)),
                    ["payoutId"] = r.IsDBNull(9) ? null : r.GetGuid(9).ToString(),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(10))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }
}
