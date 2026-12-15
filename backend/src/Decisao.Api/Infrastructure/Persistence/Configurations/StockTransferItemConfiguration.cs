// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StockTransferItemConfiguration : IEntityTypeConfiguration<StockTransferItem>
{
    public void Configure(EntityTypeBuilder<StockTransferItem> builder)
    {
        builder.ToTable("stock_transfer_item");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Lots).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.HasIndex(e => new { e.TenantId, e.TransferId }).HasDatabaseName("ix_stock_transfer_item_transfer_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_transfer_item_tenant_id");
        builder.HasOne<StockTransfer>().WithMany(p => p.Items).HasForeignKey(e => new { e.TenantId, e.TransferId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_transfer_item_transfer_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_transfer_item_product_id");
    }
}
