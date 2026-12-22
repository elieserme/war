using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void InventoryCountItem(ModelBuilder model)
    {
        var table = model.Entity("inventory_count_item");
        table.ToTable("inventory_count_item");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("inventory_count_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal?>("expected_quantity").HasColumnType("numeric(15,4)");
        table.Property<decimal?>("counted_quantity").HasColumnType("numeric(15,4)");
        table.Property<Guid?>("counted_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("counted_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_inventory_count_item");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "inventory_count_id" }, "ix_inventory_count_item_inventory_count_id");
        table.HasIndex(new[] { "company_uuid", "product_id" }, "ix_inventory_count_item_tenant_id_product_id");
        table.HasIndex(new[] { "company_uuid", "inventory_count_id", "product_id" }, "uq_inventory_count_item_count_product").IsUnique().HasFilter("deleted_at IS NULL");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_inventory_count_item_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_inventory_count_item_tenant_company");
    }
}
