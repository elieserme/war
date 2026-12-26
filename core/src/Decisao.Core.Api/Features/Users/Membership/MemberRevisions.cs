using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private static async Task<IResult> GetMemberRevisionsAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "users.audit", ct);

        var revisions = await db.ReadAsync(caller.CompanyId, async (conn, ct2) =>
        {
            var cmd = conn.Sql("""
                select ar.revision_id, ar.rev_type, rev."timestamp", rev.user_id, ar.data
                from public.audit_record ar
                join public.audit_revision rev on rev.company_uuid = ar.company_uuid and rev.id = ar.revision_id
                where (ar.tenant_id, ar.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and ar.entity_type = 'Membership' and ar.entity_id = $2
                order by ar.revision_id asc
                """);

            var arr = new JsonArray();
            await using (var r = await cmd.ExecuteReaderAsync([caller.CompanyId, id], cancellationToken: ct2))
            {
                while (await r.ReadAsync(ct2))
                {
                    var revType = r.GetInt16(1) switch
                    {
                        0 => "create",
                        1 => "update",
                        2 => "delete",
                        _ => "unknown"
                    };

                    arr.Add((JsonNode)new JsonObject
                    {
                        ["revision"] = r.GetInt64(0),
                        ["timestamp"] = AuthParitySupport.FormatInstant(DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2))),
                        ["userId"] = r.IsDBNull(3) ? null : r.GetGuid(3).ToString(),
                        ["type"] = revType,
                        ["data"] = JsonNode.Parse(r.GetString(4))
                    });
                }
            }
            if (arr.Count == 0)
            {
                var existsCmd = conn.Sql("select exists (select 1 from membership where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3)");
                if (!(bool)(await existsCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, id], ct2))!)
                    throw ProblemException.NotFound();
            }
            return arr;
        }, ct);

        return AuthParitySupport.JsonResult(revisions);
    }
}
