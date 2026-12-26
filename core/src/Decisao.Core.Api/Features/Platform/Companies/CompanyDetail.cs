using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformTenantsUsersEndpoints
{
    private static async Task<IResult> GetCompanyAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        return await CompanyResultAsync(db, id, ct);
    }

    private static async Task<IResult> CompanyResultAsync(DbSession db, string id, CancellationToken ct) =>
        PlatformShared.JsonOk(await db.ReadGlobalAsync((conn, token) => LoadCompanyDetailAsync(conn, id, token), ct));

    private static async Task<JsonObject> LoadCompanyDetailAsync(NpgsqlConnection conn, string id, CancellationToken ct)
    {
        JsonObject? view = null;
        {
            var cmd = conn.Sql("""
                select c.id, c.trade_name, c.legal_name, c.status, c.email,
                       c.created_at, c.last_access_at, c.blocked_at, c.blocked_reason,
                       (select count(*) from user_company uc where uc.company_id = c.id and uc.status = 'active'),
                       (select string_agg(u.email, ', ' order by u.email)
                        from user_company uc join custom_user u on u.id = uc.user_id
                        where uc.company_id = c.id and uc.status = 'active' and 'owner' = any(uc.roles)),
                       p.name, s.status, s.trial_ends_at,
                       pp.id, pp.name, s.partner_since,
                       (select count(*) from active_store st
                        where st.tenant_id = c.tenant_id and st.company_uuid = c.company_uuid
                          and c.deleted_at is null and st.deleted_at is null)
                from company c
                left join subscription s on s.tenant_id = c.tenant_id
                left join plan p on p.id = s.plan_id
                left join platform_partner pp on pp.id = s.partner_id
                where c.id = $1
                """);
            await using var r = await cmd.ExecuteReaderAsync([id], cancellationToken: ct);
            if (await r.ReadAsync(ct))
            {
                var companyId = r.GetString(0);
                JsonObject? partnerObj = r.IsDBNull(14) ? null : new JsonObject
                {
                    ["id"] = r.GetGuid(14).ToString(),
                    ["name"] = r.GetString(15),
                    ["since"] = r.IsDBNull(16) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(16))
                };

                view = new JsonObject
                {
                    ["id"] = companyId,
                    ["cnpj"] = companyId,
                    ["tradeName"] = r.GetString(1),
                    ["legalName"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["email"] = r.IsDBNull(4) ? null : r.GetString(4),
                    ["createdAt"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["lastAccessAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6)),
                    ["blockedAt"] = r.IsDBNull(7) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
                    ["blockedReason"] = r.IsDBNull(8) ? null : r.GetString(8),
                    ["members"] = r.GetInt64(9),
                    ["owners"] = r.IsDBNull(10) ? null : r.GetString(10),
                    ["plan"] = r.IsDBNull(11) ? null : r.GetString(11),
                    ["subscriptionStatus"] = r.IsDBNull(12) ? null : r.GetString(12),
                    ["trialEndsAt"] = r.IsDBNull(13) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(13)),
                    ["partner"] = partnerObj,
                    ["stores"] = r.GetInt64(17)
                };
            }
        }

        if (view is null)
            throw ProblemException.NotFound("Empresa não encontrada.");

        var now = DateTimeOffset.UtcNow;
        var subscription = await PlatformBillingLogic.LoadSubscriptionViewAsync(conn, id, now, ct);
        var invoices = await PlatformBillingLogic.LoadCompanyInvoicesAsync(conn, id, 12, ct);

        var rawMembers = new List<(bool IsOwner, string Name, JsonObject Obj)>();
        {
            var mCmd = conn.Sql("""
                select u.id, u.name, u.email, uc.status, uc.roles, u.blocked_at, u.last_login_at
                from user_company uc
                join custom_user u on u.id = uc.user_id
                where uc.company_id = $1
                """);
            await using var r = await mCmd.ExecuteReaderAsync([id], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                var roles = r.IsDBNull(4) ? [] : r.GetFieldValue<string[]>(4);
                var rolesArr = new JsonArray();
                var isOwner = false;
                foreach (var role in roles)
                {
                    rolesArr.Add((JsonNode?)JsonValue.Create(role));
                    if (string.Equals(role, "owner", StringComparison.Ordinal))
                        isOwner = true;
                }
                var memberName = r.GetString(1);
                rawMembers.Add((isOwner, memberName, new JsonObject
                {
                    ["userId"] = r.GetGuid(0).ToString(),
                    ["name"] = memberName,
                    ["email"] = r.GetString(2),
                    ["status"] = r.GetString(3),
                    ["roles"] = rolesArr,
                    ["blockedAt"] = r.IsDBNull(5) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(5)),
                    ["lastLoginAt"] = r.IsDBNull(6) ? null : PlatformShared.FormatInstant(r.GetFieldValue<DateTimeOffset>(6))
                }));
            }
        }

        rawMembers.Sort((a, b) =>
        {
            var cmp = (a.IsOwner ? 0 : 1).CompareTo(b.IsOwner ? 0 : 1);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });

        var usersArr = new JsonArray();
        foreach (var m in rawMembers) usersArr.Add((JsonNode)m.Obj);

        view["subscription"] = subscription;
        view["invoices"] = invoices;
        view["users"] = usersArr;
        return view;
    }
}
