// Mirrors api/db/migrations/20261212240000_partners.sql (tables of the platform: no tenant_id)

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PlatformPartnerConfiguration : IEntityTypeConfiguration<PlatformPartner>
{
    public void Configure(EntityTypeBuilder<PlatformPartner> builder)
    {
        builder.ToTable("platform_partner", t =>
        {
            t.HasCheckConstraint("ck_platform_partner_kind", "kind in ('consultant', 'accountant', 'other')");
            t.HasCheckConstraint("ck_platform_partner_status", "status in ('active', 'inactive')");
            t.HasCheckConstraint("ck_platform_partner_commission_percent", "commission_percent >= 0 and commission_percent <= 100");
            t.HasCheckConstraint("ck_platform_partner_commission_months", "commission_months is null or commission_months > 0");
        });
        builder.HasKey(e => e.Id).HasName("pk_platform_partner");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(20).HasDefaultValue("other");
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Document).HasMaxLength(14);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(20);
        builder.Property(e => e.ReferralCode).HasMaxLength(30);
        builder.Property(e => e.CommissionPercent).HasPrecision(5, 2).HasDefaultValue(0m);
        builder.Property(e => e.PixKey).HasMaxLength(255);
        builder.Property(e => e.Status).HasMaxLength(20).HasDefaultValue("active");
        builder.Property(e => e.Notes).HasMaxLength(2000);
        builder.HasIndex(e => e.ReferralCode).IsUnique().HasDatabaseName("uq_platform_partner_referral_code");
    }
}

public sealed class PartnerPayoutConfiguration : IEntityTypeConfiguration<PartnerPayout>
{
    public void Configure(EntityTypeBuilder<PartnerPayout> builder)
    {
        builder.ToTable("partner_payout", t => t.HasCheckConstraint("ck_partner_payout_amount", "amount > 0"));
        builder.HasKey(e => e.Id).HasName("pk_partner_payout");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(12, 2);
        builder.Property(e => e.Method).HasMaxLength(30);
        builder.Property(e => e.Reference).HasMaxLength(255);
        builder.HasIndex(e => e.PartnerId).HasDatabaseName("ix_partner_payout_partner_id");
        builder.HasIndex(e => e.AccountId).HasDatabaseName("ix_partner_payout_account_id");
        builder.HasOne<PlatformPartner>().WithMany().HasForeignKey(e => e.PartnerId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_payout_partner_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_payout_account_id");
    }
}

public sealed class PartnerCommissionConfiguration : IEntityTypeConfiguration<PartnerCommission>
{
    public void Configure(EntityTypeBuilder<PartnerCommission> builder)
    {
        builder.ToTable("partner_commission", t => t.HasCheckConstraint("ck_partner_commission_amount", "amount <> 0"));
        builder.HasKey(e => e.Id).HasName("pk_partner_commission");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.CompanyName).HasMaxLength(255);
        builder.Property(e => e.Base).HasPrecision(12, 2);
        builder.Property(e => e.Percent).HasPrecision(5, 2);
        builder.Property(e => e.Amount).HasPrecision(12, 2);
        builder.HasIndex(e => new { e.PartnerId, e.PayoutId }).HasDatabaseName("ix_partner_commission_partner_id");
        builder.HasIndex(e => e.InvoiceId, "ix_partner_commission_invoice_id").HasDatabaseName("ix_partner_commission_invoice_id");
        // One commission per paid invoice
        builder.HasIndex(e => e.InvoiceId, "uq_partner_commission_invoice").IsUnique().HasFilter("amount > 0").HasDatabaseName("uq_partner_commission_invoice");
        builder.HasIndex(e => e.PayoutId).HasDatabaseName("ix_partner_commission_payout_id");
        builder.HasOne<PlatformPartner>().WithMany().HasForeignKey(e => e.PartnerId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_partner_id");
        builder.HasOne<Invoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_invoice_id");
        builder.HasOne<PartnerPayout>().WithMany().HasForeignKey(e => e.PayoutId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_partner_commission_payout_id");
    }
}
