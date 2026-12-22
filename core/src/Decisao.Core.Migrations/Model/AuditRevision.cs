using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void AuditRevision(ModelBuilder model)
    {
        var table = model.Entity("audit_revision");
        table.ToTable("audit_revision");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired();
        table.Property<long>("id").HasColumnType("bigint").IsRequired().UseIdentityAlwaysColumn();
        table.Property<long>("timestamp").HasColumnType("bigint").IsRequired();
        table.Property<Guid?>("user_id").HasColumnType("uuid");
        table.HasKey("tenant_id", "id").HasName("pk_audit_revision");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "tenant_id", "user_id" }, "ix_audit_revision_user_id");
    }
}
