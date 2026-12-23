using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialTitle(ModelBuilder model)
    {
        var table = model.Entity("financial_title");
        table.ToTable("financial_title");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<long>("number").HasColumnType("bigint").IsRequired();
        table.Property<string>("code").HasColumnType("character varying(30)").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(10)").IsRequired();
        table.Property<Guid?>("partner_id").HasColumnType("uuid");
        table.Property<string>("description").HasColumnType("character varying(255)").IsRequired();
        table.Property<Guid>("category_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid?>("cost_center_id").HasColumnType("uuid");
        table.Property<Guid?>("store_id").HasColumnType("uuid");
        table.Property<DateOnly>("issue_date").HasColumnType("date").IsRequired();
        table.Property<DateOnly>("competence_date").HasColumnType("date").IsRequired();
        table.Property<decimal>("total_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("paid_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<decimal>("credited_amount").HasColumnType("numeric(15,2)").HasDefaultValue(0m).IsRequired();
        table.Property<string>("status").HasColumnType("character varying(10)").IsRequired();
        table.Property<string?>("document_number").HasColumnType("character varying(60)");
        table.Property<string>("source_type").HasColumnType("character varying(20)").IsRequired();
        table.Property<Guid?>("source_id").HasColumnType("uuid");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("cancelled_at").HasColumnType("timestamp with time zone");
        table.Property<string?>("cancel_reason").HasColumnType("character varying(1000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_financial_title");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_title_kind", "(kind in ('receivable', 'payable'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_financial_title_status", "(status in ('open', 'partial', 'paid', 'credited', 'cancelled'))"));
        table.Property<string?>("recurrence").HasColumnType("jsonb");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "partner_id" }, "ix_financial_title_partner_id");
        table.HasIndex(new[] { "company_uuid", "source_type", "source_id" }, "ix_financial_title_source");
        table.HasIndex(new[] { "company_uuid", "category_id" }, "ix_financial_title_tenant_id_category_id");
        table.HasIndex(new[] { "company_uuid", "cost_center_id" }, "ix_financial_title_tenant_id_cost_center_id");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_financial_title_tenant_id_store_id");
        table.HasIndex(new[] { "company_uuid", "number" }, "uq_financial_title_number").IsUnique();
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_title_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_title_tenant_company");
    }
}
