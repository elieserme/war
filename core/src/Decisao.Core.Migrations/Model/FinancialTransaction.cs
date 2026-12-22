using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialTransaction(ModelBuilder model)
    {
        var table = model.Entity("financial_transaction");
        table.ToTable("financial_transaction");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<Guid>("account_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("direction").HasColumnType("character varying(6)").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<DateOnly>("transaction_date").HasColumnType("date").IsRequired();
        table.Property<string>("description").HasColumnType("character varying(255)").IsRequired();
        table.Property<Guid?>("category_id").HasColumnType("uuid");
        table.Property<Guid?>("cost_center_id").HasColumnType("uuid");
        table.Property<Guid?>("partner_id").HasColumnType("uuid");
        table.Property<Guid?>("installment_id").HasColumnType("uuid");
        table.Property<decimal?>("principal_amount").HasColumnType("numeric(15,2)");
        table.Property<decimal?>("interest_amount").HasColumnType("numeric(15,2)");
        table.Property<decimal?>("fine_amount").HasColumnType("numeric(15,2)");
        table.Property<decimal?>("discount_amount").HasColumnType("numeric(15,2)");
        table.Property<Guid?>("transfer_id").HasColumnType("uuid");
        table.Property<Guid?>("cash_session_id").HasColumnType("uuid");
        table.Property<string>("kind").HasColumnType("character varying(30)").IsRequired();
        table.Property<Guid?>("reversal_of").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("reversed_at").HasColumnType("timestamp with time zone");
        table.Property<bool>("reconciled").HasColumnType("boolean").IsRequired();
        table.Property<decimal>("balance_after").HasColumnType("numeric(15,2)").IsRequired();
        table.HasKey("company_uuid", "id").HasName("pk_financial_transaction");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_transaction_direction", "(direction in ('credit', 'debit'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_financial_transaction_kind", "(kind in ( 'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "account_id", "transaction_date" }, "ix_financial_transaction_account_id_date").IsDescending(false, false, true);
        table.HasIndex(new[] { "company_uuid", "cash_session_id" }, "ix_financial_transaction_cash_session_id");
        table.HasIndex(new[] { "company_uuid", "installment_id" }, "ix_financial_transaction_installment_id");
        table.HasIndex(new[] { "company_uuid", "category_id" }, "ix_financial_transaction_tenant_id_category_id");
        table.HasIndex(new[] { "company_uuid", "cost_center_id" }, "ix_financial_transaction_tenant_id_cost_center_id");
        table.HasIndex(new[] { "company_uuid", "partner_id" }, "ix_financial_transaction_tenant_id_partner_id");
        table.HasIndex(new[] { "company_uuid", "reversal_of" }, "ix_financial_transaction_tenant_id_reversal_of");
        table.HasIndex(new[] { "company_uuid", "transfer_id" }, "ix_financial_transaction_transfer_id");
        table.HasIndex(new[] { "company_uuid", "transaction_date", "id" }, "ix_financial_transaction_date").IsDescending(false, true, true);
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_transaction_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_transaction_tenant_company");
    }
}
