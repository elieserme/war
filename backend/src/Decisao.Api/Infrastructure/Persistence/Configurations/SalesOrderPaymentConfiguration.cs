// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SalesOrderPaymentConfiguration : IEntityTypeConfiguration<SalesOrderPayment>
{
    public void Configure(EntityTypeBuilder<SalesOrderPayment> builder)
    {
        builder.ToTable("sales_order_payment");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.ReceivedAmount).HasPrecision(15, 2);
        builder.Property(e => e.AuthorizationCode).HasMaxLength(60);
        builder.Property(e => e.CardBrand).HasMaxLength(30);
        builder.Property(e => e.PixTxid).HasMaxLength(100);
        builder.Property(e => e.Notes).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.SalesOrderId }).HasDatabaseName("ix_sales_order_payment_sales_order_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_payment_tenant_id");
        builder.HasOne<SalesOrder>().WithMany(p => p.Payments).HasForeignKey(e => new { e.TenantId, e.SalesOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sales_order_payment_sales_order_id");
        builder.HasOne<PaymentMethod>().WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentMethodId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sales_order_payment_payment_method_id");
    }
}
