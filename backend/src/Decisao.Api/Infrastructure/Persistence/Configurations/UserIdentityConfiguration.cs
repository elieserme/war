// As the Go API migration 20261215120000_social_login: the constraints and indexes of the table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class UserIdentityConfiguration : IEntityTypeConfiguration<UserIdentity>
{
    public void Configure(EntityTypeBuilder<UserIdentity> builder)
    {
        builder.ToTable("user_identity", t => t.HasCheckConstraint("ck_user_identity_provider", "provider in ('google', 'apple')"));
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Provider).HasMaxLength(20);
        builder.Property(e => e.Subject).HasMaxLength(255);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.HasIndex(e => new { e.Provider, e.Subject }).IsUnique().HasDatabaseName("uq_user_identity_provider_subject");
        builder.HasIndex(e => new { e.UserId, e.Provider }).IsUnique().HasDatabaseName("uq_user_identity_user_id_provider");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_user_identity_user_id");
    }
}
