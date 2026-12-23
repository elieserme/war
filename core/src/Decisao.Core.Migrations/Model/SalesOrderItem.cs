using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SalesOrderItem(ModelBuilder model)
    {
        var table = model.Entity("sales_order_item");
        table.ToTable("sales_order_item");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("sales_order_id").HasColumnType("uuid").IsRequired();
        table.Property<short>("line").HasColumnType("smallint").IsRequired();
        table.Property<Guid>("product_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("description").HasColumnType("character varying(255)").IsRequired();
        table.Property<string?>("unit_code").HasColumnType("character varying(10)");
        table.Property<decimal>("quantity").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("unit_price").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_percent").HasColumnType("numeric(7,4)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("apportioned_discount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("unit_cost").HasColumnType("numeric(15,4)").IsRequired();
        table.Property<decimal>("commission_percent").HasColumnType("numeric(7,4)").IsRequired();
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<decimal>("returned_quantity").HasColumnType("numeric(15,4)").HasDefaultValue(0m);
        table.HasKey("company_uuid", "id").HasName("pk_sales_order_item");
        table.Property<string>("lots").HasColumnType("jsonb").IsRequired().HasDefaultValueSql("('[]')");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "product_id" }, "ix_sales_order_item_product_id");
        table.HasIndex(new[] { "company_uuid", "sales_order_id" }, "ix_sales_order_item_sales_order_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_sales_order_item_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_sales_order_item_tenant_company");
    }
}
