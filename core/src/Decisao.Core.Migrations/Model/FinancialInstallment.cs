using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialInstallment(ModelBuilder model)
    {
        var table = model.Entity("financial_installment");
        table.ToTable("financial_installment");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("title_id").HasColumnType("uuid").IsRequired();
        table.Property<short>("installment_number").HasColumnType("smallint").IsRequired();
        table.Property<short>("installments_count").HasColumnType("smallint").IsRequired();
        table.Property<DateOnly>("due_date").HasColumnType("date").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("paid_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("credited_amount").HasColumnType("numeric(15,2)").HasDefaultValue(0m).IsRequired();
        table.Property<decimal>("interest_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("fine_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("discount_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("fee_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(10)").IsRequired();
        table.Property<Guid?>("payment_method_id").HasColumnType("uuid");
        table.Property<DateOnly?>("paid_at").HasColumnType("date");
        table.Property<string?>("bar_code").HasColumnType("character varying(100)");
        table.Property<string?>("pix_copy_paste").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_financial_installment");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_installment_status", "(status in ('open', 'partial', 'paid', 'credited', 'cancelled'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "status", "due_date" }, "ix_financial_installment_status_due_date");
        table.HasIndex(new[] { "company_uuid", "payment_method_id" }, "ix_financial_installment_tenant_id_payment_method_id");
        table.HasIndex(new[] { "company_uuid", "title_id" }, "ix_financial_installment_title_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_installment_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_installment_tenant_company");
    }
}
