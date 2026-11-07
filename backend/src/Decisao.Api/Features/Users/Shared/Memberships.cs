using Decisao.Api.Common;
using Decisao.Api.Common.Json;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Users.Shared;

public sealed record RoleRef(Guid Id, string Code, string Name);

public sealed record StoreRef(Guid Id);

/// <summary>A membership as the history keeps it</summary>
public sealed record MembershipSnapshot(
    Guid Id,
    Guid UserId,
    string Status,
    bool IsOwner,
    string? JobTitle,
    [property: Scale(4)] decimal CommissionPercent,
    Guid? DefaultStoreId,
    DateTime JoinedAt,
    IReadOnlyList<RoleRef> Roles,
    IReadOnlyList<StoreRef> Stores);

/// <summary>The memberships of a company: the row, its links (roles, stores), the global index (user_company) and the history</summary>
public static class Memberships
{
    public const string Entity = "Membership";

    public static Membership Create(AppDbContext db, AuditTrail trail, Guid user, IEnumerable<RoleRef> roles,
        IEnumerable<Guid> stores, bool owner)
    {
        var sorted = roles.OrderBy(r => r.Code, StringComparer.Ordinal).ToList();
        var storeIds = stores.Distinct().ToList();
        var m = new Membership
        {
            Id = Ids.New(), UserId = user, Status = "active", IsOwner = owner, CommissionPercent = 0.0000m,
            JoinedAt = Clock.Now(),
        };
        m.Roles.AddRange(sorted.Select(r => new MembershipRole { MembershipId = m.Id, RoleId = r.Id }));
        m.Stores.AddRange(storeIds.Select(s => new MembershipStore { MembershipId = m.Id, StoreId = s }));
        db.Memberships.Add(m);
        Index(db, m, sorted.Select(r => r.Code).ToList());
        trail.Record(Entity, m.Id, RevType.Create, Snapshot(m, sorted, storeIds));
        return m;
    }

    /// <summary>The global index of the membership: its status and the codes of its roles</summary>
    public static void Index(AppDbContext db, Membership m, List<string> roleCodes)
    {
        var row = db.UserCompanies.Local.FirstOrDefault(u => u.MembershipId == m.Id) ?? db.UserCompanies.Find(m.Id);
        if (row is null)
        {
            db.UserCompanies.Add(new UserCompany
            {
                MembershipId = m.Id, UserId = m.UserId, CompanyId = db.Tenant.TenantId, Status = m.Status, Roles = roleCodes,
            });
            return;
        }
        row.Status = m.Status;
        row.Roles = roleCodes;
    }

    public static MembershipSnapshot Snapshot(Membership m, IReadOnlyList<RoleRef> roles, IReadOnlyList<Guid> stores) =>
        new(m.Id, m.UserId, m.Status, m.IsOwner, m.JobTitle, m.CommissionPercent, m.DefaultStoreId, m.JoinedAt, roles,
            stores.Select(s => new StoreRef(s)).ToList());
}
