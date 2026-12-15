// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PlatformAccountConfiguration : IEntityTypeConfiguration<PlatformAccount>
{
    public void Configure(EntityTypeBuilder<PlatformAccount> builder)
    {
        builder.ToTable("platform_account", t =>
        {
            t.HasCheckConstraint("ck_platform_account_role", "(role)::text = ANY (ARRAY[('operator'::character varying)::text, ('partner'::character varying)::text])");
            t.HasCheckConstraint("ck_platform_account_partner", "((role)::text = 'partner'::text) = (partner_id IS NOT NULL)");
            t.HasCheckConstraint("ck_platform_account_status", "(status)::text = ANY (ARRAY[('active'::character varying)::text, ('blocked'::character varying)::text])");
        });
        builder.HasKey(e => e.Id).HasName("pk_platform_account");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.PasswordHash).HasMaxLength(255);
        builder.Property(e => e.Role).HasMaxLength(20);
        builder.Property(e => e.TotpSecret).HasMaxLength(255);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.HasIndex(e => e.PartnerId).HasDatabaseName("ix_platform_account_partner_id");
        builder.HasOne<PlatformPartner>().WithMany().HasForeignKey(e => e.PartnerId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_platform_account_partner_id");
        builder.HasIndex(e => e.Email, "uq_platform_account_email").IsUnique().HasDatabaseName("uq_platform_account_email");
    }
}
