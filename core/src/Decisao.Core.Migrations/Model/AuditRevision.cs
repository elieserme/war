using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void AuditRevision(ModelBuilder model)
    {
        var table = model.Entity("audit_revision");
        table.ToTable("audit_revision");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<long>("id").HasColumnType("bigint").IsRequired().UseIdentityAlwaysColumn();
        table.Property<long>("timestamp").HasColumnType("bigint").IsRequired();
        table.Property<Guid?>("user_id").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_audit_revision");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "user_id" }, "ix_audit_revision_user_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_audit_revision_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_audit_revision_tenant_company");
    }
}
