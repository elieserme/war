// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class CustomUserConfiguration : IEntityTypeConfiguration<CustomUser>
{
    public void Configure(EntityTypeBuilder<CustomUser> builder)
    {
        builder.ToTable("custom_user");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.PasswordHash).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(30);
        builder.Property(e => e.Locale).HasMaxLength(10);
        builder.Property(e => e.AvatarPath).HasMaxLength(500);
        builder.Property(e => e.LastTenantId).HasMaxLength(14);
        builder.Property(e => e.BlockedReason).HasMaxLength(500);
        builder.Property(e => e.TotpSecret).HasMaxLength(255);
        builder.Property(e => e.TotpLastStep).HasDefaultValue(0L);
        builder.Property(e => e.TotpRecoveryCodes).HasColumnType("text[]").HasDefaultValueSql("'{}'");
        builder.Property(e => e.SocialLoginDisabledBy).HasMaxLength(20);
        builder.ToTable(t => t.HasCheckConstraint("ck_custom_user_social_login_disabled_by",
            "social_login_disabled_by in ('owner', 'platform')"));
        builder.HasIndex(e => e.Email).IsUnique().HasDatabaseName("uq_custom_user_email");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.LastTenantId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_custom_user_last_tenant_id");
    }
}
