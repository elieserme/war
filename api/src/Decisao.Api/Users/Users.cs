using System.Text.RegularExpressions;
using Decisao.Api.Auth;
using Decisao.Api.Core;
using Decisao.Api.Mail;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Users;

/// <summary>
/// Writes memberships of the current company and keeps the global UserCompany index and
/// the access cache in step. The last active owner can never be removed, suspended or
/// lose the owner role (04 §2.2).
/// </summary>
public sealed class MembershipService(AppDb db, Accesses accesses)
{
    // In the company's transaction (AppDb.Tenant is the company)
    public Membership Create(Guid userId, IEnumerable<Role> roles, IEnumerable<Store> stores, bool isOwner)
    {
        var membership = new Membership
        {
            Id = Ids.New(),
            UserId = userId,
            IsOwner = isOwner,
            Roles = [.. roles],
            Stores = [.. stores],
        };
        db.Add(membership);
        return membership;
    }

    public async Task Index(Membership membership, string companyId)
    {
        var entry = await db.Set<UserCompany>().FirstOrDefaultAsync(u => u.MembershipId == membership.Id);
        if (entry is null)
        {
            entry = new UserCompany
            {
                MembershipId = membership.Id,
                UserId = membership.UserId,
                CompanyId = companyId,
                Status = membership.Status,
            };
            db.Add(entry);
        }
        entry.Status = membership.Status;
        entry.Roles = membership.RoleCodes();
    }

    public async Task<Membership> Update(string companyId, Guid id, ICollection<Guid> roleIds, ICollection<Guid>? storeIds,
        string? status, string? jobTitle, decimal? commissionPercent, Guid? defaultStoreId, bool callerIsOwner)
    {
        var membership = await db.Set<Membership>().FirstOrDefaultAsync(m => m.Id == id) ?? throw Problem.NotFound();
        var roles = await Roles(roleIds);
        var ownerBefore = membership.HasRole(Role.Owner);
        var ownerAfter = roles.Any(role => role.Code == Role.Owner);
        if (ownerBefore != ownerAfter && !callerIsOwner)
        {
            throw Problem.Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.");
        }
        var stores = await Stores(storeIds);
        if (defaultStoreId is { } storeId && !await db.Set<Store>().AnyAsync(s => s.Id == storeId))
        {
            throw InvalidReference("defaultStoreId");
        }
        var newStatus = status ?? membership.Status;
        if (IsActiveOwner(membership) && !(ownerAfter && newStatus == Membership.ActiveStatus))
        {
            await RequireOtherOwner();
        }
        Replace(membership.Roles, roles);
        Replace(membership.Stores, stores);
        membership.Status = newStatus;
        membership.JobTitle = jobTitle;
        membership.CommissionPercent = commissionPercent ?? 0m;
        membership.DefaultStoreId = defaultStoreId;
        await Index(membership, companyId);
        if (membership.Status != Membership.ActiveStatus)
        {
            await RevokeUserInCompany(membership.UserId, companyId);
        }
        return membership;
    }

    // The membership goes to the trash; the global user stays
    public async Task Remove(string companyId, Guid id)
    {
        var membership = await db.Set<Membership>().FirstOrDefaultAsync(m => m.Id == id) ?? throw Problem.NotFound();
        if (IsActiveOwner(membership))
        {
            await RequireOtherOwner();
        }
        db.Remove(membership);
        await db.Set<UserCompany>().Where(u => u.MembershipId == id).ExecuteDeleteAsync();
        await RevokeUserInCompany(membership.UserId, companyId);
    }

    public async Task<Membership> Restore(string companyId, Guid id)
    {
        if (await db.Set<Membership>().AnyAsync(m => m.Id == id))
        {
            throw Problem.Conflict("conflict", "O registro já existe.");
        }
        var snapshot = await new History<Membership>(db).DeletedSnapshot(id) ?? throw Problem.NotFound();
        if (await db.Set<Membership>().AnyAsync(m => m.UserId == snapshot.UserId))
        {
            throw Problem.Conflict("restore_conflict", "O usuário já faz parte da empresa.");
        }
        // The roles and stores of the snapshot are the rows that still exist
        var roleIds = snapshot.Roles.Select(r => r.Id).ToList();
        var storeIds = snapshot.Stores.Select(s => s.Id).ToList();
        snapshot.Roles = await db.Set<Role>().Where(r => roleIds.Contains(r.Id)).ToListAsync();
        snapshot.Stores = await db.Set<Store>().Where(s => storeIds.Contains(s.Id)).ToListAsync();
        db.Add(snapshot);
        await Index(snapshot, companyId);
        return snapshot;
    }

