// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PurchaseReceiptConfiguration : IEntityTypeConfiguration<PurchaseReceipt>
{
    public void Configure(EntityTypeBuilder<PurchaseReceipt> builder)
    {
        builder.ToTable("purchase_receipt", t =>
        {
            t.HasCheckConstraint("ck_purchase_receipt_status", "status in ('draft', 'confirmed', 'cancelled')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(30);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.InvoiceNumber).HasMaxLength(20);
        builder.Property(e => e.InvoiceSeries).HasMaxLength(5);
        builder.Property(e => e.InvoiceKey).HasMaxLength(44);
        builder.Property(e => e.Subtotal).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.FreightAmount).HasPrecision(15, 2);
        builder.Property(e => e.OtherCosts).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_purchase_receipt_number");
        builder.HasIndex(e => new { e.TenantId, e.PurchaseOrderId }).HasDatabaseName("ix_purchase_receipt_purchase_order_id");
        builder.HasIndex(e => new { e.TenantId, e.InvoiceKey }).IsUnique().HasFilter("invoice_key is not null and status <> 'cancelled'").HasDatabaseName("uq_purchase_receipt_invoice_key");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_purchase_receipt_tenant_id");
        builder.HasOne<PurchaseOrder>().WithMany().HasForeignKey(e => new { e.TenantId, e.PurchaseOrderId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_purchase_order_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.SupplierId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_supplier_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_warehouse_id");
        builder.HasOne<PaymentTerm>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentTermId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_payment_term_id");
        builder.HasOne<FinancialCategory>().WithMany().HasForeignKey(e => new { e.TenantId, e.FinancialCategoryId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_purchase_receipt_financial_category_id");
    }
}
