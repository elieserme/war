using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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

/// <summary>A membership with its roles (by code) and stores (sorted)</summary>
public sealed record Member(Membership Row, List<RoleRef> Roles, List<Guid> Stores)
{
    public bool HasRole(string code) => Roles.Any(r => r.Code == code);

    public bool ActiveOwner => HasRole(Common.Security.Access.OwnerRole) && Row.Status == "active";

    public MembershipSnapshot Snapshot() => Memberships.Snapshot(Row, Roles, Stores);
}

/// <summary>
/// The memberships of a company (04 §2.2): a user in the company, its roles, the stores it may
/// operate (none means all) and whether it is active. Writes keep the global user_company
/// index in step; the last active owner can never be removed, suspended or lose the owner role.
/// </summary>
public static class Memberships
{
    public const string Entity = "Membership";

    public static Membership Create(AppDbContext db, AuditTrail trail, Guid user, IEnumerable<RoleRef> roles,
        IEnumerable<Guid> stores, bool owner)
    {
        var m = new Membership
        {
            Id = Ids.New(), UserId = user, Status = "active", IsOwner = owner, CommissionPercent = 0.0000m,
            JoinedAt = Clock.Now(),
        };
        Insert(db, trail, new Member(m, roles.ToList(), stores.ToList()));
        return m;
    }

    /// <summary>Adds the membership with its links, index and history</summary>
    public static void Insert(AppDbContext db, AuditTrail trail, Member member)
    {
        var m = member.Row;
        member.Roles.Sort((a, b) => string.CompareOrdinal(a.Code, b.Code));
        var stores = member.Stores.Distinct().Order().ToList();
        member.Stores.Clear();
        member.Stores.AddRange(stores);
        m.Roles.AddRange(member.Roles.Select(r => new MembershipRole { MembershipId = m.Id, RoleId = r.Id }));
        m.Stores.AddRange(stores.Select(s => new MembershipStore { MembershipId = m.Id, StoreId = s }));
        db.Memberships.Add(m);
        Index(db, m, member.Roles.Select(r => r.Code).ToList());
        trail.Record(Entity, m.Id, RevType.Create, member.Snapshot());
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

    /// <summary>The membership of the company, or null; tracked (and locked) when <paramref name="lockRow"/></summary>
    public static async Task<Member?> Find(AppDbContext db, Guid id, bool lockRow, CancellationToken ct)
    {
        var row = lockRow
            ? await db.Memberships.FromSql($"select * from membership where id = {id} for update")
                .Where(m => m.TenantId == db.CurrentTenantId)
                .Include(m => m.Roles).Include(m => m.Stores).FirstOrDefaultAsync(ct)
            : await db.Memberships.AsNoTracking().Include(m => m.Roles).Include(m => m.Stores).FirstOrDefaultAsync(m => m.Id == id, ct);
        return row is null ? null : (await Fill(db, [row], ct))[0];
    }

    /// <summary>A page of the memberships, by the date they joined</summary>
    public static async Task<(List<Member> Page, long Total)> Page(AppDbContext db, int page, int size, CancellationToken ct)
    {
        var rows = await db.Memberships.AsNoTracking().Include(m => m.Roles).Include(m => m.Stores)
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.Id).Skip(page * size).Take(size).ToListAsync(ct);
        return (await Fill(db, rows, ct), await db.Memberships.LongCountAsync(ct));
    }

