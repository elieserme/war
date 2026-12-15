// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PlanConfiguration : IEntityTypeConfiguration<Plan>
{
    public void Configure(EntityTypeBuilder<Plan> builder)
    {
        builder.ToTable("plan", t =>
        {
            t.HasCheckConstraint("ck_plan_default", "(NOT is_default) OR (active AND public)");
            t.HasCheckConstraint("ck_plan_max_stores", "(max_stores IS NULL) OR (max_stores >= 1)");
            t.HasCheckConstraint("ck_plan_max_fiscal_documents", "(max_fiscal_documents IS NULL) OR (max_fiscal_documents >= 1)");
            t.HasCheckConstraint("ck_plan_max_users", "(max_users IS NULL) OR (max_users >= 1)");
            t.HasCheckConstraint("ck_plan_price", "price >= (0)::numeric");
        });
        builder.HasKey(e => e.Id).HasName("pk_plan");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Code).HasMaxLength(50);
        builder.Property(e => e.Name).HasMaxLength(100);
        builder.Property(e => e.Description).HasMaxLength(500);
        builder.Property(e => e.Price).HasPrecision(12, 2);
        builder.HasIndex(e => e.Code, "uq_plan_code").IsUnique().HasDatabaseName("uq_plan_code");
        builder.HasIndex(e => e.IsDefault, "uq_plan_default").IsUnique().HasFilter("is_default").HasDatabaseName("uq_plan_default");
    }
}
