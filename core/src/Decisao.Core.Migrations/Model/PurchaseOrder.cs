using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PurchaseOrder(ModelBuilder model)
    {
        var table = model.Entity("purchase_order");
        table.ToTable("purchase_order");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(30)").IsRequired();
        table.Property<Guid>("supplier_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateOnly>("issue_date").HasColumnType("date").IsRequired();
        table.Property<DateOnly?>("expected_date").HasColumnType("date");
        table.Property<Guid?>("payment_term_id").HasColumnType("uuid");
        table.Property<decimal>("subtotal").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("freight_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("other_costs").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<string?>("internal_notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("sent_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("cancelled_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("cancel_reason").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_purchase_order");
        table.ToTable(t => t.HasCheckConstraint("ck_purchase_order_status", "(status in ('draft', 'sent', 'partially_received', 'received', 'cancelled'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "supplier_id" }, "ix_purchase_order_supplier_id");
        table.HasIndex(new[] { "company_uuid", "payment_term_id" }, "ix_purchase_order_tenant_id_payment_term_id");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_purchase_order_tenant_id_store_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_purchase_order_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_purchase_order_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_purchase_order_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_purchase_order_tenant_company");
    }
}