    public void Invalidate() => accesses.Invalidate();

    // Every id must exist in this company, or 422 invalid_reference
    public async Task<List<Role>> Roles(ICollection<Guid>? ids)
    {
        var wanted = ids?.Distinct().ToList() ?? [];
        var roles = await db.Set<Role>().Where(r => wanted.Contains(r.Id)).ToListAsync();
        return roles.Count == wanted.Count ? roles : throw InvalidReference("roleIds");
    }

    public async Task<List<Store>> Stores(ICollection<Guid>? ids)
    {
        var wanted = ids?.Distinct().ToList() ?? [];
        var stores = await db.Set<Store>().Where(s => wanted.Contains(s.Id)).ToListAsync();
        return stores.Count == wanted.Count ? stores : throw InvalidReference("storeIds");
    }

    // Invitation ids to rows, skipping what was deleted since the invitation
    public async Task<List<Role>> ExistingRoles(IEnumerable<Guid> ids)
    {
        var wanted = ids.ToList();
        return await db.Set<Role>().Where(r => wanted.Contains(r.Id)).ToListAsync();
    }

    public async Task<List<Store>> ExistingStores(IEnumerable<Guid> ids)
    {
        var wanted = ids.ToList();
        return await db.Set<Store>().Where(s => wanted.Contains(s.Id)).ToListAsync();
    }

    public Task RevokeUserInCompany(Guid userId, string companyId)
    {
        var now = Clock.Now();
        return db.Set<RefreshToken>().Where(t => t.UserId == userId && t.CompanyId == companyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now));
    }

    private static void Replace<T>(List<T> current, List<T> wanted)
    {
        current.RemoveAll(each => !wanted.Contains(each));
        current.AddRange(wanted.Where(each => !current.Contains(each)));
    }

    private static bool IsActiveOwner(Membership membership) =>
        membership.HasRole(Role.Owner) && membership.Status == Membership.ActiveStatus;

    // Checked before any change, so a refused one leaves nothing to roll back
    private async Task RequireOtherOwner()
    {
        var owners = await db.Set<Membership>().CountAsync(m => m.Status == Membership.ActiveStatus && m.Roles.Any(r => r.Code == Role.Owner));
        if (owners <= 1)
        {
            throw Problem.Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.");
        }
    }

    private static Problem InvalidReference(string field) => new(422, "invalid_reference", "Referência inválida",
        "Um ou mais registros informados não existem.", new Dictionary<string, List<string>> { [field] = ["Registro não encontrado."] });
}

/// <summary>
/// The members of the company (04 §4): {id} is the membership id. Members join by
/// invitation (/v1/users/invitations), so there is no POST. A delete removes the membership
/// (to the trash) and its sessions in this company, never the global user.
/// </summary>
public sealed class UserEndpoints : ApiEndpoint
{
    public sealed record UserSummary(Guid Id, string Name, string Email);

    public sealed record RoleSummary(Guid Id, string? Code, string? Name);

    public sealed record MemberView(Guid Id, UserSummary? User, List<RoleSummary> Roles, List<Guid> StoreIds, string Status,
        bool IsOwner, string? JobTitle, decimal CommissionPercent, Guid? DefaultStoreId, DateTimeOffset JoinedAt);

    public sealed class MemberUpdate
    {
        [NotNull]
        public HashSet<Guid>? RoleIds { get; set; }

        public HashSet<Guid>? StoreIds { get; set; }

        [Pattern("active|suspended")]
        public string? Status { get; set; }

        [Size(max: 255)]
        public string? JobTitle { get; set; }

        [DecimalMin("0"), DecimalMax("100")]
        public decimal? CommissionPercent { get; set; }

