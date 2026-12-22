using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void InvoiceRefund(ModelBuilder model)
    {
        var table = model.Entity("invoice_refund");
        table.ToTable("invoice_refund");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("invoice_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<string>("reason").HasColumnType("character varying(500)").IsRequired();
        table.Property<string?>("mp_refund_id").HasColumnType("character varying(50)");
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_invoice_refund");
        table.ToTable(t => t.HasCheckConstraint("ck_invoice_refund_amount", "(amount > (0)::numeric)"));
        table.HasIndex(new[] { "account_id" }, "ix_invoice_refund_account_id");
        table.HasIndex(new[] { "invoice_id" }, "ix_invoice_refund_invoice_id");
        table.HasIndex(new[] { "company_uuid", "invoice_id" }, "ix_invoice_refund_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_invoice_refund_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_invoice_refund_tenant_company");
    }
}
