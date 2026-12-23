using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Security;

public sealed record MembershipAccess(
    bool Active,
    bool Owner,
    bool ReadOnly,
    string[] Roles,
    HashSet<string> Permissions,
    Guid[] StoreIds,
    Guid TenantId = default,
    Guid UserId = default,
    Guid CompanyUuid = default)
{
    public bool HasStoreRestriction => !Owner && StoreIds.Length > 0;

    public async Task<Guid[]> SessionStoresAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            select id from active_store
            where tenant_id = $1 and company_uuid = $2 and deleted_at is null
              and ($3 or id = any($4))
            order by id
            """, conn, tx);
        cmd.Parameters.AddWithValue(TenantId);
        cmd.Parameters.AddWithValue(CompanyUuid);
        cmd.Parameters.AddWithValue(!HasStoreRestriction);
        cmd.Parameters.AddWithValue(StoreIds);
        var stores = new List<Guid>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) stores.Add(reader.GetGuid(0));
        return [.. stores];
    }

    public string[] VisiblePermissions()
    {
        if (Owner) return ["*"];
        var arr = Permissions.ToArray();
        Array.Sort(arr, StringComparer.Ordinal);
        return arr;
    }
}

public interface ITenantContext
{
    string CompanyId { get; }
    Guid TenantId { get; }
    Guid CompanyUuid { get; }
    Guid UserId { get; }
}

public sealed record CallerContext(
    Guid UserId,
    string Email,
    string CompanyId,
    Guid MembershipId,
    Guid? SessionId,
    MembershipAccess Access) : ITenantContext
{
    public Guid TenantId => Access.TenantId;
    public Guid CompanyUuid => Access.CompanyUuid;
    public const string HttpItemKey = "Decisao.Caller";

    public bool Can(string permission) => Access.Owner || Access.Permissions.Contains(permission);

    public void Require(string permission)
    {
        if (!Access.Active)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        if (!Can(permission))
            throw ProblemException.Forbidden("forbidden", "Sem permissão para esta operação.");

        var isWrite = !permission.EndsWith(".read", StringComparison.Ordinal) &&
                      !permission.EndsWith(".audit", StringComparison.Ordinal) &&
                      !permission.StartsWith("reports.", StringComparison.Ordinal) &&
                      permission != "billing.manage";

        if (Access.ReadOnly && isWrite)
            throw new ProblemException(402, "subscription_read_only", "Pagamento necessário", "A assinatura da empresa está em modo somente leitura.");
    }

    public bool HasStoreRestriction => Access.HasStoreRestriction;

    public void RequireStoreAccess(Guid? storeId)
    {
        if (storeId is null || !HasStoreRestriction) return;
        if (!Access.StoreIds.Contains(storeId.Value))
            throw ProblemException.Forbidden("store_forbidden", "Sem acesso a esta loja.");
    }
}

public static class MembershipReader
{
    public static async Task<MembershipAccess> ReadAccessAsync(
        NpgsqlConnection conn,
        string companyId,
        Guid membershipId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null, Guid? sessionId = null, int graceDays = 7)
    {
        var active = false;
        var readOnly = false;
        var found = false;
        Guid tenantId = default, userId = default, companyUuid = default;
        var roles = new List<string>();
        var perms = new HashSet<string>(StringComparer.Ordinal);
        var stores = new List<Guid>();

        await using var batch = new NpgsqlBatch(conn, tx);

        var cmdStatus = new NpgsqlBatchCommand("""
            select m.status = 'active' and c.status = 'active' and u.blocked_at is null,
                   coalesce((select s.status = 'read_only' or exists (
                       select 1 from invoice i where i.tenant_id=m.tenant_id and i.company_uuid=s.company_uuid
                       and not i.annual_seat and i.status='open' and i.due_at + $4 * interval '24 hours' <= now()
                   ) from public.subscription s where s.tenant_id = m.tenant_id), false),
                   m.tenant_id, m.user_id,
                   $3::uuid is null or exists (
                       select 1 from public.refresh_token t
                       where t.company_uuid = m.company_uuid and t.family_id = $3 and t.user_id = m.user_id and t.company_id = c.id
                         and t.revoked_at is null and t.expires_at > now()
                   ), m.company_uuid
            from membership m, public.company c, public.custom_user u
            where m.tenant_id = public.core_tenant($2) and m.company_uuid = public.core_company($2) and m.id = $1 and m.deleted_at is null and c.company_uuid = m.company_uuid and u.id = m.user_id
            """);
        cmdStatus.Parameters.AddWithValue(membershipId);
        cmdStatus.Parameters.AddWithValue(companyId);
        cmdStatus.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Uuid, (object?)sessionId ?? DBNull.Value);
        cmdStatus.Parameters.AddWithValue(graceDays);
        batch.BatchCommands.Add(cmdStatus);

        var cmdRoles = new NpgsqlBatchCommand("""
            select r.code
            from membership_role mr
            join active_role r on r.company_uuid = mr.company_uuid and r.id = mr.role_id
            where mr.tenant_id = public.core_tenant($2) and mr.company_uuid = public.core_company($2) and mr.membership_id = $1 and mr.deleted_at is null and r.deleted_at is null
            order by r.code
            """);
        cmdRoles.Parameters.AddWithValue(membershipId);
        cmdRoles.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdRoles);

        var cmdPerms = new NpgsqlBatchCommand("""
            select distinct unnest(r.permission_codes)
            from membership_role mr
            join active_role r on r.company_uuid = mr.company_uuid and r.id = mr.role_id
            where mr.tenant_id = public.core_tenant($2) and mr.company_uuid = public.core_company($2) and mr.membership_id = $1 and mr.deleted_at is null and r.deleted_at is null
            """);
        cmdPerms.Parameters.AddWithValue(membershipId);
        cmdPerms.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdPerms);

        var cmdStores = new NpgsqlBatchCommand("""
            select store_id
            from membership_store
            where tenant_id = public.core_tenant($2) and company_uuid = public.core_company($2) and membership_id = $1 and deleted_at is null
            order by store_id
            """);
        cmdStores.Parameters.AddWithValue(membershipId);
        cmdStores.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdStores);

        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                if (reader.GetBoolean(0) && !reader.GetBoolean(4))
                    throw ProblemException.Unauthorized("token_invalid", "Sessão encerrada.");
                found = true;
                active = reader.GetBoolean(0);
                readOnly = reader.GetBoolean(1);
                tenantId = reader.GetGuid(2);
                userId = reader.GetGuid(3);
                companyUuid = reader.GetGuid(5);
            }

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
                roles.Add(reader.GetString(0));

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
                perms.Add(reader.GetString(0));

            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
                stores.Add(reader.GetGuid(0));
        }

        if (!found)
            return new MembershipAccess(false, false, false, [], [], []);

        var isOwner = roles.Contains("owner", StringComparer.Ordinal);
        return new MembershipAccess(active, isOwner, readOnly, [.. roles], perms, [.. stores], tenantId, userId, companyUuid);
    }
}

public static class AuthHelpers
{
    public static async Task<CallerContext> AuthenticateAsync(HttpContext context, CancellationToken ct = default)
    {
        if (context.Items.TryGetValue(CallerContext.HttpItemKey, out var cached) && cached is CallerContext existing)
            return existing;

        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw ProblemException.Unauthorized("unauthorized", "Autenticação necessária.");

        var token = authHeader["Bearer ".Length..].Trim();
        var jwt = context.RequestServices.GetRequiredService<JwtService>();
        var (claims, errorCode) = jwt.Validate(token);
        if (claims is null)
        {
            throw errorCode == "token_expired"
                ? ProblemException.Unauthorized("token_expired", "Token expirado.")
                : ProblemException.Unauthorized("token_invalid", "Token inválido.");
        }

        if (!DocumentValidator.IsValidCnpj(claims.CompanyId) || claims.MembershipId is null)
            throw ProblemException.Unauthorized("token_invalid", "Token inválido.");

        if (claims.SessionId is null)
            throw ProblemException.Unauthorized("token_invalid", "Sessão inválida.");
        var db = context.RequestServices.GetRequiredService<DbSession>();
        // Membership, permissions and revocation can change on another replica.
        var access = await db.ReadAsync(claims.CompanyId, (conn, token) =>
            MembershipReader.ReadAccessAsync(conn, claims.CompanyId, claims.MembershipId.Value, token, sessionId: claims.SessionId,
                graceDays: context.RequestServices.GetRequiredService<Configuration.AppSettings>().BillingGraceDays), ct);
        if (!access.Active || access.UserId != claims.UserId || access.TenantId == Guid.Empty)
            throw ProblemException.Forbidden("membership_inactive", "O acesso a esta empresa está suspenso.");

        var caller = new CallerContext(claims.UserId, claims.Email, claims.CompanyId, claims.MembershipId.Value, claims.SessionId, access);
        context.Items[CallerContext.HttpItemKey] = caller;
        return caller;
    }

    public static async Task<CallerContext> AuthenticateAndRequireAsync(HttpContext context, string permission, CancellationToken ct = default)
    {
        var caller = await AuthenticateAsync(context, ct);
        caller.Require(permission);
        return caller;
    }
}
