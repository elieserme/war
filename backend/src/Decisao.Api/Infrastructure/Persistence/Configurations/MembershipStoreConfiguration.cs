// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class MembershipStoreConfiguration : IEntityTypeConfiguration<MembershipStore>
{
    public void Configure(EntityTypeBuilder<MembershipStore> builder)
    {
        builder.ToTable("membership_store");
        builder.HasKey(e => new { e.TenantId, e.MembershipId, e.StoreId });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.HasIndex(e => new { e.TenantId, e.StoreId }).HasDatabaseName("ix_membership_store_store_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_store_tenant_id");
        builder.HasOne<Membership>().WithMany(p => p.Stores).HasForeignKey(e => new { e.TenantId, e.MembershipId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_store_membership_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.StoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_store_store_id");
    }
}
