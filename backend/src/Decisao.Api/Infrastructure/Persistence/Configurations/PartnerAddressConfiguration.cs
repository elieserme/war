// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PartnerAddressConfiguration : IEntityTypeConfiguration<PartnerAddress>
{
    public void Configure(EntityTypeBuilder<PartnerAddress> builder)
    {
        builder.ToTable("partner_address", t =>
        {
            t.HasCheckConstraint("ck_partner_address_kind", "kind in ('main', 'billing', 'shipping', 'other')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Kind).HasMaxLength(20);
        builder.Property(e => e.ZipCode).HasMaxLength(8);
        builder.Property(e => e.Street).HasMaxLength(255);
        builder.Property(e => e.Number).HasMaxLength(20);
        builder.Property(e => e.Complement).HasMaxLength(255);
        builder.Property(e => e.District).HasMaxLength(255);
        builder.Property(e => e.City).HasMaxLength(255);
        builder.Property(e => e.CityIbgeCode).HasMaxLength(7);
        builder.Property(e => e.State).HasMaxLength(2);
        builder.Property(e => e.Country).HasMaxLength(2);
        builder.HasIndex(e => new { e.TenantId, e.PartnerId }).HasDatabaseName("ix_partner_address_partner_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_address_tenant_id");
        builder.HasOne<Partner>().WithMany(p => p.Addresses).HasForeignKey(e => new { e.TenantId, e.PartnerId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_partner_address_partner_id");
    }
}
