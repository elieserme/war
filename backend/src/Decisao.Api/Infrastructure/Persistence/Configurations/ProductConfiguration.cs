// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ToTable("product", t =>
        {
            t.HasCheckConstraint("ck_product_kind", "kind in ('product', 'service')");
            t.HasCheckConstraint("ck_product_tracking", "tracking in ('none', 'serial', 'lot')");
            t.HasCheckConstraint("ck_product_origin", "origin between 0 and 8");
            t.HasCheckConstraint("ck_product_warranty_days", "warranty_days >= 0");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.Property(e => e.Tracking).HasMaxLength(10).HasDefaultValue("none");
        builder.Property(e => e.Sku).HasMaxLength(60);
        builder.Property(e => e.Barcode).HasMaxLength(14);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Description).HasMaxLength(5000);
        builder.Property(e => e.ImagePath).HasMaxLength(500);
        builder.Property(e => e.CostPrice).HasPrecision(15, 4);
        builder.Property(e => e.AverageCost).HasPrecision(15, 4);
        builder.Property(e => e.SalePrice).HasPrecision(15, 2);
        builder.Property(e => e.PromoPrice).HasPrecision(15, 2);
        builder.Property(e => e.MarkupPercent).HasPrecision(7, 4);
        builder.Property(e => e.MinStock).HasPrecision(15, 4);
        builder.Property(e => e.MaxStock).HasPrecision(15, 4);
        builder.Property(e => e.WeightKg).HasPrecision(15, 4);
        builder.Property(e => e.WidthCm).HasPrecision(10, 2);
        builder.Property(e => e.HeightCm).HasPrecision(10, 2);
        builder.Property(e => e.DepthCm).HasPrecision(10, 2);
        builder.Property(e => e.Location).HasMaxLength(100);
        builder.Property(e => e.Ncm).HasMaxLength(8);
        builder.Property(e => e.Cest).HasMaxLength(7);
        builder.Property(e => e.CfopDefault).HasMaxLength(4);
        builder.Property(e => e.CstCsosn).HasMaxLength(4);
        builder.Property(e => e.ServiceCode).HasMaxLength(10);
        builder.HasIndex(e => new { e.TenantId, e.UpdatedAt, e.Id }).HasDatabaseName("ix_product_sync");
        builder.HasIndex(e => new { e.TenantId, e.Sku }).IsUnique().HasDatabaseName("uq_product_sku");
        builder.HasIndex(e => new { e.TenantId, e.Barcode }).IsUnique().HasDatabaseName("uq_product_barcode");
        builder.HasIndex(e => new { e.TenantId, e.Name }).HasDatabaseName("ix_product_name");
        builder.HasIndex(e => new { e.TenantId, e.CategoryId }).HasDatabaseName("ix_product_category_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_product_tenant_id");
        builder.HasOne<ProductCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.CategoryId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_category_id");
        builder.HasOne<Brand>().WithMany().HasForeignKey(e => new { e.TenantId, e.BrandId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_brand_id");
        builder.HasOne<Unit>().WithMany().HasForeignKey(e => new { e.TenantId, e.UnitId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_product_unit_id");
    }
}
