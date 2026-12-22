using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialCategory(ModelBuilder model)
    {
        var table = model.Entity("financial_category");
        table.ToTable("financial_category");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid?>("parent_id").HasColumnType("uuid");
        table.Property<string?>("code").HasColumnType("character varying(50)");
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(20)").IsRequired();
        table.Property<string?>("dre_group").HasColumnType("character varying(30)");
        table.Property<bool>("is_system").HasColumnType("boolean").IsRequired();
        table.Property<bool>("active").HasColumnType("boolean").IsRequired();
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_financial_category");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_category_dre_group", "(dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other'))"));
        table.ToTable(t => t.HasCheckConstraint("ck_financial_category_kind", "(kind in ('income', 'expense'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "parent_id" }, "ix_financial_category_parent_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_category_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_category_tenant_company");
    }
}