    private static async Task<List<Member>> Fill(AppDbContext db, List<Membership> rows, CancellationToken ct)
    {
        var roleIds = rows.SelectMany(m => m.Roles.Select(r => r.RoleId)).Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id))
            .Select(r => new RoleRef(r.Id, r.Code, r.Name)).ToDictionaryAsync(r => r.Id, ct);
        return rows.Select(m => new Member(m,
            m.Roles.Where(r => roles.ContainsKey(r.RoleId)).Select(r => roles[r.RoleId])
                .OrderBy(r => r.Code, StringComparer.Ordinal).ToList(),
            m.Stores.Select(s => s.StoreId).Order().ToList())).ToList();
    }

    /// <summary>The roles of the ids that still exist, by code</summary>
    public static Task<List<RoleRef>> ExistingRoles(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Roles.AsNoTracking().Where(r => list.Contains(r.Id)).OrderBy(r => r.Code)
            .Select(r => new RoleRef(r.Id, r.Code, r.Name)).ToListAsync(ct);
    }

    public static Task<List<Guid>> ExistingStores(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return db.Stores.AsNoTracking().Where(s => list.Contains(s.Id)).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);
    }

    /// <summary>The roles of the ids, each of the company, or 422 invalid_reference</summary>
    /// <summary>Who is not an owner gives only roles whose permissions they hold</summary>
    public static async Task RequireRoleSubset(AppDbContext db, Decisao.Api.Common.Security.Caller caller, IReadOnlyCollection<RoleRef> roles, CancellationToken ct)
    {
        if (caller.Access.Owner || roles.Count == 0)
        {
            return;
        }
        var ids = roles.Select(r => r.Id).ToList();
        var codes = await db.Roles.Where(r => ids.Contains(r.Id)).Select(r => r.PermissionCodes).ToListAsync(ct);
        if (codes.SelectMany(c => c).Any(c => !caller.Can(c)))
        {
            throw Problem.Forbidden("forbidden", "Você não pode atribuir perfis com permissões que não possui.").ToException();
        }
    }

    public static async Task<List<RoleRef>> Roles(AppDbContext db, IReadOnlyCollection<Guid> ids, string field, CancellationToken ct)
    {
        var found = await ExistingRoles(db, ids, ct);
        return found.Count == ids.Distinct().Count() ? found : throw Problem.InvalidReference(field).ToException();
    }

    public static async Task<List<Guid>> Stores(AppDbContext db, IReadOnlyCollection<Guid> ids, string field, CancellationToken ct)
    {
        var found = await ExistingStores(db, ids, ct);
        return found.Count == ids.Distinct().Count() ? found : throw Problem.InvalidReference(field).ToException();
    }

    /// <summary>Stores the changed membership (its links replaced), its index, and its history when it changed</summary>
    public static void Update(AppDbContext db, AuditTrail trail, MembershipSnapshot before, Member after)
    {
        var m = after.Row;
        var roleIds = after.Roles.Select(r => r.Id).ToHashSet();
        m.Roles.RemoveAll(r => !roleIds.Contains(r.RoleId));
        m.Roles.AddRange(roleIds.Where(id => m.Roles.All(r => r.RoleId != id))
            .Select(id => new MembershipRole { MembershipId = m.Id, RoleId = id }));
        var storeIds = after.Stores.ToHashSet();
        m.Stores.RemoveAll(s => !storeIds.Contains(s.StoreId));
        m.Stores.AddRange(storeIds.Where(id => m.Stores.All(s => s.StoreId != id))
            .Select(id => new MembershipStore { MembershipId = m.Id, StoreId = id }));
        Index(db, m, after.Roles.Select(r => r.Code).ToList());
        var snapshot = after.Snapshot();
        if (Crud.Json(snapshot) != Crud.Json(before))
        {
            trail.Record(Entity, m.Id, RevType.Update, snapshot);
        }
    }

    /// <summary>409 last_owner unless another active owner remains</summary>
    public static async Task RequireOtherOwner(AppDbContext db, CancellationToken ct)
    {
        var owner = await db.Roles.Where(r => r.Code == Common.Security.Access.OwnerRole).Select(r => r.Id).ToListAsync(ct);
        var owners = await db.Memberships.CountAsync(m => m.Status == "active" && m.Roles.Any(r => owner.Contains(r.RoleId)), ct);
        if (owners <= 1)
        {
            throw Problem.Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.").ToException();
        }
    }

    /// <summary>Ends the sessions of the user in the company of the write</summary>
    public static Task RevokeUserInCompany(AppDbContext db, Guid user, CancellationToken ct)
    {
        var now = Clock.Now();
        var company = db.Tenant.TenantId;
        return db.RefreshTokens.Where(t => t.UserId == user && t.CompanyId == company && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>Deletes the membership (to the trash), its index and its sessions in the company; the global user stays</summary>
    public static async Task Remove(AppDbContext db, AuditTrail trail, Member member, CancellationToken ct)
    {
        db.Memberships.Remove(member.Row);
        if (await db.UserCompanies.FindAsync([member.Row.Id], ct) is { } index)
        {
            db.UserCompanies.Remove(index);
        }
        await RevokeUserInCompany(db, member.Row.UserId, ct);
        trail.Record(Entity, member.Row.Id, RevType.Delete, member.Snapshot());
    }

    /// <summary>The membership of a snapshot of the history</summary>
    public static Member? FromSnapshot(JsonNode data)
    {
        static Guid? Id(JsonNode? node) => node?.GetValueKind() == System.Text.Json.JsonValueKind.String
            && Ids.TryParse((string)node!, out var id) ? id : null;
        List<Guid> Refs(string key) => data[key] is JsonArray list
            ? list.Select(item => Id(item?["id"])).OfType<Guid>().ToList()
            : [];
        if (Id(data["id"]) is not { } id || Id(data["userId"]) is not { } user)
        {
            return null;
        }
        var m = new Membership
        {
            Id = id, UserId = user, Status = data["status"]?.GetValue<string>() ?? "active",
            IsOwner = data["isOwner"]?.GetValueKind() == System.Text.Json.JsonValueKind.True,
            JobTitle = data["jobTitle"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? (string)data["jobTitle"]! : null,
            CommissionPercent = data["commissionPercent"] is { } c && JsonConventions.ParseDecimal(c.ToString()) is { } d ? d : 0.0000m,
            DefaultStoreId = Id(data["defaultStoreId"]),
            JoinedAt = data["joinedAt"] is { } j && JsonConventions.ParseInstant(j.ToString()) is { } t ? t : Clock.Now(),
        };
        return new Member(m, Refs("roles").Select(r => new RoleRef(r, "", "")).ToList(), Refs("stores"));
    }
}
