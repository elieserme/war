// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialInstallmentConfiguration : IEntityTypeConfiguration<FinancialInstallment>
{
    public void Configure(EntityTypeBuilder<FinancialInstallment> builder)
    {
        builder.ToTable("financial_installment", t =>
        {
            t.HasCheckConstraint("ck_financial_installment_status", "status in ('open', 'partial', 'paid', 'cancelled')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.PaidAmount).HasPrecision(15, 2);
        builder.Property(e => e.InterestAmount).HasPrecision(15, 2);
        builder.Property(e => e.FineAmount).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.FeeAmount).HasPrecision(15, 2);
        builder.Property(e => e.Status).HasMaxLength(10);
        builder.Property(e => e.BarCode).HasMaxLength(100);
        builder.Property(e => e.PixCopyPaste).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.TitleId }).HasDatabaseName("ix_financial_installment_title_id");
        builder.HasIndex(e => new { e.TenantId, e.Status, e.DueDate }).HasDatabaseName("ix_financial_installment_status_due_date");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_installment_tenant_id");
        builder.HasOne<FinancialTitle>().WithMany(p => p.Installments).HasForeignKey(e => new { e.TenantId, e.TitleId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_installment_title_id");
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentMethodId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_installment_payment_method_id");
    }
}
