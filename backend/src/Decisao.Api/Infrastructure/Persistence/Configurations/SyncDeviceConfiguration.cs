// Mirrors api/db/migrations/20261124180000_sync_device.sql and 20261124200000_sync_device_push.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SyncDeviceConfiguration : IEntityTypeConfiguration<SyncDevice>
{
    public void Configure(EntityTypeBuilder<SyncDevice> builder)
    {
        builder.ToTable("sync_device", t =>
        {
            t.HasCheckConstraint("ck_sync_device_pending", "pending >= 0");
            t.HasCheckConstraint("ck_sync_device_platform", "platform in ('ios', 'android', 'windows')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Platform).HasMaxLength(10);
        builder.Property(e => e.Name).HasMaxLength(100);
        builder.Property(e => e.AppVersion).HasMaxLength(30);
        builder.Property(e => e.PushToken).HasMaxLength(255);
        builder.Property(e => e.Pending).HasDefaultValue(0);
        builder.HasIndex(e => new { e.TenantId, e.UserId }).HasDatabaseName("ix_sync_device_user_id");
        builder.HasIndex(e => new { e.TenantId, e.Number }).IsUnique().HasDatabaseName("uq_sync_device_number");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_sync_device_tenant_id");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_sync_device_user_id");
    }
}
