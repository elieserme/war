using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void AuditLogs(ModelBuilder model)
    {
        var table = model.Entity("audit_logs");
        table.ToTable("audit_logs");
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().HasDefaultValueSql("uuidv7()");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid?>("user_id").HasColumnType("uuid");
        table.Property<string>("entity_name").HasColumnType("text").IsRequired();
        table.Property<string>("entity_id").HasColumnType("text").IsRequired();
        table.Property<string>("action").HasColumnType("text").IsRequired();
        table.Property<string?>("old_values").HasColumnType("jsonb");
        table.Property<string?>("new_values").HasColumnType("jsonb");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired().HasDefaultValueSql("now()");
        table.HasIndex(new[] { "tenant_id", "entity_name", "entity_id", "created_at" }, "ix_audit_logs_entity");
        table.HasKey("tenant_id", "id").HasName("pk_audit_logs");
    }
}
