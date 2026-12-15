// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        builder.ToTable("invoice", t =>
        {
            t.HasCheckConstraint("ck_invoice_amounts", "(amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric)");
            t.HasCheckConstraint("ck_invoice_status", "(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text])");
        });
        builder.HasKey(e => e.Id).HasName("pk_invoice");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Number).UseIdentityAlwaysColumn();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.CompanyName).HasMaxLength(255);
        builder.Property(e => e.Amount).HasPrecision(12, 2);
        builder.Property(e => e.Discount).HasPrecision(12, 2);
        builder.Property(e => e.CreditApplied).HasPrecision(12, 2);
        builder.Property(e => e.Total).HasPrecision(12, 2);
        builder.Property(e => e.Refunded).HasPrecision(12, 2);
        builder.Property(e => e.PaidAmount).HasPrecision(12, 2);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.PaymentMethod).HasMaxLength(30);
        builder.Property(e => e.MpPaymentId).HasMaxLength(50);
        builder.Property(e => e.PendingPaymentId).HasMaxLength(30);
        builder.Property(e => e.Note).HasMaxLength(500);
        builder.HasIndex(e => new { e.CompanyId, e.PeriodStart }, "ix_invoice_company_id").HasDatabaseName("ix_invoice_company_id");
        builder.HasIndex(e => e.MpPaymentId, "ix_invoice_mp_payment_id").HasDatabaseName("ix_invoice_mp_payment_id");
        builder.HasIndex(e => e.PlanId, "ix_invoice_plan_id").HasDatabaseName("ix_invoice_plan_id");
        builder.HasIndex(e => new { e.Status, e.DueAt }, "ix_invoice_status").HasDatabaseName("ix_invoice_status");
        builder.HasIndex(e => e.Number, "uq_invoice_number").IsUnique().HasDatabaseName("uq_invoice_number");
        builder.HasIndex(e => new { e.CompanyId, e.PeriodStart }, "uq_invoice_period").IsUnique().HasFilter("(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])").HasDatabaseName("uq_invoice_period");
        builder.HasOne<Plan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invoice_plan_id");
    }
}
