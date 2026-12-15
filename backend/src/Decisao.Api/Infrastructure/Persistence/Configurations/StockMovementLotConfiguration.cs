// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StockMovementLotConfiguration : IEntityTypeConfiguration<StockMovementLot>
{
    public void Configure(EntityTypeBuilder<StockMovementLot> builder)
    {
        builder.ToTable("stock_movement_lot", t => t.HasCheckConstraint("ck_stock_movement_lot_quantity", "quantity > 0"));
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.HasIndex(e => new { e.TenantId, e.LotId }).HasDatabaseName("ix_stock_movement_lot_lot_id");
        builder.HasIndex(e => new { e.TenantId, e.MovementId }).HasDatabaseName("ix_stock_movement_lot_movement_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_movement_lot_tenant_id");
        builder.HasOne<StockMovement>().WithMany().HasForeignKey(e => new { e.TenantId, e.MovementId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_lot_movement_id");
        builder.HasOne<StockLot>().WithMany().HasForeignKey(e => new { e.TenantId, e.LotId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_movement_lot_lot_id");
    }
}
