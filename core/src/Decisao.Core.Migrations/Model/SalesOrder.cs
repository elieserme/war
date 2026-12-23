using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SalesOrder(ModelBuilder model)
    {
        var table = model.Entity("sales_order");
        table.ToTable("sales_order");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(30)").IsRequired();
        table.Property<string>("channel").HasColumnType("character varying(10)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid?>("customer_id").HasColumnType("uuid");
        table.Property<string?>("customer_name").HasColumnType("character varying(255)");
        table.Property<string?>("customer_document").HasColumnType("character varying(14)");
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid?>("seller_id").HasColumnType("uuid");
        table.Property<Guid?>("cash_session_id").HasColumnType("uuid");
        table.Property<Guid?>("service_order_id").HasColumnType("uuid");
        table.Property<DateOnly>("issue_date").HasColumnType("date").IsRequired();
        table.Property<DateOnly?>("valid_until").HasColumnType("date");
        table.Property<DateOnly?>("delivery_date").HasColumnType("date");
        table.Property<Guid?>("payment_term_id").HasColumnType("uuid");
        table.Property<decimal>("subtotal").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_percent").HasColumnType("numeric(7,4)").IsRequired();
        table.Property<decimal>("general_discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("freight_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("other_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total_cost").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("paid_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("change_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<string?>("shipping_address").HasColumnType("jsonb");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<string?>("internal_notes").HasColumnType("character varying(5000)");
        table.Property<Guid?>("approved_discount_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("confirmed_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("completed_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("cancelled_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("cancel_reason").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.Property<decimal>("returned_amount").HasColumnType("numeric(15,2)").HasDefaultValue(0m);
        table.HasKey("company_uuid", "id").HasName("pk_sales_order");
        table.ToTable(t => t.HasCheckConstraint("ck_sales_order_status", "(status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired'))"));
        table.Property<bool>("late_entry").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.Property<DateTimeOffset?>("offline_at").HasColumnType("timestamp with time zone");
        table.Property<bool>("stock_review").HasColumnType("boolean").IsRequired().HasDefaultValueSql("FALSE");
        table.ToTable(t => t.HasCheckConstraint("ck_sales_order_channel", "(channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field', 'desktop'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "cash_session_id" }, "ix_sales_order_cash_session_id");
        table.HasIndex(new[] { "company_uuid", "customer_id" }, "ix_sales_order_customer_id");
        table.HasIndex(new[] { "company_uuid", "issue_date" }, "ix_sales_order_issue_date").IsDescending(false, true);
        table.HasIndex(new[] { "company_uuid", "seller_id" }, "ix_sales_order_seller_id");
        table.HasIndex(new[] { "company_uuid", "status" }, "ix_sales_order_status");
        table.HasIndex(new[] { "company_uuid", "payment_term_id" }, "ix_sales_order_tenant_id_payment_term_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_sales_order_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_sales_order_number").IsUnique();
        table.HasIndex(new[] { "company_uuid", "completed_at" }, "ix_sales_order_completed_at").HasFilter("status = 'completed'");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_sales_order_stock_review").HasFilter("stock_review");
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_sales_order_sync");
        table.HasIndex(new[] { "company_uuid", "valid_until" }, "ix_sales_order_quote_valid_until").HasFilter("status = 'quote'");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_sales_order_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_sales_order_tenant_company");
    }
}
