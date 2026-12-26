using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> ListInvitationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.read", ct);
        var now = DateTimeOffset.UtcNow;

        var items = await db.GlobalAsync(async (conn, ct2) =>
        {
            var cmd = conn.Sql("""
                select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
                from public.invitation
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and company_id = $1
                order by created_at desc, id desc
                """);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId], cancellationToken: ct2);
            while (await r.ReadAsync(ct2))
            {
                var row = ReadInvitationRow(r);
                arr.Add((JsonNode)ToInvitationJson(row, now));
            }
            return arr;
        }, ct);

        return AuthParitySupport.JsonResult(items);
    }
}
