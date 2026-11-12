// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class UserCompanyConfiguration : IEntityTypeConfiguration<UserCompany>
{
    public void Configure(EntityTypeBuilder<UserCompany> builder)
    {
        builder.ToTable("user_company");
        builder.HasKey(e => e.MembershipId);
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.HasIndex(e => new { e.UserId, e.CompanyId }).IsUnique().HasDatabaseName("uq_user_company_user_id_company_id");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_user_company_user_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_user_company_company_id");
    }
}
