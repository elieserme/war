// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialCategoryConfiguration : IEntityTypeConfiguration<FinancialCategory>
{
    public void Configure(EntityTypeBuilder<FinancialCategory> builder)
    {
        builder.ToTable("financial_category", t =>
        {
            t.HasCheckConstraint("ck_financial_category_kind", "kind in ('income', 'expense')");
            t.HasCheckConstraint("ck_financial_category_dre_group", "dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(50);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.Property(e => e.DreGroup).HasMaxLength(30);
        builder.HasIndex(e => new { e.TenantId, e.ParentId }).HasDatabaseName("ix_financial_category_parent_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_category_tenant_id");
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.ParentId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_category_parent_id");
    }
}
