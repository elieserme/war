// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialTransferConfiguration : IEntityTypeConfiguration<FinancialTransfer>
{
    public void Configure(EntityTypeBuilder<FinancialTransfer> builder)
    {
        builder.ToTable("financial_transfer", t =>
        {
            t.HasCheckConstraint("ck_financial_transfer_accounts", "from_account_id <> to_account_id");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_transfer_tenant_id");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(e => new { e.TenantId, e.FromAccountId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transfer_from_account_id");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(e => new { e.TenantId, e.ToAccountId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_transfer_to_account_id");
    }
}
