// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscription", t =>
        {
            t.HasCheckConstraint("ck_subscription_status", "(status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text])");
            t.HasCheckConstraint("ck_subscription_discount", "(discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric))");
        });
        builder.HasKey(e => e.CompanyId).HasName("pk_subscription");
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.DiscountPercent).HasPrecision(5, 2);
        builder.HasIndex(e => e.PlanId, "ix_subscription_plan_id").HasDatabaseName("ix_subscription_plan_id");
        builder.HasIndex(e => e.Status, "ix_subscription_status").HasDatabaseName("ix_subscription_status");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_subscription_company_id");
        builder.HasIndex(e => e.PartnerId).HasDatabaseName("ix_subscription_partner_id");
        builder.HasOne<PlatformPartner>().WithMany().HasForeignKey(e => e.PartnerId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_partner_id");
        builder.HasOne<Plan>().WithMany().HasForeignKey(e => e.NextPlanId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_next_plan_id");
        builder.HasOne<Plan>().WithMany().HasForeignKey(e => e.PlanId).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_subscription_plan_id");
    }
}
