// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PartnerConfiguration : IEntityTypeConfiguration<Partner>
{
    public void Configure(EntityTypeBuilder<Partner> builder)
    {
        builder.ToTable("partner", t =>
        {
            t.HasCheckConstraint("ck_partner_person_type", "person_type in ('individual', 'company')");
            t.HasCheckConstraint("ck_partner_ie_indicator", "ie_indicator in ('contributor', 'exempt', 'non_contributor')");
            t.HasCheckConstraint("ck_partner_customer_or_supplier", "is_customer or is_supplier");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(50);
        builder.Property(e => e.PersonType).HasMaxLength(20);
        builder.Property(e => e.Document).HasMaxLength(14);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.TradeName).HasMaxLength(255);
        builder.Property(e => e.StateRegistration).HasMaxLength(30);
        builder.Property(e => e.IeIndicator).HasMaxLength(20);
        builder.Property(e => e.MunicipalRegistration).HasMaxLength(30);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(20);
        builder.Property(e => e.Mobile).HasMaxLength(20);
        builder.Property(e => e.Whatsapp).HasMaxLength(20);
        builder.Property(e => e.CreditLimit).HasPrecision(15, 2);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.HasIndex(e => new { e.TenantId, e.UpdatedAt, e.Id }).HasDatabaseName("ix_partner_sync");
        builder.HasIndex(e => new { e.TenantId, e.Document }).IsUnique().HasDatabaseName("uq_partner_document");
        builder.HasIndex(e => new { e.TenantId, e.Name }).HasDatabaseName("ix_partner_name");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_tenant_id");
        builder.HasOne<PaymentTerm>().WithMany().HasForeignKey(e => new { e.TenantId, e.DefaultPaymentTermId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_default_payment_term_id");
    }
}
