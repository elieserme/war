// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderEquipmentConfiguration : IEntityTypeConfiguration<ServiceOrderEquipment>
{
    public void Configure(EntityTypeBuilder<ServiceOrderEquipment> builder)
    {
        builder.ToTable("service_order_equipment");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.EquipmentType).HasMaxLength(100);
        builder.Property(e => e.Brand).HasMaxLength(100);
        builder.Property(e => e.Model).HasMaxLength(100);
        builder.Property(e => e.SerialNumber).HasMaxLength(100);
        builder.Property(e => e.Imei).HasMaxLength(20);
        builder.Property(e => e.Accessories).HasMaxLength(1000);
        builder.Property(e => e.Condition).HasMaxLength(1000);
        builder.Property(e => e.PasswordHint).HasMaxLength(255);
        builder.Property(e => e.Notes).HasMaxLength(5000);
        builder.HasIndex(e => new { e.TenantId, e.ServiceOrderId }).HasDatabaseName("ix_service_order_equipment_service_order_id");
        builder.HasIndex(e => new { e.TenantId, e.SerialNumber }).HasDatabaseName("ix_service_order_equipment_serial_number");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_equipment_tenant_id");
        builder.HasOne<ServiceOrder>().WithMany(p => p.Equipment).HasForeignKey(e => new { e.TenantId, e.ServiceOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_equipment_service_order_id");
    }
}
