using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void InventoryCount(ModelBuilder model)
    {
        var table = model.Entity("inventory_count");
        table.ToTable("inventory_count");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("scope").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid?>("category_id").HasColumnType("uuid");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateTimeOffset?>("started_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("closed_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<bool>("blind").HasDefaultValue(false);
        table.HasKey("company_uuid", "id").HasName("pk_inventory_count");
        table.ToTable(t => t.HasCheckConstraint("ck_inventory_count_scope", "(scope in ('full', 'category', 'selected'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_inventory_count_status", "(status in ('open', 'counting', 'pending_approval', 'closed', 'cancelled'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "category_id" }, "ix_inventory_count_tenant_id_category_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_inventory_count_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_inventory_count_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_inventory_count_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_inventory_count_tenant_company");
    }
}
