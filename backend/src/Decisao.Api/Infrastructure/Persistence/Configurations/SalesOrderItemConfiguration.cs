// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SalesOrderItemConfiguration : IEntityTypeConfiguration<SalesOrderItem>
{
    public void Configure(EntityTypeBuilder<SalesOrderItem> builder)
    {
        builder.ToTable("sales_order_item");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Lots).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.Property(e => e.UnitCode).HasMaxLength(10);
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.Property(e => e.UnitPrice).HasPrecision(15, 2);
        builder.Property(e => e.DiscountPercent).HasPrecision(7, 4);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.ApportionedDiscount).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.UnitCost).HasPrecision(15, 4);
        builder.Property(e => e.CommissionPercent).HasPrecision(7, 4);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.HasIndex(e => new { e.TenantId, e.SalesOrderId }).HasDatabaseName("ix_sales_order_item_sales_order_id");
        builder.HasIndex(e => new { e.TenantId, e.ProductId }).HasDatabaseName("ix_sales_order_item_product_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_item_tenant_id");
        builder.HasOne<SalesOrder>().WithMany(p => p.Items).HasForeignKey(e => new { e.TenantId, e.SalesOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_item_sales_order_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_item_product_id");
    }
}
