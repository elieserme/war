using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    private sealed record RoleWithPermissions(Guid Id, string Code, string Name, string[] PermissionCodes);

    private static async Task<List<RoleWithPermissions>> ValidateRolesAsync(
        DbWriteTx tx,
        string companyId,
        IReadOnlyCollection<Guid> ids,
        string field,
        CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            return [];

        var found = new List<RoleWithPermissions>(distinct.Length);
        var cmd = tx.Sql("""
            select id, code, name, permission_codes
            from active_role
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and id = any($2)
            order by code
            """);
        await using var r = await cmd.ExecuteReaderAsync([companyId, distinct], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            found.Add(new RoleWithPermissions(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.IsDBNull(3) ? [] : r.GetFieldValue<string[]>(3)));
        }

        if (found.Count != distinct.Length)
            throw ProblemException.InvalidReference(field);

        return found;
    }

    private static void RequireRoleSubset(CallerContext caller, IReadOnlyCollection<RoleWithPermissions> roles)
    {
        if (caller.Access.Owner || roles.Count == 0)
            return;

        foreach (var role in roles)
        {
            foreach (var code in role.PermissionCodes)
            {
                if (!caller.Can(code))
                    throw ProblemException.Forbidden("forbidden", "Você não pode atribuir perfis com permissões que não possui.");
            }
        }
    }

    private static async Task<List<Guid>> ValidateStoresAsync(
        DbWriteTx tx,
        string companyId,
        IReadOnlyCollection<Guid> ids,
        string field,
        CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            return [];

        var found = await ExistingStoreIdsAsync(tx, companyId, distinct, ct);
        if (found.Count != distinct.Length)
            throw ProblemException.InvalidReference(field);

        return found;
    }

    private static async Task<List<Guid>> ExistingStoreIdsAsync(
        DbWriteTx tx,
        string companyId,
        Guid[] distinctIds,
        CancellationToken ct)
    {
        var found = new List<Guid>(distinctIds.Length);
        var cmd = tx.Sql("""
            select id
            from active_store
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and id = any($2)
            order by id
            """);
        await using var r = await cmd.ExecuteReaderAsync([companyId, distinctIds], cancellationToken: ct);
        while (await r.ReadAsync(ct))
            found.Add(r.GetGuid(0));
        return found;
    }

    private static async Task RequireOtherActiveOwnerAsync(
        DbWriteTx tx,
        string companyId,
        CancellationToken ct)
    {
        var cmd = tx.Sql("""
            select count(*)
            from membership m
            where (m.tenant_id, m.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and m.status = 'active' and m.deleted_at is null
              and exists (
                  select 1 from membership_role mr
                  join active_role r on r.tenant_id = mr.tenant_id and r.company_uuid = mr.company_uuid and r.id = mr.role_id
                  where mr.tenant_id = m.tenant_id and mr.company_uuid = m.company_uuid
                    and mr.membership_id = m.id and mr.deleted_at is null and r.code = $2
              )
            """);
        var owners = (long)(await cmd.ExecuteScalarAsync([companyId, PermissionCatalog.OwnerRole], ct))!;
        if (owners <= 1)
            throw ProblemException.Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.");
    }
}
