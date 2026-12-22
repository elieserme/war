using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SyncDevice(ModelBuilder model)
    {
        var table = model.Entity("sync_device");
        table.ToTable("sync_device");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("user_id").HasColumnType("uuid").IsRequired();
        table.Property<int>("number").HasColumnType("integer").IsRequired();
        table.Property<string>("platform").HasColumnType("character varying(10)").IsRequired();
        table.Property<string?>("name").HasColumnType("character varying(100)");
        table.Property<string?>("app_version").HasColumnType("character varying(30)");
        table.Property<string?>("push_token").HasColumnType("character varying(255)");
        table.Property<int>("pending").HasColumnType("integer").IsRequired().HasDefaultValueSql("0");
        table.Property<DateTimeOffset>("last_seen_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("revoked_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("pushed_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_sync_device");
        table.ToTable(t => t.HasCheckConstraint("ck_sync_device_pending", "(pending >= 0)"));
        table.ToTable(t => t.HasCheckConstraint("ck_sync_device_platform", "(platform in ('ios', 'android', 'windows'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "user_id" }, "ix_sync_device_user_id");
        table.HasIndex(new[] { "user_id" }, "ix_sync_device_user_id1");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_sync_device_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_sync_device_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_sync_device_tenant_company");
    }
}
