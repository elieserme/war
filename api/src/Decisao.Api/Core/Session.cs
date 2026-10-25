using Microsoft.Extensions.Caching.Memory;
using Npgsql;

namespace Decisao.Api.Core;

/// <summary>
/// The company whose rows the request sees: the query filters of AppDb and the tenant_id
/// conditions of the raw SQL use it. Starts as the company of the token.
/// </summary>
public sealed class Tenant
{
    public string? CompanyId { get; set; }

    // Every company row is written with it; "" sees nothing
    public string Id => CompanyId ?? "";

    // Who writes: the user of the token, the system user (zeros) without one
    public Guid Actor { get; set; }
}

/// <summary>
/// What a membership may do in its company: its roles, their permissions and its stores
/// (CustomAccess). owner passes every check (04 §2.2).
/// </summary>
public sealed record Access(bool Active, bool Owner, List<string> Roles, SortedSet<string> Permissions, List<Guid> StoreIds)
{
    public const string OwnerRole = "owner";

    public static readonly Access None = new(false, false, [], [], []);

    // What clients see: owner is "*" rather than the whole catalog (04 §3)
    public List<string> VisiblePermissions => Owner ? ["*"] : [.. Permissions];
}

/// <summary>
/// Loads the access of a membership of the company with its own connection, cached for 60 s and invalidated on this instance when roles or memberships
/// change; other replicas catch up within the TTL.
/// </summary>
public sealed class Accesses(NpgsqlDataSource data, IMemoryCache cache)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private CancellationTokenSource generation = new();

    public async Task<Access> Load(string companyId, Guid membershipId)
    {
        var key = ("access", companyId, membershipId);
        if (cache.TryGetValue(key, out Access? cached) && cached is not null)
        {
            return cached;
        }
        var access = await Read(companyId, membershipId);
        var options = new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl };
        options.AddExpirationToken(new Microsoft.Extensions.Primitives.CancellationChangeToken(generation.Token));
        cache.Set(key, access, options);
        return access;
    }

    public void Invalidate()
    {
        var previous = Interlocked.Exchange(ref generation, new CancellationTokenSource());
        previous.Cancel();
    }

    private async Task<Access> Read(string companyId, Guid membershipId)
    {
        await using var connection = await data.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        bool? active = null;
        await using (var command = new NpgsqlCommand("select m.status = 'active' and c.status = 'active' from membership m"
            + " join company c on c.id = m.tenant_id where m.id = $1 and m.tenant_id = $2", connection, transaction))
        {
            command.Parameters.AddWithValue(membershipId);
            command.Parameters.AddWithValue(companyId);
            if (await command.ExecuteScalarAsync() is bool value)
            {
                active = value;
            }
        }
        if (active is null)
        {
            return Access.None;
        }
        var roles = await Strings(connection, transaction, "select r.code from membership_role mr join role r on r.id = mr.role_id"
            + " where mr.membership_id = $1 order by r.code", membershipId);
        var owner = roles.Contains(Access.OwnerRole);
        var permissions = new SortedSet<string>(owner
            ? await Strings(connection, transaction, "select code from permission", null)
            : await Strings(connection, transaction, "select distinct unnest(r.permission_codes) from membership_role mr"
                + " join role r on r.id = mr.role_id where mr.membership_id = $1", membershipId),
            StringComparer.Ordinal);
        var stores = (await Strings(connection, transaction, "select store_id::text from membership_store"
            + " where membership_id = $1 order by store_id", membershipId)).Select(Guid.Parse).ToList();
        return new Access(active.Value, owner, roles, permissions, stores);
    }

    private static async Task<List<string>> Strings(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql,
        Guid? parameter)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        if (parameter is { } value)
        {
            command.Parameters.AddWithValue(value);
        }
        var list = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(reader.GetString(0));
        }
        return list;
    }
}

/// <summary>
/// The caller of the request: the claims of its access token (sub, tid, mid, sid) and the
/// permissions of its membership, loaded on the first check (CustomPermissionAugmentor).
/// </summary>
public sealed class Current(Accesses accesses, Tenant tenant)
{
    public const string Inactive = "membership_inactive";

    public bool Authenticated { get; private set; }
    public Guid UserId { get; private set; }
    public string? Email { get; private set; }
    public string? CompanyId { get; private set; }
    public Guid? MembershipId { get; private set; }
    public Guid? SessionId { get; private set; }

    // Why a token was refused: token_expired or token_invalid
    public string? TokenError { get; set; }

    private Access? access;

    public void SignIn(Guid userId, string? email, string? companyId, Guid? membershipId, Guid? sessionId)
    {
        Authenticated = true;
        UserId = userId;
        Email = email;
        CompanyId = companyId;
        MembershipId = membershipId;
        SessionId = sessionId;
        tenant.CompanyId = companyId;
        tenant.Actor = userId;
    }

    // The user of the token; the system user (zeros) without one
    public Guid Actor => Authenticated ? UserId : Guid.Empty;

    /// <summary>401 without a token</summary>
    public void RequireAuthenticated()
    {
        if (Authenticated)
        {
            return;
        }
        throw TokenError is { } code
            ? Problem.Unauthorized(code, "Token de acesso inválido ou expirado.")
            : Problem.Unauthorized("unauthorized", "Autenticação necessária.");
    }

    public async Task<Access> Access()
    {
        RequireAuthenticated();
        if (access is null)
        {
            access = CompanyId is null || MembershipId is null ? Core.Access.None : await accesses.Load(CompanyId, MembershipId.Value);
        }
        return access;
    }

    /// <summary>401 without a token, 403 membership_inactive or forbidden without the permission</summary>
    public async Task Require(string permission)
    {
        var granted = await Access();
        if (!granted.Active)
        {
            throw Problem.Forbidden(Inactive, "O acesso a esta empresa está suspenso.");
        }
        if (!granted.Permissions.Contains(permission))
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: " + permission);
        }
    }

    public async Task<bool> Can(string permission)
    {
        if (!Authenticated)
        {
            return false;
        }
        var granted = await Access();
        return granted.Active && granted.Permissions.Contains(permission);
    }

    // Forget the loaded permissions, after a change of the roles in this request
    public void Reload() => access = null;
}
