// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class InventoryCountItemConfiguration : IEntityTypeConfiguration<InventoryCountItem>
{
    public void Configure(EntityTypeBuilder<InventoryCountItem> builder)
    {
        builder.ToTable("inventory_count_item");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.ExpectedQuantity).HasPrecision(15, 4);
        builder.Property(e => e.CountedQuantity).HasPrecision(15, 4);
        builder.HasIndex(e => new { e.TenantId, e.InventoryCountId, e.ProductId }).IsUnique().HasDatabaseName("uq_inventory_count_item_count_product");
        builder.HasIndex(e => new { e.TenantId, e.InventoryCountId }).HasDatabaseName("ix_inventory_count_item_inventory_count_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_inventory_count_item_tenant_id");
        builder.HasOne<InventoryCount>().WithMany(p => p.Items).HasForeignKey(e => new { e.TenantId, e.InventoryCountId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_inventory_count_item_inventory_count_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_inventory_count_item_product_id");
    }
}
