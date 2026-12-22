using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Subscription(ModelBuilder model)
    {
        var table = model.Entity("subscription");
        table.ToTable("subscription");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<Guid>("plan_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateTimeOffset?>("trial_ends_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("period_start").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("period_end").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("next_plan_id").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("last_paid_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<decimal?>("discount_percent").HasColumnType("numeric(5,2)");
        table.Property<DateTimeOffset?>("discount_until").HasColumnType("timestamp with time zone");
        table.HasKey("company_id").HasName("pk_subscription");
        table.ToTable(t => t.HasCheckConstraint("ck_subscription_discount", "((discount_percent IS NULL) OR ((discount_percent > (0)::numeric) AND (discount_percent <= (100)::numeric)))"));
        table.ToTable(t => t.HasCheckConstraint("ck_subscription_status", "((status)::text = ANY (ARRAY[('trialing'::character varying)::text, ('active'::character varying)::text, ('past_due'::character varying)::text, ('read_only'::character varying)::text, ('canceled'::character varying)::text]))"));
        table.Property<Guid?>("partner_id").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("partner_since").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "next_plan_id" }, "ix_subscription_next_plan_id");
        table.HasIndex(new[] { "plan_id" }, "ix_subscription_plan_id");
        table.HasIndex(new[] { "status" }, "ix_subscription_status");
        table.HasIndex(new[] { "partner_id" }, "ix_subscription_partner_id");
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_subscription_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_subscription_tenant_company");
        table.HasIndex(new[] { "tenant_id" }, "uq_subscription_tenant").IsUnique();
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_subscription_tenant_company");
    }
}
