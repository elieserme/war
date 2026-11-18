// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class InvoiceRefundConfiguration : IEntityTypeConfiguration<InvoiceRefund>
{
    public void Configure(EntityTypeBuilder<InvoiceRefund> builder)
    {
        builder.ToTable("invoice_refund", t =>
        {
            t.HasCheckConstraint("ck_invoice_refund_amount", "amount > (0)::numeric");
        });
        builder.HasKey(e => e.Id).HasName("pk_invoice_refund");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(12, 2);
        builder.Property(e => e.Reason).HasMaxLength(500);
        builder.Property(e => e.MpRefundId).HasMaxLength(50);
        builder.HasIndex(e => e.AccountId, "ix_invoice_refund_account_id").HasDatabaseName("ix_invoice_refund_account_id");
        builder.HasIndex(e => e.InvoiceId, "ix_invoice_refund_invoice_id").HasDatabaseName("ix_invoice_refund_invoice_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invoice_refund_account_id");
        builder.HasOne<Invoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_invoice_refund_invoice_id");
    }
}
