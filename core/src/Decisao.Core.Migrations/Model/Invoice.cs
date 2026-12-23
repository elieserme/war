using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void Invoice(ModelBuilder model)
    {
        var table = model.Entity("invoice");
        table.ToTable("invoice");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired().UseIdentityAlwaysColumn();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<string>("company_name").HasColumnType("character varying(255)").IsRequired();
        table.Property<Guid>("plan_id").HasColumnType("uuid").IsRequired();
        table.Property<DateTimeOffset>("period_start").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset>("period_end").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal>("discount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal>("credit_applied").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal>("total").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal>("refunded").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<decimal?>("paid_amount").HasColumnType("numeric(12,2)");
        table.Property<string>("status").HasColumnType("character varying(20)").IsRequired();
        table.Property<DateTimeOffset>("due_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("paid_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("payment_method").HasColumnType("character varying(30)");
        table.Property<string?>("mp_payment_id").HasColumnType("character varying(50)");
        table.Property<string?>("pending_payment_id").HasColumnType("character varying(30)");
        table.Property<string?>("note").HasColumnType("character varying(500)");
        table.Property<DateTimeOffset?>("due_soon_sent_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("overdue_sent_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset?>("read_only_sent_at").HasColumnType("timestamp with time zone");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<bool>("annual_seat").HasDefaultValue(false);
        table.HasKey("id").HasName("pk_invoice");
        table.ToTable(t => t.HasCheckConstraint("ck_invoice_amounts", "((amount >= (0)::numeric) AND (discount >= (0)::numeric) AND (credit_applied >= (0)::numeric) AND (total >= (0)::numeric) AND (refunded >= (0)::numeric))"));
        table.ToTable(t => t.HasCheckConstraint("ck_invoice_status", "((status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text, ('void'::character varying)::text, ('refunded'::character varying)::text]))"));
        table.HasIndex(new[] { "company_id", "period_start" }, "ix_invoice_company_id");
        table.HasIndex(new[] { "mp_payment_id" }, "ix_invoice_mp_payment_id");
        table.HasIndex(new[] { "plan_id" }, "ix_invoice_plan_id");
        table.HasIndex(new[] { "status", "due_at" }, "ix_invoice_status");
        table.HasIndex(new[] { "number" }, "uq_invoice_number").IsUnique();
        table.HasIndex(new[] { "company_id", "period_start" }, "uq_invoice_period").IsUnique().HasFilter("not annual_seat and (status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])");
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_invoice_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_invoice_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_invoice_tenant_company");
    }
}
