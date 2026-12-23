using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> AccessAuditAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        ctx.Response.Headers.CacheControl = "no-store";
        var query = ctx.Request.Query;
        var actor = query["actorEmail"].ToString().Trim().ToLowerInvariant();
        var account = query["accountEmail"].ToString().Trim().ToLowerInvariant();
        var action = query["action"].ToString().Trim();
        var after = query["after"].ToString();
        var size = 25;
        if (query.ContainsKey("size") && (!int.TryParse(query["size"], out size) || size is < 1 or > 100))
            throw ProblemException.Invalid("size", "Informe de 1 a 100 eventos.");

        var page = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var lastId = Guid.Empty;
            var lastTime = DateTimeOffset.MaxValue;
            if (after.Length > 0)
            {
                if (!Guid.TryParse(after, out lastId))
                    throw ProblemException.Invalid("after", "Cursor inválido.");
                await using var cursor = new NpgsqlCommand("""
                    select created_at from platform_audit where id = $1 and target_type = 'account'
                    """, conn);
                cursor.Parameters.AddWithValue(lastId);
                if (await cursor.ExecuteScalarAsync(token) is not DateTime time)
                    throw ProblemException.Invalid("after", "Cursor inválido.");
                lastTime = new DateTimeOffset(time);
            }
            await using var cmd = new NpgsqlCommand("""
                select l.id, l.created_at, l.action, target.email, actor.email, l.data->>'reason'
                from platform_audit l
                join platform_account target on target.id::text = l.target_id
                left join platform_account actor on actor.id = l.account_id
                where l.target_type = 'account'
                  and ($1 = '' or actor.email = $1) and ($2 = '' or target.email = $2)
                  and ($3 = '' or l.action = $3)
                  and (l.created_at, l.id) < ($4, $5)
                order by l.created_at desc, l.id desc limit $6
                """, conn);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(account);
            cmd.Parameters.AddWithValue(action);
            cmd.Parameters.AddWithValue(lastTime);
            cmd.Parameters.AddWithValue(lastId);
            cmd.Parameters.AddWithValue(size + 1);
            var items = new JsonArray();
            string? next = null;
            await using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                if (items.Count == size)
                {
                    next = items[size - 1]!["id"]!.GetValue<string>();
                    break;
                }
                items.Add((JsonNode)new JsonObject
                {
                    ["id"] = reader.GetGuid(0).ToString(),
                    ["createdAt"] = PlatformShared.FormatInstant(reader.GetFieldValue<DateTimeOffset>(1)),
                    ["action"] = reader.GetString(2),
                    ["accountEmail"] = reader.GetString(3),
                    ["actorEmail"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ["reason"] = reader.IsDBNull(5) ? null : reader.GetString(5)
                });
            }
            return new JsonObject { ["items"] = items, ["next"] = next };
        }, ct);
        return PlatformShared.JsonOk(page);
    }
}
