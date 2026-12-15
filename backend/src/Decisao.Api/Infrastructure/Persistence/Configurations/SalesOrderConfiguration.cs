// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SalesOrderConfiguration : IEntityTypeConfiguration<SalesOrder>
{
    public void Configure(EntityTypeBuilder<SalesOrder> builder)
    {
        builder.ToTable("sales_order", t =>
        {
            t.HasCheckConstraint("ck_sales_order_channel", "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field', 'desktop')");
            t.HasCheckConstraint("ck_sales_order_status", "status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(30);
        builder.Property(e => e.Channel).HasMaxLength(10);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.CustomerName).HasMaxLength(255);
        builder.Property(e => e.CustomerDocument).HasMaxLength(14);
        builder.Property(e => e.Subtotal).HasPrecision(15, 2);
        builder.Property(e => e.DiscountPercent).HasPrecision(7, 4);
        builder.Property(e => e.GeneralDiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.DiscountAmount).HasPrecision(15, 2);
        builder.Property(e => e.FreightAmount).HasPrecision(15, 2);
        builder.Property(e => e.OtherAmount).HasPrecision(15, 2);
        builder.Property(e => e.Total).HasPrecision(15, 2);
        builder.Property(e => e.TotalCost).HasPrecision(15, 2);
        builder.Property(e => e.PaidAmount).HasPrecision(15, 2);
        builder.Property(e => e.ChangeAmount).HasPrecision(15, 2);
        builder.Property(e => e.ShippingAddress).HasColumnType("jsonb");
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.Property(e => e.InternalNotes).HasMaxLength(5000);
        builder.Property(e => e.CancelReason).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_sales_order_number");
        builder.HasIndex(e => new { e.TenantId, e.CustomerId }).HasDatabaseName("ix_sales_order_customer_id");
        builder.HasIndex(e => new { e.TenantId, e.IssueDate }).IsDescending(false, true).HasDatabaseName("ix_sales_order_issue_date");
        builder.HasIndex(e => new { e.TenantId, e.Status }).HasDatabaseName("ix_sales_order_status");
        // The job that expires the quotes
        builder.HasIndex(e => new { e.TenantId, e.ValidUntil }).HasFilter("status = 'quote'").HasDatabaseName("ix_sales_order_quote_valid_until");
        // The completed sales of a period (the dashboard, the sales reports): without it, every
        // completed sale of the company is read and filtered by date
        builder.HasIndex(e => new { e.TenantId, e.CompletedAt }).HasFilter("status = 'completed'")
            .HasDatabaseName("ix_sales_order_completed_at");
        builder.Property(e => e.StockReview).HasDefaultValue(false);
        builder.Property(e => e.LateEntry).HasDefaultValue(false);
        builder.HasIndex(e => new { e.TenantId, e.UpdatedAt, e.Id }).HasDatabaseName("ix_sales_order_sync");
        builder.HasIndex(e => new { e.TenantId, e.StoreId }).HasFilter("stock_review").HasDatabaseName("ix_sales_order_stock_review");
        builder.HasIndex(e => new { e.TenantId, e.SellerId }).HasDatabaseName("ix_sales_order_seller_id");
        builder.HasIndex(e => new { e.TenantId, e.CashSessionId }).HasDatabaseName("ix_sales_order_cash_session_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_tenant_id");
        builder.HasOne<Partner>().WithMany().HasForeignKey(e => new { e.TenantId, e.CustomerId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_customer_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_store_id");
        builder.HasOne<Warehouse>().WithMany().HasForeignKey(e => new { e.TenantId, e.WarehouseId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_warehouse_id");
        builder.HasOne<CashSession>().WithMany().HasForeignKey(e => new { e.TenantId, e.CashSessionId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_cash_session_id");
        builder.HasOne<PaymentTerm>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentTermId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_payment_term_id");
    }
}
