using System.Text.Json;
using Decisao.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Infrastructure;

internal sealed class PlatformAccount
{
    public Guid Id { get; init; } = Ids.New();
    public required string Email { get; init; }
    public required string Name { get; init; }
    public string PasswordHash { get; set; } = "";
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime? LastLoginAt { get; set; }
    public string? ProtectedSecret { get; set; }
    public long LastStep { get; set; } = -1;
    public List<string> Recovery { get; set; } = [];
    public bool RecoveryRequired { get; set; }
    public string? ChallengeHash { get; set; }
    public DateTime? ChallengeExpiresAt { get; set; }
    public int Failures { get; set; }
    public DateTime? LockedUntil { get; set; }
}

internal sealed class PlatformSession
{
    public Guid Id { get; init; } = Ids.New();
    public required Guid AccountId { get; init; }
    public required Guid FamilyId { get; init; }
    public required string AccessHash { get; init; }
    public required string RefreshHash { get; init; }
    public required DateTime AccessExpiresAt { get; init; }
    public required DateTime ExpiresAt { get; init; }
    public bool Revoked { get; set; }
}

internal sealed record PlatformAudit(Guid Id, Guid AccountId, string Action, DateTime CreatedAt,
    Guid? AdministratorId = null, string? Reason = null);

internal static class PlatformIdentity
{
    /// <summary>Maps platform identities independently of tenant memberships.</summary>
    internal static void Configure(ModelBuilder model)
    {
        var account = model.Entity<PlatformAccount>();
        account.ToTable("account", "platform");
        account.HasKey(x => x.Id);
        account.HasIndex(x => x.Email).IsUnique();
        account.HasIndex(x => x.ChallengeHash).IsUnique();
        var session = model.Entity<PlatformSession>();
        session.ToTable("session", "platform");
        session.HasKey(x => x.Id);
        session.HasIndex(x => x.AccessHash).IsUnique();
        session.HasIndex(x => x.RefreshHash).IsUnique();
        session.HasIndex(x => new { x.AccountId, x.FamilyId });
        session.HasOne<PlatformAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        var audit = model.Entity<PlatformAudit>();
        audit.ToTable("audit", "platform", t => t.HasCheckConstraint("ck_platform_reset",
            """
            (action = 'factor_reset' AND administrator_id IS NOT NULL AND administrator_id <> account_id
                AND reason IS NOT NULL AND length(btrim(reason)) BETWEEN 1 AND 500)
            OR (action IN ('operator_created','operator_blocked','operator_unblocked')
                AND administrator_id IS NOT NULL AND administrator_id <> account_id AND reason IS NULL)
            OR (action NOT IN ('factor_reset','operator_created','operator_blocked','operator_unblocked')
                AND administrator_id IS NULL AND reason IS NULL)
            """));
        audit.HasKey(x => x.Id);
        audit.HasIndex(x => new { x.AccountId, x.CreatedAt });
        audit.HasOne<PlatformAccount>().WithMany().HasForeignKey(x => x.AdministratorId).OnDelete(DeleteBehavior.Restrict);
        audit.Property(x => x.Reason).HasMaxLength(500);
        audit.HasOne<PlatformAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        foreach (var entity in new[] { account.Metadata, session.Metadata, audit.Metadata })
            foreach (var property in entity.GetProperties())
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }

    /// <summary>Executes a platform identity operation in its database boundary.</summary>
    internal static async Task<T> Run<T>(NpgsqlDataSource source, Func<AppDbContext, Task<T>> action, CancellationToken ct)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(source).Options, new(Guid.Empty, Guid.Empty, Guid.Empty, Ids.New()));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.platform_identity','on',true)", ct);
        var result = await action(db);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>Stores the platform action with its actor and audit context.</summary>
    internal static void Audit(AppDbContext db, PlatformAccount account, string action)
    {
        db.SelectScope(db.Scope with { ActorId = account.Id });
        db.Add(new PlatformAudit(Ids.New(), account.Id, action, DateTime.UtcNow));
    }
}
