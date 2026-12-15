using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderPaymentConfiguration : IEntityTypeConfiguration<ServiceOrderPayment>
{
    public void Configure(EntityTypeBuilder<ServiceOrderPayment> builder)
    {
        builder.ToTable("service_order_payment");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Amount).HasPrecision(15, 2);
        builder.Property(e => e.Installments).HasDefaultValue((short)1);
        builder.Property(e => e.ReceivedAmount).HasPrecision(15, 2);
        builder.Property(e => e.AuthorizationCode).HasMaxLength(60);
        builder.Property(e => e.CardBrand).HasMaxLength(30);
        builder.Property(e => e.PixTxid).HasMaxLength(100);
        builder.Property(e => e.Notes).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.ServiceOrderId }).HasDatabaseName("ix_service_order_payment_service_order_id");
        builder.HasIndex(e => new { e.TenantId, e.PaymentMethodId }).HasDatabaseName("ix_service_order_payment_tenant_id_payment_method_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade)
            .HasConstraintName("fk_service_order_payment_tenant_id");
        builder.HasOne<ServiceOrder>().WithMany(p => p.Payments).HasForeignKey(e => new { e.TenantId, e.ServiceOrderId })
            .OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_payment_service_order_id");
        builder.HasOne(e => e.Method).WithMany().HasForeignKey(e => new { e.TenantId, e.PaymentMethodId })
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_payment_payment_method_id");
    }
}
