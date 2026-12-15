// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderStatusHistoryConfiguration : IEntityTypeConfiguration<ServiceOrderStatusHistory>
{
    public void Configure(EntityTypeBuilder<ServiceOrderStatusHistory> builder)
    {
        builder.ToTable("service_order_status_history");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.FromStatus).HasMaxLength(20);
        builder.Property(e => e.ToStatus).HasMaxLength(20);
        builder.Property(e => e.Notes).HasMaxLength(1000);
        builder.HasIndex(e => new { e.TenantId, e.ServiceOrderId, e.ChangedAt }).HasDatabaseName("ix_service_order_status_history_service_order_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_status_history_tenant_id");
        builder.HasOne<ServiceOrder>().WithMany(p => p.StatusHistory).HasForeignKey(e => new { e.TenantId, e.ServiceOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_status_history_service_order_id");
    }
}
