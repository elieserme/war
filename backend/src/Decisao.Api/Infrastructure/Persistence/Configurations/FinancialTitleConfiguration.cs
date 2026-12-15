// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class FinancialTitleConfiguration : IEntityTypeConfiguration<FinancialTitle>
{
    public void Configure(EntityTypeBuilder<FinancialTitle> builder)
    {
        builder.ToTable("financial_title", t =>
        {
            t.HasCheckConstraint("ck_financial_title_kind", "kind in ('receivable', 'payable')");
            t.HasCheckConstraint("ck_financial_title_status", "status in ('open', 'partial', 'paid', 'cancelled')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(30);
        builder.Property(e => e.Kind).HasMaxLength(10);
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.Property(e => e.TotalAmount).HasPrecision(15, 2);
        builder.Property(e => e.PaidAmount).HasPrecision(15, 2);
        builder.Property(e => e.Status).HasMaxLength(10);
        builder.Property(e => e.DocumentNumber).HasMaxLength(60);
        builder.Property(e => e.SourceType).HasMaxLength(20);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.Property(e => e.CancelReason).HasMaxLength(1000);
        builder.Property(e => e.Recurrence).HasColumnType("jsonb");
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_financial_title_number");
        builder.HasIndex(e => new { e.TenantId, e.SourceType, e.SourceId }).HasDatabaseName("ix_financial_title_source");
        builder.HasIndex(e => new { e.TenantId, e.PartnerId }).HasDatabaseName("ix_financial_title_partner_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_financial_title_tenant_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.PartnerId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_partner_id");
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.CategoryId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_category_id");
        builder.HasOne<CostCenter>().WithMany().HasForeignKey(e => new { e.TenantId, e.CostCenterId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_cost_center_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_financial_title_store_id");
    }
}
