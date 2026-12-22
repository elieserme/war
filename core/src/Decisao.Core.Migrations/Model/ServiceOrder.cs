using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void ServiceOrder(ModelBuilder model)
    {
        var table = model.Entity("service_order");
        table.ToTable("service_order");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(30)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<string>("priority").HasColumnType("character varying(10)").IsRequired();
        table.Property<Guid>("customer_id").HasColumnType("uuid").IsRequired();
        table.Property<string?>("contact_name").HasColumnType("character varying(255)");
        table.Property<string?>("contact_phone").HasColumnType("character varying(20)");
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("warehouse_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid?>("technician_id").HasColumnType("uuid");
        table.Property<Guid?>("attendant_id").HasColumnType("uuid");
        table.Property<string>("service_location").HasColumnType("character varying(10)").IsRequired();
        table.Property<string?>("service_address").HasColumnType("jsonb");
        table.Property<DateTimeOffset>("opened_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("promised_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("started_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("completed_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("delivered_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("cancelled_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("cancel_reason").HasColumnType("character varying(1000)");
        table.Property<string>("reported_issue").HasColumnType("character varying(5000)").IsRequired();
        table.Property<string?>("diagnosis").HasColumnType("character varying(5000)");
        table.Property<string?>("solution").HasColumnType("character varying(5000)");
        table.Property<string?>("internal_notes").HasColumnType("character varying(5000)");
        table.Property<string?>("customer_notes").HasColumnType("character varying(5000)");
        table.Property<string?>("approval_status").HasColumnType("character varying(10)");
        table.Property<DateTimeOffset?>("approved_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("approved_by_name").HasColumnType("character varying(255)");
        table.Property<string?>("approval_channel").HasColumnType("character varying(20)");
        table.Property<int>("warranty_days").HasColumnType("integer").IsRequired();
        table.Property<DateOnly?>("warranty_until").HasColumnType("date");
        table.Property<decimal>("subtotal_products").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("subtotal_services").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("other_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("paid_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<bool>("stock_reserved").HasColumnType("boolean").IsRequired();
        table.Property<string?>("customer_signature_path").HasColumnType("character varying(255)");
        table.Property<string?>("technician_signature_path").HasColumnType("character varying(255)");
        table.Property<Guid?>("sales_order_id").HasColumnType("uuid");
        table.Property<Guid?>("payment_term_id").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_service_order");
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_approval_status", "(approval_status in ('pending', 'approved', 'rejected'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_priority", "(priority in ('low', 'normal', 'high', 'urgent'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_service_location", "(service_location in ('in_store', 'on_site', 'remote'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_service_order_status", "(status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled'))"));
        table.Property<DateTimeOffset?>("offline_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "customer_id" }, "ix_service_order_customer_id");
        table.HasIndex(new[] { "company_uuid", "status" }, "ix_service_order_status");
        table.HasIndex(new[] { "company_uuid", "technician_id", "status" }, "ix_service_order_technician_id_status");
        table.HasIndex(new[] { "company_uuid", "payment_term_id" }, "ix_service_order_tenant_id_payment_term_id");
        table.HasIndex(new[] { "company_uuid", "sales_order_id" }, "ix_service_order_tenant_id_sales_order_id");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_service_order_tenant_id_store_id");
        table.HasIndex(new[] { "company_uuid", "warehouse_id" }, "ix_service_order_tenant_id_warehouse_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_service_order_number").IsUnique();
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_service_order_sync");
        table.HasIndex(new[] { "company_uuid", "attendant_id" }, "ix_service_order_attendant_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_service_order_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_service_order_tenant_company");
    }
}