        public Guid? DefaultStoreId { get; set; }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/users").WithTags("Users");
        group.On<UserEndpoints>("GET", "/", e => e.List()).ProducesPage<MemberView>();
        group.On<UserEndpoints>("GET", "/trash", e => e.Trash()).ProducesPage<RevisionOf<Membership>>();
        group.On<UserEndpoints>("GET", "/{id}", e => e.One()).Produces<MemberView>().ProducesNotFound();
        group.On<UserEndpoints>("PUT", "/{id}", e => e.Update()).AcceptsJson<MemberUpdate>().Produces<MemberView>()
            .ProducesNotFound().ProducesConflict();
        group.On<UserEndpoints>("DELETE", "/{id}", e => e.Delete()).Produces(StatusCodes.Status204NoContent)
            .ProducesNotFound().ProducesConflict();
        group.On<UserEndpoints>("POST", "/{id}/restore", e => e.Restore()).Produces<MemberView>()
            .ProducesNotFound().ProducesConflict();
        group.On<UserEndpoints>("GET", "/{id}/revisions", e => e.Revisions()).Produces<List<RevisionOf<Membership>>>()
            .ProducesNotFound();
    }

    private MembershipService Memberships => new(Db, Service<Accesses>());

    private async Task<IResult> List()
    {
        await Require("users.read");
        var (page, size) = Pages.Of(Http.Request);
        var members = await Db.Set<Membership>().AsNoTracking().OrderBy(m => m.JoinedAt).ThenBy(m => m.Id)
            .Skip(page * size).Take(size).ToListAsync();
        return Pages.Response(Http, await Views(members), page, size, await Db.Set<Membership>().LongCountAsync());
    }

    private async Task<IResult> One()
    {
        var id = PathId();
        await Require("users.read");
        var membership = await Db.Set<Membership>().AsNoTracking().FirstOrDefaultAsync(m => m.Id == id) ?? throw Problem.NotFound();
        return Core.Http.Json((await Views([membership]))[0]);
    }

    private async Task<IResult> Update()
    {
        var id = PathId();
        var update = await Required<MemberUpdate>("update");
        await Require("users.update");
        var owner = await CallerIsOwner();
        var memberships = Memberships;
        var membership = await InTransaction(() => memberships.Update(CompanyId, id, update.RoleIds!, update.StoreIds, update.Status,
            update.JobTitle, update.CommissionPercent, update.DefaultStoreId, owner));
        memberships.Invalidate();
        return Core.Http.Json((await Views([membership]))[0]);
    }

    private async Task<IResult> Delete()
    {
        var id = PathId();
        await Require("users.delete");
        var memberships = Memberships;
        await InTransaction(() => memberships.Remove(CompanyId, id));
        memberships.Invalidate();
        return Core.Http.NoContent();
    }

    private async Task<IResult> Trash()
    {
        await Require("users.delete");
        var (page, size) = Pages.Of(Http.Request);
        var (items, total) = await new History<Membership>(Db).Trash(page, size);
        return Pages.Response(Http, items, page, size, total);
    }

    private async Task<IResult> Restore()
    {
        var id = PathId();
        await Require("users.delete");
        var memberships = Memberships;
        var membership = await InTransaction(() => memberships.Restore(CompanyId, id));
        memberships.Invalidate();
        return Core.Http.Json((await Views([membership]))[0]);
    }

    private async Task<IResult> Revisions()
    {
        var id = PathId();
        await Require("users.audit");
        var revisions = await new History<Membership>(Db).Revisions(id);
        return revisions.Count == 0 ? throw Problem.NotFound() : Core.Http.Json(revisions);
    }

    private async Task<List<MemberView>> Views(List<Membership> list)
    {
        var ids = list.Select(m => m.UserId).ToList();
        var users = await Db.Set<User>().AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
        return list.Select(membership =>
        {
            var user = users.GetValueOrDefault(membership.UserId);
            return new MemberView(membership.Id, user is null ? null : new UserSummary(user.Id, user.Name, user.Email),
                membership.Roles.OrderBy(r => r.Code, StringComparer.Ordinal).Select(r => new RoleSummary(r.Id, r.Code, r.Name)).ToList(),
                membership.Stores.Select(s => s.Id).Order().ToList(), membership.Status, membership.IsOwner, membership.JobTitle,
                membership.CommissionPercent, membership.DefaultStoreId, membership.JoinedAt);
        }).ToList();
    }

    private async Task<bool> CallerIsOwner() => (await Current.Access()).Owner;
}

// The catalog of permissions grouped by module (04 §4), to build roles
public sealed class PermissionEndpoints : ApiEndpoint
{
    public sealed record PermissionView(string Code, string Description);

    public sealed record ModuleView(string Module, List<PermissionView> Permissions);

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGroup("/v1/permissions").WithTags("Permissions").On<PermissionEndpoints>("GET", "/", e => e.List())
            .Produces<List<ModuleView>>();

