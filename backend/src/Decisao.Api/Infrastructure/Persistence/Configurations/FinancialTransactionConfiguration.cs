// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialTransactionConfiguration : IEntityTypeConfiguration<FinancialTransaction>
{
    public void Configure(EntityTypeBuilder<FinancialTransaction> builder)
    {
        builder.ToTable("financial_transaction", t =>
        {
            t.HasCheckConstraint("ck_financial_transaction_direction", "direction in ('credit', 'debit')");
            t.HasCheckConstraint("ck_financial_transaction_kind", "kind in ( 'settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Direction).HasMaxLength(6);
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.Property(e => e.PrincipalAmount).HasPrecision(15, 2);
        builder.Property(e => e.InterestAmount).HasPrecision(15, 2);
        builder.Property(e => e.FineAmount).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.Kind).HasMaxLength(30);
        builder.Property(e => e.BalanceAfter).HasPrecision(15, 2);
        builder.HasIndex(e => new { e.TenantId, e.AccountId, e.TransactionDate }).IsDescending(false, false, true).HasDatabaseName("ix_financial_transaction_account_id_date");
        builder.HasIndex(e => new { e.TenantId, e.TransactionDate, e.Id }).IsDescending(false, true, true)
            .HasDatabaseName("ix_financial_transaction_date");
        builder.HasIndex(e => new { e.TenantId, e.InstallmentId }).HasDatabaseName("ix_financial_transaction_installment_id");
        builder.HasIndex(e => new { e.TenantId, e.CashSessionId }).HasDatabaseName("ix_financial_transaction_cash_session_id");
        builder.HasIndex(e => new { e.TenantId, e.TransferId }).HasDatabaseName("ix_financial_transaction_transfer_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_transaction_tenant_id");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(e => new { e.TenantId, e.AccountId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_account_id");
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.CategoryId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_category_id");
        builder.HasOne<CostCenter>().WithMany().HasForeignKey(e => new { e.TenantId, e.CostCenterId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_cost_center_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.PartnerId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_partner_id");
        builder.HasOne<FinancialInstallment>().WithMany().HasForeignKey(e => new { e.TenantId, e.InstallmentId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_installment_id");
        builder.HasOne<FinancialTransaction>().WithMany().HasForeignKey(e => new { e.TenantId, e.ReversalOf }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_reversal_of");
        builder.HasOne<CashSession>().WithMany().HasForeignKey(e => new { e.TenantId, e.CashSessionId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transaction_cash_session_id");
    }
}
