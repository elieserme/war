using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> ListAuditAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var accountRaw = ctx.Request.Query["accountId"].ToString().Trim();
        var targetType = ctx.Request.Query["targetType"].ToString().Trim();
        var targetId = ctx.Request.Query["targetId"].ToString().Trim();

        Guid? accountId = null;
        if (!string.IsNullOrEmpty(accountRaw))
        {
            if (!Guid.TryParse(accountRaw, out var parsed))
                throw ProblemException.Invalid("accountId", "UUID inválido.");
            accountId = parsed;
        }

        var (items, total) = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var where = new List<string>();
            var args = new List<object>();
            if (accountId.HasValue)
            {
                args.Add(accountId.Value);
                where.Add($"l.account_id = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(targetType))
            {
                args.Add(targetType);
                where.Add($"l.target_type = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(targetId))
            {
                args.Add(targetId);
                where.Add($"l.target_id = ${args.Count}");
            }

            var whereSql = where.Count > 0 ? "where " + string.Join(" and ", where) : string.Empty;
            var cnt = conn.Sql($"select count(*) from platform_audit l {whereSql}");
            var totalCount = (long)(await cnt.ExecuteScalarAsync([.. args], tok) ?? 0L);

            args.Add(page.Size);
            var lim = args.Count;
            args.Add(page.Offset);
            var off = args.Count;

            var cmd = conn.Sql($"""
                select l.id, l.account_id, a.name, a.email, l.action, l.target_type, l.target_id, l.data::text, l.ip, l.created_at
                from platform_audit l
                left join platform_account a on a.id = l.account_id
                {whereSql}
                order by l.created_at desc, l.id desc
                limit ${lim} offset ${off}
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([.. args], cancellationToken: tok);
            while (await r.ReadAsync(tok))
            {
                JsonNode? dataNode = null;
                if (!r.IsDBNull(7))
                {
                    try { dataNode = JsonNode.Parse(r.GetString(7)); } catch { dataNode = new JsonObject(); }
                }

                arr.Add((JsonNode)new JsonObject
                {
                    ["id"] = r.GetGuid(0).ToString(),
                    ["accountId"] = r.IsDBNull(1) ? null : r.GetGuid(1).ToString(),
                    ["accountName"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["accountEmail"] = r.IsDBNull(3) ? null : r.GetString(3),
                    ["action"] = r.GetString(4),
                    ["targetType"] = r.IsDBNull(5) ? null : r.GetString(5),
                    ["targetId"] = r.IsDBNull(6) ? null : r.GetString(6),
                    ["data"] = dataNode ?? new JsonObject(),
                    ["ip"] = r.IsDBNull(8) ? null : r.GetString(8),
                    ["createdAt"] = PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(9))
                });
            }
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return PlatformShared.JsonOk(items);
    }
}
