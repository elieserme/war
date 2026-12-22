using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void AuditRecord(ModelBuilder model)
    {
        var table = model.Entity("audit_record");
        table.ToTable("audit_record");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<long>("revision_id").HasColumnType("bigint").IsRequired();
        table.Property<string>("entity_type").HasColumnType("character varying(100)").IsRequired();
        table.Property<Guid>("entity_id").HasColumnType("uuid").IsRequired();
        table.Property<short>("rev_type").HasColumnType("smallint").IsRequired();
        table.Property<string>("data").HasColumnType("jsonb").IsRequired();
        table.HasKey("tenant_id", "revision_id", "entity_type", "entity_id").HasName("pk_audit_record");
        table.ToTable(t => t.HasCheckConstraint("ck_audit_record_rev_type", "(rev_type in (0, 1, 2))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "entity_type", "entity_id", "revision_id" }, "ix_audit_record_entity");
        table.HasIndex(new[] { "tenant_id", "entity_type", "rev_type" }, "ix_audit_record_rev_type");
        table.HasIndex(new[] { "tenant_id", "revision_id" }, "ix_audit_record_sync_delete").HasFilter("rev_type = 2");
        table.HasIndex(new[] { "tenant_id", "entity_type", "revision_id" }, "ix_audit_record_trash").IsDescending(false, false, true).HasFilter("rev_type = 2");
    }
}
