using System.Collections.Concurrent;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
        var state = await db.Memberships.AsNoTracking()
            .Where(m => m.Id == membership)
            .Select(m => new
            {
                // The membership, its company (not blocked by the platform) and its user (not blocked)
                Active = m.Status == "active" && db.Companies.Any(c => c.Id == company && c.Status == "active")
                    && db.CustomUsers.Any(u => u.Id == m.UserId && u.BlockedAt == null),
                ReadOnly = db.Subscriptions.Any(s => s.CompanyId == company && s.Status == "read_only"),
                Roles = db.MembershipRoles.Where(r => r.MembershipId == m.Id)
                    .Join(db.Roles, r => r.RoleId, r => r.Id, (_, r) => new { r.Code, r.PermissionCodes }).ToList(),
                Stores = m.Stores.OrderBy(s => s.StoreId).Select(s => s.StoreId).ToList(),
            })
            .FirstOrDefaultAsync();
        if (state is null)
        {
            return Access.None;
        }
        var roles = state.Roles.Select(r => r.Code).Order(StringComparer.Ordinal).ToList();
        var owner = roles.Contains(Access.OwnerRole);
        var permissions = owner
            ? (await db.Set<Permission>().AsNoTracking().Select(p => p.Code).ToListAsync()).ToHashSet(StringComparer.Ordinal)
            : state.Roles.SelectMany(r => r.PermissionCodes).ToHashSet(StringComparer.Ordinal);
        return new Access(state.Active, owner, roles, permissions, state.Stores, state.ReadOnly);
    }
}
