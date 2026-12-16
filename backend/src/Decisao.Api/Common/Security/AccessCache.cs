using System.Collections.Concurrent;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Security;

/// <summary>
/// The access of each membership, read from the database at most once a minute (60 s, as the
/// Go API): a role or a membership changed by an admin is invalidated at once; one changed by
/// another instance of the API takes up to a minute. Concurrent misses of a key share one read.
/// </summary>
public sealed class AccessCache(IServiceScopeFactory scopes)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private readonly ConcurrentDictionary<string, (Task<Access> Access, DateTime Expires)> entries = new(StringComparer.Ordinal);

    public Task<Access> Load(string company, Guid membership)
    {
        var key = company + "/" + membership;
        var now = DateTime.UtcNow;
        if (entries.TryGetValue(key, out var entry) && now < entry.Expires && !entry.Access.IsFaulted)
        {
            return entry.Access;
        }
        if (entries.Count > 100_000)
        {
            entries.Clear();
        }
        var read = Read(company, membership);
        entries[key] = (read, now + Ttl);
        return read;
    }

    public void Invalidate() => entries.Clear();

    private async Task<Access> Read(string company, Guid membership)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().Set(company, null);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await ReadAccess(db, company, membership);
    }

    public static async Task<Access> ReadAccess(AppDbContext db, string company, Guid membership)
    {
        var sql = db.Sql;
        // The membership, its company (not blocked by the platform) and its user (not blocked)
        var states = await sql.Rows($"""
            select m.status = 'active' and exists (select 1 from company c where c.id = {company} and c.status = 'active')
                   and exists (select 1 from custom_user u where u.id = m.user_id and u.blocked_at is null),
                   exists (select 1 from subscription s where s.company_id = {company} and s.status = 'read_only'),
                   array(select s.store_id from membership_store s where s.tenant_id = m.tenant_id and s.membership_id = m.id order by s.store_id)
            from membership m where m.tenant_id = {company} and m.id = {membership}
            """, r => (Active: r.GetBoolean(0), ReadOnly: r.GetBoolean(1), Stores: r.GetFieldValue<Guid[]>(2)));
        if (states is not [var state])
        {
            return Access.None;
        }
        var granted = await sql.Rows($"""
            select r.code, r.permission_codes from membership_role mr
            join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
            where mr.tenant_id = {company} and mr.membership_id = {membership}
            """, r => (Code: r.GetString(0), Permissions: r.GetFieldValue<string[]>(1)));
        var roles = granted.Select(r => r.Code).Order(StringComparer.Ordinal).ToList();
        var owner = roles.Contains(Access.OwnerRole);
        var permissions = owner
            ? (await sql.Rows($"select code from permission", r => r.GetString(0))).ToHashSet(StringComparer.Ordinal)
            : granted.SelectMany(r => r.Permissions).ToHashSet(StringComparer.Ordinal);
        return new Access(state.Active, owner, roles, permissions, state.Stores.ToList(), state.ReadOnly);
    }
}
