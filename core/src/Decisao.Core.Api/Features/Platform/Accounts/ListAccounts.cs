using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformAuthAccountsEndpoints
{
    private static async Task<IResult> ListAccountsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var arr = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            var cmd = conn.Sql("""
                select id, email, name, role, status, partner_id, totp_enabled_at, last_login_at, created_at
                from platform_account
                order by status, name
                """);
            var list = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([], cancellationToken: tok);
            while (await r.ReadAsync(tok))
                list.Add((JsonNode)PlatformShared.ReadAccountView(r));
            return list;
        }, ct);

        return PlatformShared.JsonOk(arr);
    }
}
