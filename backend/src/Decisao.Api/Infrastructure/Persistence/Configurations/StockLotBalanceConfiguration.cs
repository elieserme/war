// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StockLotBalanceConfiguration : IEntityTypeConfiguration<StockLotBalance>
{
    public void Configure(EntityTypeBuilder<StockLotBalance> builder)
    {
        builder.ToTable("stock_lot_balance");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.HasIndex(e => new { e.TenantId, e.LotId, e.WarehouseId }).IsUnique().HasDatabaseName("uq_stock_lot_balance_lot_id_warehouse_id");
        builder.HasIndex(e => new { e.TenantId, e.ProductId, e.WarehouseId }).HasDatabaseName("ix_stock_lot_balance_product_id_warehouse_id");
        builder.HasIndex(e => new { e.TenantId, e.WarehouseId }).HasDatabaseName("ix_stock_lot_balance_warehouse_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_lot_balance_tenant_id");
        builder.HasOne<StockLot>().WithMany().HasForeignKey(e => new { e.TenantId, e.LotId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_lot_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_product_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_balance_warehouse_id");
    }
}
