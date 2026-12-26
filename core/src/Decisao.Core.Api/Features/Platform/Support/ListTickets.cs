using System.Data.Common;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> ListTicketsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        return await QueryTicketsAsync(ctx, db, null, ct);
    }

    private static async Task<IResult> QueryTicketsAsync(HttpContext ctx, DbSession db, CallerContext? caller, CancellationToken ct)
    {
        var page = PageRequest.Parse(ctx.Request.Query);
        var status = ctx.Request.Query["status"].ToString().Trim();
        var companyId = caller?.CompanyId ?? ctx.Request.Query["companyId"].ToString().Trim().ToUpperInvariant();
        var category = ctx.Request.Query["category"].ToString().Trim();
        var q = ctx.Request.Query["q"].ToString().Trim();

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (caller is not null)
            {
                args.Add(caller.TenantId);
                where.Add($"t.tenant_id = ${args.Count}");
                args.Add(caller.CompanyUuid);
                where.Add($"t.company_uuid = ${args.Count}");
            }
            if (caller is not null && (!caller.Can("support.manage") || ctx.Request.Query["mine"] == "true"))
            {
                args.Add(caller.UserId);
                where.Add($"t.user_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(status))
            {
                if (status == "open")
                    where.Add("t.status <> 'closed'");
                else
                {
                    args.Add(status);
                    where.Add($"t.status = ${args.Count}");
                }
            }
            if (!string.IsNullOrEmpty(companyId))
            {
                args.Add(companyId);
                where.Add($"t.company_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(category))
            {
                args.Add(category);
                where.Add($"t.category = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(q))
            {
                args.Add(PlatformShared.EscapeLike(q));
                var pLike = args.Count;
                args.Add(q.ToUpperInvariant());
                var pUpper = args.Count;
                args.Add(q);
                var pExact = args.Count;
                where.Add($"(t.subject ilike ${pLike} escape '\\' or c.trade_name ilike ${pLike} escape '\\' or c.legal_name ilike ${pLike} escape '\\' or t.company_id = ${pUpper} or t.number::text = ${pExact})");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from support_ticket t join company c on c.id = t.company_id and c.company_uuid = t.company_uuid {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select t.id, t.number, t.company_id, c.trade_name, t.user_id, u.name, u.email,
                       t.subject, t.category, t.status, t.opened_by, t.last_message_at,
                       (select m.author from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id order by m.created_at desc, m.id desc limit 1),
                       (select count(*) from support_message m where m.company_uuid = t.company_uuid and m.ticket_id = t.id),
                       t.created_at, t.closed_at
                from support_ticket t
                join company c on c.id = t.company_id and c.company_uuid = t.company_uuid
                left join custom_user u on u.id = t.user_id
                {whereSql}
                order by t.last_message_at desc, t.number desc
                limit ${lim} offset ${off}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                arr.Add((JsonNode)ReadTicketSummary(r));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }

    private static async Task<IResult> GetTicketAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var detail = await db.ReadGlobalAsync((conn, tok) => LoadTicketDetailAsync(conn, storage, settings, id, tok), ct);
        return PlatformShared.JsonOk(detail);
    }

    private static JsonObject ReadTicketSummary(DbDataReader r)
    {
        var closedAt = r.IsDBNull(15) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(15);
        JsonObject? userObj = r.IsDBNull(4) ? null : new JsonObject
        {
            ["id"] = r.GetGuid(4).ToString(),
            ["name"] = r.IsDBNull(5) ? null : r.GetString(5),
            ["email"] = r.IsDBNull(6) ? null : r.GetString(6)
        };

        return new JsonObject
        {
            ["id"] = r.GetGuid(0).ToString(),
            ["number"] = r.GetInt64(1),
            ["companyId"] = r.GetString(2),
            ["companyName"] = r.GetString(3),
            ["user"] = userObj,
            ["subject"] = r.GetString(7),
            ["category"] = r.GetString(8),
            ["status"] = r.GetString(9),
            ["openedBy"] = r.GetString(10),
            ["lastMessageAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(11)),
            ["lastAuthor"] = r.IsDBNull(12) ? null : r.GetString(12),
            ["messageCount"] = r.GetInt64(13),
            ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(14)),
            ["closedAt"] = PlatformShared.FormatInstant(closedAt),
            ["reopenUntil"] = closedAt.HasValue ? PlatformShared.FormatInstant(closedAt.Value.AddDays(ReopenDays)) : null
        };
    }

    private const int ReopenDays = 7;
}
