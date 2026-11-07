// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class CompanyDeletionConfiguration : IEntityTypeConfiguration<CompanyDeletion>
{
    public void Configure(EntityTypeBuilder<CompanyDeletion> builder)
    {
        builder.ToTable("company_deletion");
        builder.HasKey(e => new { e.CompanyId, e.DeletedAt });
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.TradeName).HasMaxLength(255);
    }
}
