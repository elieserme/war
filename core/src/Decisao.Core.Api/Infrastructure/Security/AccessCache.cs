using System.Collections.Concurrent;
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
    Guid UserId = default)
{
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
    Guid TenantId { get; }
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

    public bool HasStoreRestriction => !Access.Owner && Access.StoreIds.Length > 0;

    public void RequireStoreAccess(Guid? storeId)
    {
        if (storeId is null || !HasStoreRestriction) return;
        if (!Access.StoreIds.Contains(storeId.Value))
            throw ProblemException.Forbidden("store_forbidden", "Sem acesso a esta loja.");
    }
}

/// <summary>
/// Per-tenant 60-second cache of membership roles, permissions, and stores loaded via NpgsqlBatch in 1 round-trip.
/// </summary>
public sealed class AccessCache
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, (MembershipAccess Access, DateTimeOffset Expires)>> _byTenant = new(StringComparer.Ordinal);

    public async Task<MembershipAccess> LoadAsync(DbSession db, string companyId, Guid membershipId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        if (_byTenant.TryGetValue(companyId, out var map) &&
            map.TryGetValue(membershipId, out var entry) &&
            now < entry.Expires)
        {
            return entry.Access;
        }

        var access = await db.ReadAsync(companyId, async (conn, token) =>
            await ReadAccessAsync(conn, companyId, membershipId, token), ct);

        var tenantMap = _byTenant.GetOrAdd(companyId, _ => new ConcurrentDictionary<Guid, (MembershipAccess, DateTimeOffset)>());
        tenantMap[membershipId] = (access, now + Ttl);
        return access;
    }

    public void InvalidateTenant(string? tenantId = null)
    {
        if (string.IsNullOrEmpty(tenantId))
            _byTenant.Clear();
        else
            _byTenant.TryRemove(tenantId, out _);
    }

    public static async Task<MembershipAccess> ReadAccessAsync(
        NpgsqlConnection conn,
        string companyId,
        Guid membershipId,
        CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var active = false;
        var readOnly = false;
        var found = false;
        Guid tenantId = default, userId = default;
        var roles = new List<string>();
        var perms = new HashSet<string>(StringComparer.Ordinal);
        var stores = new List<Guid>();

        await using var batch = new NpgsqlBatch(conn, tx);

        var cmdStatus = new NpgsqlBatchCommand("""
            select m.status = 'active' and c.status = 'active' and u.blocked_at is null,
                   coalesce((select s.status = 'read_only' from public.subscription s where s.company_id = c.id), false),
                   m.tenant_id, m.user_id
            from membership m, public.company c, public.custom_user u
            where m.tenant_id = public.core_tenant($2) and m.id = $1 and m.deleted_at is null and c.tenant_id = m.tenant_id and u.id = m.user_id
            """);
        cmdStatus.Parameters.AddWithValue(membershipId);
        cmdStatus.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdStatus);

        var cmdRoles = new NpgsqlBatchCommand("""
            select r.code
            from membership_role mr
            join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
            where mr.tenant_id = public.core_tenant($2) and mr.membership_id = $1
            order by r.code
            """);
        cmdRoles.Parameters.AddWithValue(membershipId);
        cmdRoles.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdRoles);

        var cmdPerms = new NpgsqlBatchCommand("""
            select distinct unnest(r.permission_codes)
            from membership_role mr
            join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
            where mr.tenant_id = public.core_tenant($2) and mr.membership_id = $1
            """);
        cmdPerms.Parameters.AddWithValue(membershipId);
        cmdPerms.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdPerms);

        var cmdStores = new NpgsqlBatchCommand("""
            select store_id
            from membership_store
            where tenant_id = public.core_tenant($2) and membership_id = $1
            order by store_id
            """);
        cmdStores.Parameters.AddWithValue(membershipId);
        cmdStores.Parameters.AddWithValue(companyId);
        batch.BatchCommands.Add(cmdStores);

        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                found = true;
                active = reader.GetBoolean(0);
                readOnly = reader.GetBoolean(1);
                tenantId = reader.GetGuid(2);
                userId = reader.GetGuid(3);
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
        return new MembershipAccess(active, isOwner, readOnly, [.. roles], perms, [.. stores], tenantId, userId);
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

        var cache = context.RequestServices.GetRequiredService<AccessCache>();
        var db = context.RequestServices.GetRequiredService<DbSession>();
        var access = await cache.LoadAsync(db, claims.CompanyId, claims.MembershipId.Value, ct);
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
