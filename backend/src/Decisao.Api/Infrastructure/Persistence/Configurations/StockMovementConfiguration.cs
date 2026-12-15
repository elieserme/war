// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movement", t =>
        {
            t.HasCheckConstraint("ck_stock_movement_direction", "direction in ('in', 'out')");
            t.HasCheckConstraint("ck_stock_movement_reason", "reason in ( 'initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Direction).HasMaxLength(3);
        builder.Property(e => e.Reason).HasMaxLength(30);
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.Property(e => e.UnitCost).HasPrecision(15, 4);
        builder.Property(e => e.TotalCost).HasPrecision(15, 2);
        builder.Property(e => e.BalanceAfter).HasPrecision(15, 4);
        builder.Property(e => e.AverageCostAfter).HasPrecision(15, 4);
        builder.Property(e => e.SourceType).HasMaxLength(30);
        builder.HasIndex(e => new { e.TenantId, e.ProductId, e.OccurredAt }).HasDatabaseName("ix_stock_movement_product_id_occurred_at");
        builder.HasIndex(e => new { e.TenantId, e.OccurredAt, e.Id }).IsDescending(false, true, true)
            .HasDatabaseName("ix_stock_movement_occurred_at");
        builder.HasIndex(e => new { e.TenantId, e.SourceType, e.SourceId }).HasDatabaseName("ix_stock_movement_source");
        builder.HasIndex(e => new { e.TenantId, e.ReversalOf }).HasDatabaseName("ix_stock_movement_reversal_of");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_movement_tenant_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_product_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_warehouse_id");
        builder.HasOne<StockMovement>().WithMany().HasForeignKey(e => new { e.TenantId, e.ReversalOf }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_reversal_of");
    }
}