    private async Task<IResult> List()
    {
        await Require("roles.read");
        var permissions = await Db.Set<Permission>().AsNoTracking().OrderBy(p => p.Module).ThenBy(p => p.Code).ToListAsync();
        var modules = permissions.GroupBy(p => p.Module)
            .Select(g => new ModuleView(g.Key, g.Select(p => new PermissionView(p.Code, p.Description)).ToList())).ToList();
        return Core.Http.Json(modules);
    }
}

/// <summary>
/// Roles of the company (04 §4): body { code, name, description, permissionCodes[] }.
/// System roles cannot be deleted nor have the code changed, and owner cannot be edited at
/// all (it is granted every permission). The catalog has no roles.trash, so the trash and
/// the restore need roles.delete.
/// </summary>
public sealed partial class RoleResource : Resource<Role>
{
    protected override string Permission => "roles";

    protected override string TrashPermission => "roles.delete";

    [GeneratedRegex("^[a-z][a-z0-9_]{1,49}$")]
    private static partial Regex Code();

    protected override async Task Validate(Role role, Role? existing)
    {
        if (existing is not null && existing.Code == Role.Owner)
        {
            throw Problem.Conflict("conflict", "O perfil owner não pode ser alterado.");
        }
        if (existing is not null && existing.IsSystem && existing.Code != role.Code)
        {
            throw Problem.Validation("code", "O código de um perfil de sistema não pode ser alterado.");
        }
        if (role.Code is null || !Code().IsMatch(role.Code))
        {
            throw Problem.Validation("code", "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.");
        }
        if (string.IsNullOrWhiteSpace(role.Name))
        {
            throw Problem.Validation("name", "Informe o nome.");
        }
        role.IsSystem = existing is not null && existing.IsSystem;
        role.PermissionCodes = role.PermissionCodes.Distinct().Order(StringComparer.Ordinal).ToList();
        var known = await Db.Set<Permission>().Where(p => role.PermissionCodes.Contains(p.Code)).Select(p => p.Code).ToListAsync();
        var unknown = role.PermissionCodes.Except(known).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            throw Problem.Validation("permissionCodes", "Permissões desconhecidas: " + string.Join(", ", unknown));
        }
    }

    protected override Task BeforeDelete(Role existing) => existing.IsSystem
        ? throw Problem.Conflict("cannot_delete", "Perfis de sistema não podem ser excluídos.")
        : Task.CompletedTask;

    protected override Task AfterWrite()
    {
        Service<Accesses>().Invalidate();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Invitations of the company (02 §5.4, 04 §4). The e-mail carries the link
/// ${WEB_URL}/auth/accept-invite?token=..., accepted at /v1/auth/invitations/{token}/accept.
/// Only an owner can invite someone as owner.
/// </summary>
public sealed class InvitationEndpoints : ApiEndpoint
{
    public sealed record InvitationView(Guid Id, string Email, string? Name, List<Guid> RoleIds, List<Guid> StoreIds, string Status,
        DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? AcceptedAt)
    {
        public static InvitationView Of(Invitation invitation) => new(invitation.Id, invitation.Email, invitation.Name,
            invitation.RoleIds, invitation.StoreIds, invitation.CurrentStatus(Clock.Now()), invitation.ExpiresAt, invitation.CreatedAt,
            invitation.AcceptedAt);
    }

    public sealed class InvitationRequest
    {
        [NotBlank, Email, Size(max: 255)]
        public string? Email { get; set; }

        [Size(max: 255)]
        public string? Name { get; set; }

        [NotEmpty]
        public HashSet<Guid>? RoleIds { get; set; }

        public HashSet<Guid>? StoreIds { get; set; }
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/users/invitations").WithTags("Invitations");
        group.On<InvitationEndpoints>("GET", "/", e => e.List()).Produces<List<InvitationView>>();
        group.On<InvitationEndpoints>("POST", "/", e => e.Invite()).AcceptsJson<InvitationRequest>()
            .Produces<InvitationView>(StatusCodes.Status201Created).ProducesConflict();
        group.On<InvitationEndpoints>("POST", "/{id}/resend", e => e.Resend()).Produces<InvitationView>().ProducesNotFound();
        group.On<InvitationEndpoints>("DELETE", "/{id}", e => e.Revoke()).Produces(StatusCodes.Status204NoContent)
            .ProducesNotFound();
    }

    private async Task<IResult> List()
    {
        await Require("users.read");
        var companyId = CompanyId;
        var invitations = await Db.Set<Invitation>().AsNoTracking().Where(i => i.CompanyId == companyId)
            .OrderByDescending(i => i.CreatedAt).ToListAsync();
        return Core.Http.Json(invitations.Select(InvitationView.Of).ToList());
    }

    private async Task<IResult> Invite()
    {
        var request = await Required<InvitationRequest>("request");
        await Require("users.invite");
        var email = Documents.NormalizeEmail(request.Email)!;
        var companyId = CompanyId;
        var memberships = new MembershipService(Db, Service<Accesses>());
        var created = await InTransaction(async () =>
        {
            var roles = await memberships.Roles(request.RoleIds);
            if (roles.Any(role => role.Code == Role.Owner) && !(await Current.Access()).Owner)
            {
                throw Problem.Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.");
            }
            await memberships.Stores(request.StoreIds);
            var member = await (
                from u in Db.Set<User>()
                join c in Db.Set<UserCompany>() on u.Id equals c.UserId
                where u.Email == email && c.CompanyId == companyId
                select c).AnyAsync();
            if (member)
            {
                throw Problem.Conflict("duplicate", "Este e-mail já faz parte da empresa.");
            }
            var now = Clock.Now();
            if (await Db.Set<Invitation>().AnyAsync(i => i.CompanyId == companyId && i.Email == email
                    && i.Status == Invitation.Pending && i.ExpiresAt > now))
            {
                throw Problem.Conflict("duplicate", "Já existe um convite pendente para este e-mail.");
            }
            // A pending one that expired gives way to the new one (unique pending per e-mail)
            await Db.Set<Invitation>().Where(i => i.CompanyId == companyId && i.Email == email && i.Status == Invitation.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, Invitation.Expired));
            var invitation = new Invitation
            {
                CompanyId = companyId,
                Email = email,
                Name = request.Name,
                RoleIds = [.. request.RoleIds!],
                StoreIds = request.StoreIds is null ? [] : [.. request.StoreIds],
                CreatedBy = UserId,
            };
            await Send(invitation);
            Db.Add(invitation);
            return invitation;
        });
        return Core.Http.Json(InvitationView.Of(created), 201);
    }

    // A new token and expiry; the old link stops working
    private async Task<IResult> Resend()
    {
        var id = PathId();
        await Require("users.invite");
        var companyId = CompanyId;
        var invitation = await InTransaction(async () =>
        {
            var invitation = await Db.Set<Invitation>().FirstOrDefaultAsync(i => i.Id == id && i.CompanyId == companyId)
                ?? throw Problem.NotFound();
            var status = invitation.CurrentStatus(Clock.Now());
            if (status != Invitation.Pending && status != Invitation.Expired)
            {
                throw Problem.Conflict("conflict", "Este convite já foi " + (status == Invitation.Accepted ? "aceito." : "revogado."));
            }
            invitation.Status = Invitation.Pending;
            await Send(invitation);
            return invitation;
        });
        return Core.Http.Json(InvitationView.Of(invitation));
    }

    private async Task<IResult> Revoke()
    {
        var id = PathId();
        await Require("users.invite");
        var companyId = CompanyId;
        await InTransaction(async () =>
        {
            var invitation = await Db.Set<Invitation>().FirstOrDefaultAsync(i => i.Id == id && i.CompanyId == companyId)
                ?? throw Problem.NotFound();
            if (invitation.Status == Invitation.Accepted)
            {
                throw Problem.Conflict("conflict", "Este convite já foi aceito.");
            }
            invitation.Status = Invitation.Revoked;
        });
        return Core.Http.NoContent();
    }

    private async Task Send(Invitation invitation)
    {
        var token = OpaqueTokens.Generate();
        invitation.TokenHash = OpaqueTokens.Hash(token);
        invitation.ExpiresAt = Clock.Now().AddHours(Settings.InviteTtlHours);
        var company = await Db.Set<Company>().AsNoTracking().FirstAsync(c => c.Id == invitation.CompanyId);
        EmailOutbox.Enqueue(Db, invitation.CompanyId, invitation.Email, "invite", new Dictionary<string, string>
        {
            ["name"] = invitation.Name ?? "",
            ["company"] = company.TradeName,
            ["link"] = Settings.WebUrl + "/auth/accept-invite?token=" + token,
            ["hours"] = Settings.InviteTtlHours.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
    }
}
