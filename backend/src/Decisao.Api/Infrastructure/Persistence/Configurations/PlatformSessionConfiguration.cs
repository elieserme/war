// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PlatformSessionConfiguration : IEntityTypeConfiguration<PlatformSession>
{
    public void Configure(EntityTypeBuilder<PlatformSession> builder)
    {
        builder.ToTable("platform_session");
        builder.HasKey(e => e.Id).HasName("pk_platform_session");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TokenHash).HasMaxLength(64);
        builder.Property(e => e.UserAgent).HasMaxLength(500);
        builder.Property(e => e.Ip).HasMaxLength(45);
        builder.HasIndex(e => e.AccountId, "ix_platform_session_account_id").HasFilter("revoked_at IS NULL").HasDatabaseName("ix_platform_session_account_id");
        builder.HasIndex(e => e.FamilyId, "ix_platform_session_family_id").HasDatabaseName("ix_platform_session_family_id");
        builder.HasIndex(e => e.TokenHash, "uq_platform_session_token_hash").IsUnique().HasDatabaseName("uq_platform_session_token_hash");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_session_account_id");
    }
}
