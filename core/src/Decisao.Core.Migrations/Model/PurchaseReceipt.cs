using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PurchaseReceipt(ModelBuilder model)
    {
        var table = model.Entity("purchase_receipt");
        table.ToTable("purchase_receipt");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(30)").IsRequired();
        table.Property<Guid?>("purchase_order_id").HasColumnType("uuid");
        table.Property<Guid>("supplier_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("invoice_number").HasColumnType("character varying(20)");
        table.Property<string?>("invoice_series").HasColumnType("character varying(5)");
        table.Property<string?>("invoice_key").HasColumnType("character varying(44)");
        table.Property<DateOnly?>("invoice_date").HasColumnType("date");
        table.Property<DateTimeOffset?>("received_at").HasColumnType("timestamp with time zone");
        table.Property<decimal>("subtotal").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("freight_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("other_costs").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<bool>("generate_payable").HasColumnType("boolean").IsRequired();
        table.Property<Guid?>("payment_term_id").HasColumnType("uuid");
        table.Property<Guid?>("financial_category_id").HasColumnType("uuid");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_purchase_receipt");
        table.ToTable(t => t.HasCheckConstraint("ck_purchase_receipt_status", "(status in ('draft', 'confirmed', 'partially_returned', 'returned', 'cancelled'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "purchase_order_id" }, "ix_purchase_receipt_purchase_order_id");
        table.HasIndex(new[] { "company_uuid", "financial_category_id" }, "ix_purchase_receipt_tenant_id_financial_category_id");
        table.HasIndex(new[] { "company_uuid", "payment_term_id" }, "ix_purchase_receipt_tenant_id_payment_term_id");
        table.HasIndex(new[] { "company_uuid", "supplier_id" }, "ix_purchase_receipt_tenant_id_supplier_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_purchase_receipt_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "invoice_key" }, "uq_purchase_receipt_invoice_key").IsUnique().HasFilter("invoice_key is not null and status <> 'cancelled' AND deleted_at IS NULL");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_purchase_receipt_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_purchase_receipt_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_purchase_receipt_tenant_company");
    }
}
