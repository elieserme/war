// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> builder)
    {
        builder.ToTable("purchase_order", t =>
        {
            t.HasCheckConstraint("ck_purchase_order_status", "status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(30);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.Subtotal).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.FreightAmount).HasPrecision(15, 2);
        builder.Property(e => e.OtherCosts).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.Property(e => e.InternalNotes).HasMaxLength(5000);
        builder.Property(e => e.CancelReason).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_purchase_order_number");
        builder.HasIndex(e => new { e.TenantId, e.SupplierId }).HasDatabaseName("ix_purchase_order_supplier_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_order_tenant_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.SupplierId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_supplier_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_store_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_warehouse_id");
        builder.HasOne<PaymentTerm>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentTermId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_order_payment_term_id");
    }
}
