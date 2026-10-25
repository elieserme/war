using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Auth;

// ---- global: shared by every company, without tenant_id

// A company, the tenant: its id is the CNPJ (or CPF) and every company row carries it
public sealed class Company
{
    public const string ActiveStatus = "active";

    public required string Id { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }

    // Razão social and nome fantasia
    public required string LegalName { get; set; }
    public required string TradeName { get; set; }

    // mei, simples_nacional, simples_excesso, lucro_presumido or lucro_real
    public string TaxRegime { get; set; } = "simples_nacional";
    public string? StateRegistration { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? ZipCode { get; set; }
    public string? Street { get; set; }
    public string? Number { get; set; }
    public string? Complement { get; set; }
    public string? District { get; set; }
    public string? City { get; set; }
    public string? CityIbgeCode { get; set; }
    public string? State { get; set; }

    // active, suspended or cancelled: only active companies can be signed in to
    public string Status { get; set; } = ActiveStatus;
    public string? TermsVersion { get; set; }

    // Storage key of the logo (02 §9.2); the thumbnail key comes from it
    public string? LogoPath { get; set; }
}

/// <summary>
/// A person, global: one account can be a member of many companies (Membership, in each
/// company, with an index in UserCompany)
/// </summary>
public sealed class User
{
    public Guid Id { get; set; }
    public DateTimeOffset? CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
    public required string Name { get; set; }

    // Always lower case (NormalizeEmail), so lookups and the unique constraint ignore case
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public string? Phone { get; set; }
    public string Locale { get; set; } = "pt-BR";
    public DateTimeOffset? TermsAcceptedAt { get; set; }
    public DateTimeOffset? PasswordChangedAt { get; set; }

    // Storage key of the avatar (02 §9.2)
    public string? AvatarPath { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    // The company signin picks when the user has many and none is asked for
    public string? LastTenantId { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }

    public bool IsLocked(DateTimeOffset now) => LockedUntil is { } until && until > now;

    public static string? NormalizeEmail(string? email) => Documents.NormalizeEmail(email);
}

// Catalog of permissions (04 §2.1), seeded by the migrations and read only
public sealed class Permission
{
    public required string Code { get; set; }
    public required string Module { get; set; }
    public required string Description { get; set; }
}

/// <summary>
/// Global index of the memberships (one row per Membership of a company), so signin and
/// switch-tenant list the companies of a user without reading every company. Status and
/// roles are a copy for that listing; the membership is the source of truth.
/// </summary>
public sealed class UserCompany
{
    public const string ActiveStatus = "active";

    public Guid MembershipId { get; set; }
    public Guid UserId { get; set; }
    public required string CompanyId { get; set; }
    public required string Status { get; set; }
    public List<string> Roles { get; set; } = [];
}

/// <summary>
/// Rotating refresh token (02 §5.1). Only its SHA-256 is stored. Every refresh revokes the
/// token used and issues the next one in the same family; a family is one session.
/// </summary>
public sealed class RefreshToken
{
    public Guid Id { get; set; } = Ids.New();
    public Guid UserId { get; set; }
    public required string CompanyId { get; set; }
    public Guid FamilyId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? ReplacedBy { get; set; }
    public string? UserAgent { get; set; }
    public string? Ip { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
}

// Single-use password reset link (02 §5.1); only its SHA-256 is stored
public sealed class PasswordResetToken
{
    public Guid Id { get; set; } = Ids.New();
    public Guid UserId { get; set; }
    public required string TokenHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public string? Ip { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
}

/// <summary>
/// Invitation to join a company (02 §5.4). Global, because the public accept link finds it
/// by the token alone, before any company is known. Only the SHA-256 of the token is stored.
/// </summary>
public sealed class Invitation
{
    public const string Pending = "pending";
    public const string Accepted = "accepted";
    public const string Revoked = "revoked";
    public const string Expired = "expired";

    public Guid Id { get; set; } = Ids.New();
    public required string CompanyId { get; set; }
    public required string Email { get; set; }
    public string? Name { get; set; }
    public List<Guid> RoleIds { get; set; } = [];
    public List<Guid> StoreIds { get; set; } = [];
    public string TokenHash { get; set; } = "";
    public string Status { get; set; } = Pending;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public Guid? AcceptedUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = Clock.Now();
    public Guid? CreatedBy { get; set; }

    // pending past its expiry reads as expired, before the cleanup job marks it
    public string CurrentStatus(DateTimeOffset now) => Status == Pending && ExpiresAt <= now ? Expired : Status;
}

// ---- of the company

/// <summary>
/// A set of permissions of the company (04 §2). The system roles come from the seed of the
/// company; owner has no permissions of its own, it is granted the whole catalog.
/// </summary>
public sealed class Role : TenantModel
{
    public const string Owner = "owner";

    public string? Code { get; set; }

    public string? Name { get; set; }

    public string? Description { get; set; }

    // System roles cannot be deleted nor have the code changed; set only by the seed
    [ReadOnlyApi]
    public bool IsSystem { get; set; }

    private List<string> permissionCodes = [];

    public List<string> PermissionCodes { get => permissionCodes; set => permissionCodes = value ?? []; }
}

/// <summary>
/// A user in this company (company_users in the docs, 03 §2): its roles, the stores it may
/// operate (none means all) and whether it is active. The user itself is global.
/// </summary>
public sealed class Membership : TenantModel
{
    public const string ActiveStatus = "active";
    public const string Suspended = "suspended";

    public Guid UserId { get; set; }

