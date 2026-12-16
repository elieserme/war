using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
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

    public static async Task<Membership> Create(AppDbContext db, AuditTrail trail, Guid user, IEnumerable<RoleRef> roles,
        IEnumerable<Guid> stores, bool owner)
    {
        var m = new Membership
        {
            Id = Ids.New(), UserId = user, Status = "active", IsOwner = owner, CommissionPercent = 0.0000m,
            JoinedAt = Clock.Now(),
        };
        await Insert(db, trail, new Member(m, roles.ToList(), stores.ToList()));
        return m;
    }

    /// <summary>The membership, its roles and stores, and its row of user_company</summary>
    public static async Task Insert(AppDbContext db, AuditTrail trail, Member member)
    {
        var m = member.Row;
        member.Roles.Sort((a, b) => string.CompareOrdinal(a.Code, b.Code));
        var stores = member.Stores.Distinct().Order().ToList();
        member.Stores.Clear();
        member.Stores.AddRange(stores);
        m.Roles.AddRange(member.Roles.Select(r => new MembershipRole { MembershipId = m.Id, RoleId = r.Id }));
        m.Stores.AddRange(stores.Select(s => new MembershipStore { MembershipId = m.Id, StoreId = s }));
        var sql = db.Sql;
        await sql.Insert(m);
        await sql.InsertMany(m.Roles);
        await sql.InsertMany(m.Stores);
        await Index(db, m, member.Roles.Select(r => r.Code).ToList());
        trail.Record(Entity, m.Id, RevType.Create, member.Snapshot());
    }

    /// <summary>The row of user_company of the membership (the companies of a user, read without a company)</summary>
    public static Task Index(AppDbContext db, Membership m, List<string> roleCodes) => db.Sql.Execute($"""
        insert into user_company (membership_id, user_id, company_id, status, roles)
        values ({m.Id}, {m.UserId}, {db.Tenant.TenantId}, {m.Status}, {roleCodes.ToArray()})
        on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles
        """);

    public static MembershipSnapshot Snapshot(Membership m, IReadOnlyList<RoleRef> roles, IReadOnlyList<Guid> stores) =>
        new(m.Id, m.UserId, m.Status, m.IsOwner, m.JobTitle, m.CommissionPercent, m.DefaultStoreId, m.JoinedAt, roles,
            stores.Select(s => new StoreRef(s)).ToList());

    /// <summary>The membership of the company, or null; tracked (and locked) when <paramref name="lockRow"/></summary>
    public static async Task<Member?> Find(AppDbContext db, Guid id, bool lockRow, CancellationToken ct)
    {
        var sql = db.Sql;
        var text = sql.From<Membership>($"t.id = {id}");
        if (lockRow)
        {
            text.Push(" for update");
        }
        var rows = await sql.List<Membership>(text, ct);
        return rows.Count == 0 ? null : (await Fill(db, rows, ct))[0];
    }

    public static async Task<(List<Member> Page, long Total)> Page(AppDbContext db, int page, int size, CancellationToken ct)
    {
        var sql = db.Sql;
        var rows = await sql.List<Membership>(sql.From<Membership>().Push(" order by t.joined_at, t.id limit ").Value(size)
            .Push(" offset ").Value(page * size), ct);
        return (await Fill(db, rows, ct), await sql.Count<Membership>(ct: ct));
    }

    /// <summary>The roles and stores of the memberships</summary>
    private static async Task<List<Member>> Fill(AppDbContext db, List<Membership> rows, CancellationToken ct)
    {
        var sql = db.Sql;
        var ids = rows.Select(m => m.Id).ToArray();
        var links = await sql.List<MembershipRole>($"t.membership_id = any({ids})", ct: ct);
        var shops = await sql.List<MembershipStore>($"t.membership_id = any({ids})", ct: ct);
        foreach (var m in rows)
        {
            m.Roles.Clear();
            m.Roles.AddRange(links.Where(l => l.MembershipId == m.Id));
            m.Stores.Clear();
            m.Stores.AddRange(shops.Where(l => l.MembershipId == m.Id));
        }
        var roleIds = links.Select(r => r.RoleId).Distinct().ToArray();
        var roles = (await sql.List<Role>($"t.id = any({roleIds})", ct: ct)).ToDictionary(r => r.Id, r => new RoleRef(r.Id, r.Code, r.Name));
        return rows.Select(m => new Member(m,
            m.Roles.Where(r => roles.ContainsKey(r.RoleId)).Select(r => roles[r.RoleId])
                .OrderBy(r => r.Code, StringComparer.Ordinal).ToList(),
            m.Stores.Select(s => s.StoreId).Order().ToList())).ToList();
    }

    public static async Task<List<RoleRef>> ExistingRoles(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct) =>
        (await db.Sql.List<Role>($"t.id = any({ids.Distinct().ToArray()})", "t.code", ct)).Select(r => new RoleRef(r.Id, r.Code, r.Name)).ToList();

    public static async Task<List<Guid>> ExistingStores(AppDbContext db, IEnumerable<Guid> ids, CancellationToken ct) =>
        (await db.Sql.List<Store>($"t.id = any({ids.Distinct().ToArray()})", "t.id", ct)).Select(s => s.Id).ToList();

    public static async Task RequireRoleSubset(AppDbContext db, Decisao.Api.Common.Security.Caller caller, IReadOnlyCollection<RoleRef> roles, CancellationToken ct)
    {
        if (caller.Access.Owner || roles.Count == 0)
        {
            return;
        }
        var ids = roles.Select(r => r.Id).ToArray();
        var codes = (await db.Sql.List<Role>($"t.id = any({ids})", ct: ct)).Select(r => r.PermissionCodes).ToList();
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
    /// <summary>Writes the membership (read locked) with its roles and stores, as <paramref name="after"/> has them</summary>
    public static async Task Update(AppDbContext db, AuditTrail trail, MembershipSnapshot before, Member after)
    {
        var m = after.Row;
        var sql = db.Sql;
        var tenant = sql.TenantId;
        var roleIds = after.Roles.Select(r => r.Id).Distinct().ToArray();
        var storeIds = after.Stores.Distinct().ToArray();
        await sql.Update(m);
        await sql.Execute($"delete from membership_role where tenant_id = {tenant} and membership_id = {m.Id} and role_id <> all({roleIds})");
        await sql.Execute($"insert into membership_role (tenant_id, membership_id, role_id) select {tenant}, {m.Id}, unnest({roleIds}) on conflict do nothing");
        await sql.Execute($"delete from membership_store where tenant_id = {tenant} and membership_id = {m.Id} and store_id <> all({storeIds})");
        await sql.Execute($"insert into membership_store (tenant_id, membership_id, store_id) select {tenant}, {m.Id}, unnest({storeIds}) on conflict do nothing");
        await Index(db, m, after.Roles.Select(r => r.Code).ToList());
        var snapshot = after.Snapshot();
        if (Crud.Json(snapshot) != Crud.Json(before))
        {
            trail.Record(Entity, m.Id, RevType.Update, snapshot);
        }
    }

    /// <summary>409 last_owner unless another active owner remains</summary>
    public static async Task RequireOtherOwner(AppDbContext db, CancellationToken ct)
    {
        var owners = await db.Sql.Count<Membership>($"""
            t.status = 'active' and exists (select 1 from membership_role mr join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id
            where mr.tenant_id = t.tenant_id and mr.membership_id = t.id and r.code = {Common.Security.Access.OwnerRole})
            """, ct);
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
        return db.Sql.Execute($"update refresh_token set revoked_at = {now} where user_id = {user} and company_id = {company} and revoked_at is null", ct);
    }

    /// <summary>Deletes the membership (to the trash), its index and its sessions in the company; the global user stays</summary>
    public static async Task Remove(AppDbContext db, AuditTrail trail, Member member, CancellationToken ct)
    {
        var sql = db.Sql;
        var id = member.Row.Id;
        await sql.Execute($"delete from membership_role where tenant_id = {sql.TenantId} and membership_id = {id}", ct);
        await sql.Execute($"delete from membership_store where tenant_id = {sql.TenantId} and membership_id = {id}", ct);
        await sql.Execute($"delete from user_company where membership_id = {id}", ct);
        await sql.Delete(member.Row, ct);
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
