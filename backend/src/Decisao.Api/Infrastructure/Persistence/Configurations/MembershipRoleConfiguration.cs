// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class MembershipRoleConfiguration : IEntityTypeConfiguration<MembershipRole>
{
    public void Configure(EntityTypeBuilder<MembershipRole> builder)
    {
        builder.ToTable("membership_role");
        builder.HasKey(e => new { e.TenantId, e.MembershipId, e.RoleId });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.HasIndex(e => new { e.TenantId, e.RoleId }).HasDatabaseName("ix_membership_role_role_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_role_tenant_id");
        builder.HasOne<Membership>().WithMany(p => p.Roles).HasForeignKey(e => new { e.TenantId, e.MembershipId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_membership_role_membership_id");
        builder.HasOne<Role>().WithMany().HasForeignKey(e => new { e.TenantId, e.RoleId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_membership_role_role_id");
    }
}