    // active or suspended
    public string Status { get; set; } = ActiveStatus;

    // The user who created the company
    public bool IsOwner { get; set; }

    public string? JobTitle { get; set; }

    [Precision(7, 4)]
    public decimal CommissionPercent { get; set; }

    public Guid? DefaultStoreId { get; set; }

    public DateTimeOffset JoinedAt { get; set; } = Clock.Now();

    public List<Role> Roles { get; set; } = [];

    public List<Store> Stores { get; set; } = [];

    public bool HasRole(string code) => Roles.Any(r => r.Code == code);

    public List<string> RoleCodes() => Roles.Select(r => r.Code!).Order(StringComparer.Ordinal).ToList();
}

public sealed class MembershipRole : ITenantEntity
{
    public string TenantId { get; set; } = "";
    public Guid MembershipId { get; set; }
    public Guid RoleId { get; set; }
}

public sealed class MembershipStore : ITenantEntity
{
    public string TenantId { get; set; } = "";
    public Guid MembershipId { get; set; }
    public Guid StoreId { get; set; }
}

public static class AuthSchema
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Company>(e =>
        {
            e.ToTable("company");
            e.Property(c => c.Id).HasMaxLength(14);
            e.Property(c => c.TaxRegime).HasMaxLength(30);
            e.Property(c => c.ZipCode).HasMaxLength(8);
            e.Property(c => c.CityIbgeCode).HasMaxLength(7);
            e.Property(c => c.State).HasMaxLength(2);
            e.Property(c => c.Status).HasMaxLength(20);
        });
        model.Entity<User>(e =>
        {
            e.ToTable("custom_user");
            e.HasIndex(u => u.Email).IsUnique();
            e.Property(u => u.Locale).HasMaxLength(10);
            e.Property(u => u.LastTenantId).HasMaxLength(14);
            e.HasOne<Company>().WithMany().HasForeignKey(u => u.LastTenantId).OnDelete(DeleteBehavior.SetNull);
        });
        model.Entity<Permission>(e =>
        {
            e.ToTable("permission");
            e.HasKey(p => p.Code);
            e.Property(p => p.Code).HasMaxLength(100);
            e.Property(p => p.Module).HasMaxLength(50);
        });
        model.Entity<UserCompany>(e =>
        {
            e.ToTable("user_company");
            e.HasKey(u => u.MembershipId);
            e.HasIndex(u => new { u.UserId, u.CompanyId }).IsUnique();
            e.Property(u => u.CompanyId).HasMaxLength(14);
            e.Property(u => u.Status).HasMaxLength(20);
            e.HasOne<User>().WithMany().HasForeignKey(u => u.UserId);
            e.HasOne<Company>().WithMany().HasForeignKey(u => u.CompanyId);
        });
        model.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_token");
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => t.FamilyId);
            e.HasIndex(t => t.UserId).HasFilter("revoked_at is null");
            e.Property(t => t.CompanyId).HasMaxLength(14);
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.Property(t => t.UserAgent).HasMaxLength(500);
            e.Property(t => t.Ip).HasMaxLength(45);
            e.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
            e.HasOne<Company>().WithMany().HasForeignKey(t => t.CompanyId);
        });
        model.Entity<PasswordResetToken>(e =>
        {
            e.ToTable("password_reset_token");
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.Property(t => t.TokenHash).HasMaxLength(64);
            e.Property(t => t.Ip).HasMaxLength(45);
            e.HasOne<User>().WithMany().HasForeignKey(t => t.UserId);
        });
        model.Entity<Invitation>(e =>
        {
            e.ToTable("invitation");
            e.HasIndex(i => i.TokenHash).IsUnique();
            e.HasIndex(i => new { i.CompanyId, i.Email }).IsUnique().HasFilter("status = 'pending'")
                .HasDatabaseName("uq_invitation_pending");
            e.Property(i => i.CompanyId).HasMaxLength(14);
            e.Property(i => i.TokenHash).HasMaxLength(64);
            e.Property(i => i.Status).HasMaxLength(20);
            e.HasOne<Company>().WithMany().HasForeignKey(i => i.CompanyId);
        });

        model.Entity<Role>(e =>
        {
            e.UniqueInTenant(nameof(Role.Code));
            e.Property(r => r.Code).HasMaxLength(50).IsRequired();
            e.Property(r => r.Name).HasMaxLength(255).IsRequired();
            e.Property(r => r.Description).HasMaxLength(1000);
        });
        model.Entity<Membership>(e =>
        {
            e.UniqueInTenant(nameof(Membership.UserId));
            e.Property(m => m.Status).HasMaxLength(20);
            e.References<Membership, Store>(nameof(Membership.DefaultStoreId));
            e.HasMany(m => m.Roles).WithMany().UsingEntity<MembershipRole>(
                r => r.HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict),
                l => l.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Cascade),
                j =>
                {
                    j.ToTable("membership_role");
                    j.HasKey(x => new { x.MembershipId, x.RoleId });
                });
            e.HasMany(m => m.Stores).WithMany().UsingEntity<MembershipStore>(
                r => r.HasOne<Store>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict),
                l => l.HasOne<Membership>().WithMany().HasForeignKey(x => x.MembershipId).OnDelete(DeleteBehavior.Cascade),
                j =>
                {
                    j.ToTable("membership_store");
                    j.HasKey(x => new { x.MembershipId, x.StoreId });
                });
            e.Navigation(m => m.Roles).AutoInclude();
            e.Navigation(m => m.Stores).AutoInclude();
        });
    }
}
