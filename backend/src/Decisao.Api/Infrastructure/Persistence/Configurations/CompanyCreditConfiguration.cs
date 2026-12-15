// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class CompanyCreditConfiguration : IEntityTypeConfiguration<CompanyCredit>
{
    public void Configure(EntityTypeBuilder<CompanyCredit> builder)
    {
        builder.ToTable("company_credit", t =>
        {
            t.HasCheckConstraint("ck_company_credit_amount", "amount <> (0)::numeric");
        });
        builder.HasKey(e => e.Id).HasName("pk_company_credit");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.Amount).HasPrecision(12, 2);
        builder.Property(e => e.Reason).HasMaxLength(500);
        builder.HasIndex(e => e.AccountId, "ix_company_credit_account_id").HasDatabaseName("ix_company_credit_account_id");
        builder.HasIndex(e => e.CompanyId, "ix_company_credit_company_id").HasDatabaseName("ix_company_credit_company_id");
        builder.HasIndex(e => e.InvoiceId, "ix_company_credit_invoice_id").HasDatabaseName("ix_company_credit_invoice_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_company_credit_account_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_company_credit_company_id");
        builder.HasOne<Invoice>().WithMany().HasForeignKey(e => e.InvoiceId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_company_credit_invoice_id");
    }
}
