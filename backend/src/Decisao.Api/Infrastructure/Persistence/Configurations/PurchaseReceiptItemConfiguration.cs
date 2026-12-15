// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PurchaseReceiptItemConfiguration : IEntityTypeConfiguration<PurchaseReceiptItem>
{
    public void Configure(EntityTypeBuilder<PurchaseReceiptItem> builder)
    {
        builder.ToTable("purchase_receipt_item");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Lots).HasColumnType("jsonb").HasDefaultValueSql("'[]'");
        builder.Property(e => e.Description).HasMaxLength(255);
        builder.Property(e => e.Quantity).HasPrecision(15, 4);
        builder.Property(e => e.UnitCost).HasPrecision(15, 4);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.ApportionedCosts).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.NewSalePrice).HasPrecision(15, 2);
        builder.HasIndex(e => new { e.TenantId, e.ReceiptId }).HasDatabaseName("ix_purchase_receipt_item_receipt_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_item_tenant_id");
        builder.HasOne<PurchaseReceipt>().WithMany(p => p.Items).HasForeignKey(e => new { e.TenantId, e.ReceiptId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_item_receipt_id");
        builder.HasOne<Product>().WithMany().HasForeignKey(e => new { e.TenantId, e.ProductId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_item_product_id");
        builder.HasOne<PurchaseOrderItem>().WithMany().HasForeignKey(e => new { e.TenantId, e.PurchaseOrderItemId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_item_purchase_order_item_id");
    }
}
