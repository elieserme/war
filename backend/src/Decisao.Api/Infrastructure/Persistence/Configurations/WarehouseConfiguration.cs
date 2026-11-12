// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> builder)
    {
        builder.ToTable("warehouse");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(20);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.Code }).IsUnique().HasDatabaseName("uq_warehouse_code");
        builder.HasIndex(e => new { e.TenantId, e.StoreId }).HasDatabaseName("ix_warehouse_store_id");
        builder.HasIndex(e => new { e.TenantId, e.StoreId }).IsUnique().HasFilter("is_default").HasDatabaseName("uq_warehouse_default");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_warehouse_tenant_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_warehouse_store_id");
    }
}
