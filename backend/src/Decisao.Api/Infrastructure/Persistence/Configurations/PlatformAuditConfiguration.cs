// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PlatformAuditConfiguration : IEntityTypeConfiguration<PlatformAudit>
{
    public void Configure(EntityTypeBuilder<PlatformAudit> builder)
    {
        builder.ToTable("platform_audit");
        builder.HasKey(e => e.Id).HasName("pk_platform_audit");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Action).HasMaxLength(100);
        builder.Property(e => e.TargetType).HasMaxLength(50);
        builder.Property(e => e.TargetId).HasMaxLength(100);
        builder.Property(e => e.Data).HasColumnType("jsonb");
        builder.Property(e => e.Ip).HasMaxLength(45);
        builder.HasIndex(e => e.AccountId, "ix_platform_audit_account_id").HasDatabaseName("ix_platform_audit_account_id");
        builder.HasIndex(e => e.CreatedAt, "ix_platform_audit_created_at").HasDatabaseName("ix_platform_audit_created_at");
        builder.HasIndex(e => new { e.TargetType, e.TargetId }, "ix_platform_audit_target").HasDatabaseName("ix_platform_audit_target");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_audit_account_id");
    }
}
