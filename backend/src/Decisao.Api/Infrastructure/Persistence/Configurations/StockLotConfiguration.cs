// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StockLotConfiguration : IEntityTypeConfiguration<StockLot>
{
    public void Configure(EntityTypeBuilder<StockLot> builder)
    {
        builder.ToTable("stock_lot", t => t.HasCheckConstraint("ck_stock_lot_kind", "kind in ('serial', 'lot')"));
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(10);
        builder.Property(e => e.Code).HasMaxLength(60);
        builder.HasIndex(e => new { e.TenantId, e.ProductId, e.Code }).IsUnique().HasDatabaseName("uq_stock_lot_product_id_code");
        builder.HasIndex(e => new { e.TenantId, e.Code }).HasDatabaseName("ix_stock_lot_code");
        builder.HasIndex(e => new { e.TenantId, e.ExpirationDate }).HasDatabaseName("ix_stock_lot_expiration_date");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_stock_lot_tenant_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_stock_lot_product_id");
    }
}
