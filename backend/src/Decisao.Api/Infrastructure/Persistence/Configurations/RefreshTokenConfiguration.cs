// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> builder)
    {
        builder.ToTable("refresh_token");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.TokenHash).HasMaxLength(64);
        builder.Property(e => e.UserAgent).HasMaxLength(500);
        builder.Property(e => e.Ip).HasMaxLength(45);
        builder.HasIndex(e => e.TokenHash).IsUnique().HasDatabaseName("uq_refresh_token_token_hash");
        builder.HasIndex(e => e.FamilyId).HasDatabaseName("ix_refresh_token_family_id");
        builder.HasIndex(e => e.UserId).HasFilter("revoked_at is null").HasDatabaseName("ix_refresh_token_user_id");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_refresh_token_user_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_refresh_token_company_id");
    }
}
