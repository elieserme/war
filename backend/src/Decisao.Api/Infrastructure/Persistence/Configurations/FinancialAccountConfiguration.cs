// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialAccountConfiguration : IEntityTypeConfiguration<FinancialAccount>
{
    public void Configure(EntityTypeBuilder<FinancialAccount> builder)
    {
        builder.ToTable("financial_account", t =>
        {
            t.HasCheckConstraint("ck_financial_account_kind", "kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Kind).HasMaxLength(30);
        builder.Property(e => e.BankCode).HasMaxLength(3);
        builder.Property(e => e.BankName).HasMaxLength(255);
        builder.Property(e => e.Agency).HasMaxLength(20);
        builder.Property(e => e.AccountNumber).HasMaxLength(30);
        builder.Property(e => e.PixKey).HasMaxLength(255);
        builder.Property(e => e.OpeningBalance).HasPrecision(15, 2);
        builder.Property(e => e.CurrentBalance).HasPrecision(15, 2);
        builder.Property(e => e.Color).HasMaxLength(7);
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_account_tenant_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_account_store_id");
    }
}
