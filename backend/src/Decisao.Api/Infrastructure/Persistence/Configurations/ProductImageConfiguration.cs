// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ProductImageConfiguration : IEntityTypeConfiguration<ProductImage>
{
    public void Configure(EntityTypeBuilder<ProductImage> builder)
    {
        builder.ToTable("product_image");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Path).HasMaxLength(500);
        builder.Property(e => e.AltText).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.ProductId }).HasDatabaseName("ix_product_image_product_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_image_tenant_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_image_product_id");
    }
}
