using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void PaymentMethod(ModelBuilder model)
    {
        var table = model.Entity("payment_method");
        table.ToTable("payment_method");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(30)").IsRequired();
        table.Property<Guid?>("financial_account_id").HasColumnType("uuid");
        table.Property<decimal>("fee_percent").HasColumnType("numeric(7,4)").IsRequired();
        table.Property<int>("days_to_settle").HasColumnType("integer").IsRequired();
        table.Property<short>("max_installments").HasColumnType("smallint").IsRequired();
        table.Property<bool>("generates_receivable").HasColumnType("boolean").IsRequired();
        table.Property<bool>("allows_change").HasColumnType("boolean").IsRequired();
        table.Property<bool>("available_in_pos").HasColumnType("boolean").IsRequired();
        table.Property<int>("sort_order").HasColumnType("integer").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_payment_method");
        table.ToTable(t => t.HasCheckConstraint("ck_payment_method_kind", "(kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "financial_account_id" }, "ix_payment_method_tenant_id_financial_account_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_payment_method_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_payment_method_tenant_company");
    }
}
