// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    public void Configure(EntityTypeBuilder<ProductCategory> builder)
    {
        builder.ToTable("product_category");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Slug).HasMaxLength(255);
        builder.Property(e => e.Description).HasMaxLength(5000);
        builder.Property(e => e.ImagePath).HasMaxLength(500);
        builder.HasIndex(e => new { e.TenantId, e.Slug }).IsUnique().HasDatabaseName("uq_product_category_slug");
        builder.HasIndex(e => new { e.TenantId, e.ParentId }).HasDatabaseName("ix_product_category_parent_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_category_tenant_id");
        builder.HasOne<ProductCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.ParentId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_category_parent_id");
    }
}
