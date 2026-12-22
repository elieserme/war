using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void CashSession(ModelBuilder model)
    {
        var table = model.Entity("cash_session");
        table.ToTable("cash_session");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("store_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("financial_account_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("operator_id").HasColumnType("uuid").IsRequired();
        table.Property<string>("status").HasColumnType("character varying(10)").IsRequired();
        table.Property<DateTimeOffset>("opened_at").HasColumnType("timestamp with time zone").IsRequired();
        table.Property<decimal>("opening_amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<DateTimeOffset?>("closed_at").HasColumnType("timestamp with time zone");
        table.Property<decimal?>("closing_amount_declared").HasColumnType("numeric(15,2)");
        table.Property<decimal?>("closing_amount_expected").HasColumnType("numeric(15,2)");
        table.Property<decimal?>("difference").HasColumnType("numeric(15,2)");
        table.Property<string?>("closing_summary").HasColumnType("jsonb");
        table.Property<string?>("notes").HasColumnType("character varying(5000)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_cash_session");
        table.ToTable(t => t.HasCheckConstraint("ck_cash_session_status", "(status in ('open', 'closed'))"));
        table.Property<decimal>("late_cash").HasColumnType("numeric(15,2)").IsRequired().HasDefaultValueSql("0.0");
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "operator_id", "status" }, "ix_cash_session_operator_id_status");
        table.HasIndex(new[] { "company_uuid", "financial_account_id" }, "ix_cash_session_tenant_id_financial_account_id");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_cash_session_tenant_id_store_id");
        table.HasIndex(new[] { "company_uuid", "operator_id", "store_id" }, "uq_cash_session_open").IsUnique().HasFilter("status = 'open'");
        table.HasIndex(new[] { "company_uuid", "updated_at", "id" }, "ix_cash_session_sync");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_cash_session_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_cash_session_tenant_company");
    }
}
