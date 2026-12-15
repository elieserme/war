// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class CashSessionConfiguration : IEntityTypeConfiguration<CashSession>
{
    public void Configure(EntityTypeBuilder<CashSession> builder)
    {
        builder.ToTable("cash_session", t =>
        {
            t.HasCheckConstraint("ck_cash_session_status", "status in ('open', 'closed')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Status).HasMaxLength(10);
        builder.Property(e => e.OpeningAmount).HasPrecision(15, 2);
        builder.Property(e => e.ClosingAmountDeclared).HasPrecision(15, 2);
        builder.Property(e => e.ClosingAmountExpected).HasPrecision(15, 2);
        builder.Property(e => e.Difference).HasPrecision(15, 2);
        builder.Property(e => e.ClosingSummary).HasColumnType("jsonb");
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.Property(e => e.LateCash).HasPrecision(15, 2).HasDefaultValue(0m);
        builder.HasIndex(e => new { e.TenantId, e.OperatorId, e.Status }).HasDatabaseName("ix_cash_session_operator_id_status");
        builder.HasIndex(e => new { e.TenantId, e.UpdatedAt, e.Id }).HasDatabaseName("ix_cash_session_sync");
        builder.HasIndex(e => new { e.TenantId, e.OperatorId, e.StoreId }).IsUnique().HasFilter("status = 'open'").HasDatabaseName("uq_cash_session_open");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_cash_session_tenant_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_cash_session_store_id");
        builder.HasOne<FinancialAccount>().WithMany().HasForeignKey(e => new { e.TenantId, e.FinancialAccountId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_cash_session_financial_account_id");
    }
}
