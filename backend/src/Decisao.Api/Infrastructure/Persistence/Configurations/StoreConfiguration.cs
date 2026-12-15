// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class StoreConfiguration : IEntityTypeConfiguration<Store>
{
    public void Configure(EntityTypeBuilder<Store> builder)
    {
        builder.ToTable("store");
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Cnpj).HasMaxLength(14);
        builder.Property(e => e.OpeningHours).HasMaxLength(500);
        builder.Property(e => e.StateRegistration).HasMaxLength(30);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(20);
        builder.Property(e => e.ZipCode).HasMaxLength(8);
        builder.Property(e => e.Street).HasMaxLength(255);
        builder.Property(e => e.Number).HasMaxLength(20);
        builder.Property(e => e.Complement).HasMaxLength(255);
        builder.Property(e => e.District).HasMaxLength(255);
        builder.Property(e => e.City).HasMaxLength(255);
        builder.Property(e => e.CityIbgeCode).HasMaxLength(7);
        builder.Property(e => e.State).HasMaxLength(2);
        builder.Property(e => e.ImagePath).HasMaxLength(500);
        builder.Property(e => e.IsHeadquarters).HasDefaultValue(false);
        // One headquarters per company at most
        builder.HasIndex(e => e.TenantId).IsUnique().HasFilter("is_headquarters").HasDatabaseName("uq_store_headquarters");
        builder.HasIndex(e => new { e.TenantId, e.Name }).IsUnique().HasDatabaseName("uq_store_name");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_store_tenant_id");
    }
}
