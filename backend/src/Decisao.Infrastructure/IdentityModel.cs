using System.Runtime.CompilerServices;
using System.Text.Json;
using Decisao.Domain;
using Microsoft.EntityFrameworkCore;

[assembly: InternalsVisibleTo("Decisao.Api")]
[assembly: InternalsVisibleTo("Decisao.Tests")]
namespace Decisao.Infrastructure;

internal sealed class Account
{
    public Guid Id { get; set; } = Ids.New();
    public required string Name { get; set; }
    public required string Email { get; set; }
    public string? Phone { get; set; }
    public string Locale { get; set; } = "pt-BR";
    public string PasswordHash { get; set; } = "";
    public DateTime AcceptedAt { get; set; } = DateTime.UtcNow;
    public int Failures { get; set; }
    public DateTime? LockedUntil { get; set; }
    public string? ProtectedSecret { get; set; }
    public DateTime? EnabledAt { get; set; }
    public DateTime? SetupExpires { get; set; }
    public long LastStep { get; set; }
    public List<string> Recovery { get; set; } = [];
    public string? ResetHash { get; set; }
    public DateTime? ResetUntil { get; set; }
    public string? ChallengeHash { get; set; }
    public DateTime? ChallengeExpires { get; set; }
    public Guid? ChallengeCompany { get; set; }
    public uint Version { get; set; }
}

internal sealed record TenantUser(Guid UserId, Guid TenantId, bool Active);
internal sealed record CompanyUser(Guid UserId, Guid TenantId, Guid CompanyId, string Document,
    string TradeName, string[] Roles, string[] Permissions, bool AllStores, bool Active) : ICompanyRow
{
    public string? JobTitle { get; set; }
    public decimal CommissionPercent { get; set; }
    public Guid? DefaultStoreId { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
    public DateTime? InvalidBefore { get; set; }
}
internal sealed record StoreUser(Guid UserId, Guid TenantId, Guid CompanyId, Guid StoreId) : ICompanyRow
{
    public bool Disabled { get; set; }
}
internal sealed record Registration(Guid TenantId, Guid CompanyId, string Details) : ICompanyRow;

internal sealed class LoginSession
{
    public Guid Id { get; set; } = Ids.New();
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;
    public string? UserAgent { get; set; }
    public string? Ip { get; set; }
    public Guid FamilyId { get; set; } = Ids.New();
    public required string RefreshHash { get; set; }
    public DateTime Expires { get; set; }
    public bool Revoked { get; set; }
    public uint Version { get; set; }
}

internal static class IdentityModel
{
    /// <summary>Maps company accounts, memberships and authentication records.</summary>
    internal static void Configure(ModelBuilder m)
    {
        var user = m.Entity<Account>();
        user.ToTable("account", "identity");
        user.HasIndex(x => x.Email).IsUnique();
        user.Property(x => x.Locale).HasDefaultValue("pt-BR");
        user.HasIndex(x => x.ChallengeHash).IsUnique();
        user.Property(x => x.Version).IsRowVersion();

        var tenant = m.Entity<TenantUser>();
        tenant.ToTable("tenant_user", "identity");
        tenant.HasKey(x => new { x.UserId, x.TenantId });
        tenant.HasOne<Account>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        tenant.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);

        var company = m.Entity<CompanyUser>();
        company.ToTable("company_user", "identity");
        company.HasKey(x => new { x.UserId, x.TenantId, x.CompanyId });
        company.HasIndex(x => new { x.UserId, x.Document }).IsUnique();
        company.HasOne<TenantUser>().WithMany().HasForeignKey(x => new { x.UserId, x.TenantId }).OnDelete(DeleteBehavior.Restrict);
        company.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);

        var store = m.Entity<StoreUser>();
        store.ToTable("store_user", "identity");
        store.HasKey(x => new { x.UserId, x.TenantId, x.CompanyId, x.StoreId });
        store.HasOne<CompanyUser>().WithMany().HasForeignKey(x => new { x.UserId, x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        store.HasOne<Store>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoreId }).OnDelete(DeleteBehavior.Restrict);

        var session = m.Entity<LoginSession>();
        session.ToTable("login_session", "identity");
        session.HasIndex(x => x.RefreshHash).IsUnique();
        session.HasIndex(x => new { x.UserId, x.FamilyId });
        session.Property(x => x.Version).IsRowVersion();
        session.HasOne<CompanyUser>().WithMany().HasForeignKey(x => new { x.UserId, x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);

        var reg = m.Entity<Registration>();
        reg.ToTable("registration", "identity");
        reg.HasKey(x => new { x.TenantId, x.CompanyId });
        reg.Property(x => x.Details).HasColumnType("jsonb");
        reg.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);

        user.HasIndex(x => x.ResetHash).IsUnique();
        company.Property(x => x.JoinedAt).HasDefaultValueSql("now()");
        session.Property(x => x.StartedAt).HasDefaultValueSql("now()");
        session.Property(x => x.LastUsedAt).HasDefaultValueSql("now()");
        AdministrationModel.Configure(m);

        foreach (var entity in m.Model.GetEntityTypes().Where(x => x.GetSchema() == "identity"))
            foreach (var p in entity.GetProperties().Where(p => p.Name != "Version"))
                p.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name));
    }
}
