using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void SalesOrderPayment(ModelBuilder model)
    {
        var table = model.Entity("sales_order_payment");
        table.ToTable("sales_order_payment");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("sales_order_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("payment_method_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<short>("installments").HasColumnType("smallint").IsRequired();
        table.Property<decimal?>("received_amount").HasColumnType("numeric(15,2)");
        table.Property<string?>("authorization_code").HasColumnType("character varying(60)");
        table.Property<string?>("card_brand").HasColumnType("character varying(30)");
        table.Property<string?>("pix_txid").HasColumnType("character varying(100)");
        table.Property<DateOnly?>("first_due_date").HasColumnType("date");
        table.Property<string?>("notes").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_sales_order_payment");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "sales_order_id" }, "ix_sales_order_payment_sales_order_id");
        table.HasIndex(new[] { "company_uuid", "payment_method_id" }, "ix_sales_order_payment_tenant_id_payment_method_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_sales_order_payment_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_sales_order_payment_tenant_company");
    }
}
