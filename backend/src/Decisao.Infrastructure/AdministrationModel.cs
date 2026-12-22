using Decisao.Domain;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Infrastructure;

internal sealed class Profile : ICompanyRow
{
    public Guid Id { get; set; } = Ids.New();
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public string[] PermissionCodes { get; set; } = [];
    public bool Archived { get; set; }
    public uint Version { get; set; }
}

internal sealed class Invitation : ICompanyRow
{
    public Guid Id { get; set; } = Ids.New();
    public Guid TenantId { get; set; }
    public Guid CompanyId { get; set; }
    public required string Document { get; set; }
    public required string TradeName { get; set; }
    public required string Email { get; set; }
    public string? Name { get; set; }
    public required string TokenHash { get; set; }
    public Guid[] RoleIds { get; set; } = [];
    public Guid[] StoreIds { get; set; } = [];
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public uint Version { get; set; }
}

internal sealed class PendingMail
{
    public Guid Id { get; set; } = Ids.New();
    public required string Payload { get; set; }
    public DateTime NextAttempt { get; set; } = DateTime.UtcNow;
    public int Attempts { get; set; }
    public DateTime? SentAt { get; set; }
}

internal static class AdministrationModel
{
    /// <summary>Maps administration records and their scoped database constraints.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var role = model.Entity<Profile>();
        role.ToTable("profile", "identity");
        role.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        role.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
        role.Property(x => x.Version).IsRowVersion();
        role.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        var invite = model.Entity<Invitation>();
        invite.ToTable("invitation", "identity");
        invite.HasKey(x => new { x.TenantId, x.CompanyId, x.Id });
        invite.HasIndex(x => x.TokenHash).IsUnique();
        invite.HasIndex(x => new { x.TenantId, x.CompanyId, x.Email }).IsUnique();
        invite.Property(x => x.Version).IsRowVersion();
        invite.HasOne<Company>().WithMany().HasForeignKey(x => new { x.TenantId, x.CompanyId }).OnDelete(DeleteBehavior.Restrict);
        var mail = model.Entity<PendingMail>();
        mail.ToTable("mail_outbox", "identity");
        mail.Property(x => x.Id).ValueGeneratedNever();
        mail.HasIndex(x => x.NextAttempt).HasFilter("sent_at IS NULL AND attempts < 6");
    }
}
