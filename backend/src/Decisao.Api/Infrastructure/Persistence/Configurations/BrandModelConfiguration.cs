// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class BrandModelConfiguration : IEntityTypeConfiguration<BrandModel>
{
    public void Configure(EntityTypeBuilder<BrandModel> builder)
    {
        builder.ToTable("brand_model");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.HasIndex(e => new { e.TenantId, e.Name, e.BrandId }).IsUnique().HasDatabaseName("uq_brand_model_name_brand_id");
        builder.HasIndex(e => new { e.TenantId, e.BrandId }).HasDatabaseName("ix_brand_model_brand_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_brand_model_tenant_id");
        builder.HasOne<Brand>().WithMany(p => p.Models).HasForeignKey(e => new { e.TenantId, e.BrandId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_brand_model_brand_id");
    }
}
