// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table, with tenant_id leading the keys of a company table.

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class InvitationConfiguration : IEntityTypeConfiguration<Invitation>
{
    public void Configure(EntityTypeBuilder<Invitation> builder)
    {
        builder.ToTable("invitation", t =>
        {
            t.HasCheckConstraint("ck_invitation_status", "status in ('pending', 'accepted', 'revoked', 'expired')");
        });
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.TokenHash).HasMaxLength(64);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.HasIndex(e => e.TokenHash).IsUnique().HasDatabaseName("uq_invitation_token_hash");
        builder.HasIndex(e => new { e.CompanyId, e.Email }).IsUnique().HasFilter("status = 'pending'").HasDatabaseName("uq_invitation_pending");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_invitation_company_id");
    }
}
