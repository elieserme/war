using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PurchaseReceiptItem(ModelBuilder model)
    {
        var table = model.Entity("purchase_receipt_item");
        table.ToTable("purchase_receipt_item");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("receipt_id").HasColumnType("uuid").IsRequired();
        table.Property<short>("position").HasColumnType("smallint").IsRequired();
        table.Property<Guid?>("purchase_order_item_id").HasColumnType("uuid");
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("description").HasColumnType("character varying(255)").IsRequired();
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("returned_quantity").HasColumnType("numeric(15,4)").HasDefaultValue(0m).IsRequired();
        table.Property<decimal?>("weight_kg").HasColumnType("numeric(12,4)");
        table.Property<decimal?>("volume_liters").HasColumnType("numeric(12,4)");
        table.Property<decimal>("unit_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("apportioned_costs").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<bool>("update_sale_price").HasColumnType("boolean").IsRequired();
        table.Property<decimal?>("new_sale_price").HasColumnType("numeric(15,2)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_purchase_receipt_item");
        table.Property<string>("lots").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('[]')");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "receipt_id" }, "ix_purchase_receipt_item_receipt_id");
        table.HasIndex(new[] { "company_uuid", "product_id" }, "ix_purchase_receipt_item_tenant_id_product_id");
        table.HasIndex(new[] { "company_uuid", "purchase_order_item_id" }, "ix_purchase_receipt_item_tenant_id_purchase_order_item_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_purchase_receipt_item_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_purchase_receipt_item_tenant_company");
    }
}
