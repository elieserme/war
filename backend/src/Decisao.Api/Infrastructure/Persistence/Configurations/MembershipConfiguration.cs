// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> builder)
    {
        builder.ToTable("membership", t =>
        {
            t.HasCheckConstraint("ck_membership_status", "status in ('active', 'suspended')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.JobTitle).HasMaxLength(255);
        builder.Property(e => e.CommissionPercent).HasPrecision(7, 4);
        builder.HasIndex(e => new { e.TenantId, e.UserId }).IsUnique().HasDatabaseName("uq_membership_user_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_tenant_id");
        builder.HasOne<Store>().WithMany().HasForeignKey(e => new { e.TenantId, e.DefaultStoreId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_default_store_id");
    }
}
