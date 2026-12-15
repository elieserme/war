// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class AuditRecordConfiguration : IEntityTypeConfiguration<AuditRecord>
{
    public void Configure(EntityTypeBuilder<AuditRecord> builder)
    {
        builder.ToTable("audit_record", t =>
        {
            t.HasCheckConstraint("ck_audit_record_rev_type", "rev_type in (0, 1, 2)");
        });
        builder.HasKey(e => new { e.TenantId, e.RevisionId, e.EntityType, e.EntityId });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.EntityType).HasMaxLength(100);
        builder.Property(e => e.Data).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.TenantId, e.EntityType, e.EntityId, e.RevisionId }).HasDatabaseName("ix_audit_record_entity");
        builder.HasIndex(e => new { e.TenantId, e.RevisionId }).HasFilter("rev_type = 2").HasDatabaseName("ix_audit_record_sync_delete");
        builder.HasIndex(e => new { e.TenantId, e.EntityType, e.RevType }).HasDatabaseName("ix_audit_record_rev_type");
        // The trash of a resource, newest first
        builder.HasIndex(e => new { e.TenantId, e.EntityType, e.RevisionId }).IsDescending(false, false, true).HasFilter("rev_type = 2")
            .HasDatabaseName("ix_audit_record_trash");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_audit_record_tenant_id");
        builder.HasOne<AuditRevision>().WithMany(p => p.Records).HasForeignKey(e => new { e.TenantId, e.RevisionId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_audit_record_revision_id");
    }
}
