// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderItemConfiguration : IEntityTypeConfiguration<ServiceOrderItem>
{
    public void Configure(EntityTypeBuilder<ServiceOrderItem> builder)
    {
        builder.ToTable("service_order_item", t =>
        {
            t.HasCheckConstraint("ck_service_order_item_kind", "kind in ('product', 'service')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Lots).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.Kind).HasMaxLength(10);
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.Property(e => e.ServiceCode).HasMaxLength(10);
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.Property(e => e.UnitPrice).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.UnitCost).HasPrecision(15, 4);
        builder.HasIndex(e => new { e.TenantId, e.ServiceOrderId }).HasDatabaseName("ix_service_order_item_service_order_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_item_tenant_id");
        builder.HasOne<ServiceOrder>().WithMany(p => p.Items).HasForeignKey(e => new { e.TenantId, e.ServiceOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_item_service_order_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_item_product_id");
    }
}
