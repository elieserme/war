using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Platform;

public sealed record PlatformCompanyItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("legalName")] string LegalName,
    [property: JsonPropertyName("tradeName")] string TradeName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("blockedReason")] string? BlockedReason,
    [property: JsonPropertyName("subscriptionStatus")] string? SubscriptionStatus,
    [property: JsonPropertyName("cnpj")] string Cnpj,
    [property: JsonPropertyName("members")] long Members,
    [property: JsonPropertyName("owners")] string? Owners,
    [property: JsonPropertyName("plan")] string? Plan,
    [property: JsonPropertyName("lastAccessAt")] string? LastAccessAt,
    [property: JsonPropertyName("createdAt")] string? CreatedAt);

public static partial class PlatformEndpoints
{
    private static async Task<IResult> ListCompaniesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var subscription = ctx.Request.Query["subscription"].ToString().Trim();
        var q = ctx.Request.Query["q"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var where = new List<string> { "c.deleted_at is null" };
            var args = new List<object>();
            if (ctx.Request.Query.TryGetValue("partnerId", out var rawPartner))
            {
                if (!Guid.TryParse(rawPartner.ToString(), out var partnerId))
                    throw ProblemException.Invalid("partnerId", "Parceiro inválido.");
                args.Add(partnerId);
                where.Add($"s.partner_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(subscription))
            {
                args.Add(subscription);
                where.Add($"s.status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"c.status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(q))
            {
                args.Add($"%{q}%");
                var p = args.Count;
                where.Add($"(c.id ilike ${p} or c.legal_name ilike ${p} or c.trade_name ilike ${p} or c.email ilike ${p})");
            }

            // The Admin pager and its rows must use the same tenant subscription and filters.
            const string source = "from company c left join subscription s on s.tenant_id = c.tenant_id";
            var whereSql = "where " + string.Join(" and ", where);
            var cnt = conn.Sql($"select count(*) {source} {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], token) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select c.id, c.legal_name, c.trade_name, c.status, c.blocked_reason,
                       s.status, p.name, c.last_access_at, c.created_at,
                       (select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
                       (select string_agg(u.email, ', ' order by u.email)
                        from user_company uc join custom_user u on u.id = uc.user_id
                        where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles))
                {source}
                left join plan p on p.id = s.plan_id
                {whereSql}
                order by c.created_at desc nulls last, c.id
                limit ${lim} offset ${off}
                """);

            var list = new List<PlatformCompanyItem>();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: token);
            while (await r.ReadAsync(token))
            {
                list.Add(new PlatformCompanyItem(
                    Id: r.GetString(0),
                    LegalName: r.GetString(1),
                    TradeName: r.GetString(2),
                    Status: r.GetString(3),
                    BlockedReason: r.IsDBNull(4) ? null : r.GetString(4),
                    SubscriptionStatus: r.IsDBNull(5) ? null : r.GetString(5),
                    Cnpj: r.GetString(0),
                    Members: r.GetInt64(9),
                    Owners: r.IsDBNull(10) ? null : r.GetString(10),
                    Plan: r.IsDBNull(6) ? null : r.GetString(6),
                    LastAccessAt: r.IsDBNull(7) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
                    CreatedAt: r.IsDBNull(8) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(8))));
            }
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.PlatformCompanyItemArray);
    }
}
