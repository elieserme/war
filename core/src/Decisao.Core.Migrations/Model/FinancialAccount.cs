using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialAccount(ModelBuilder model)
    {
        var table = model.Entity("financial_account");
        table.ToTable("financial_account");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("name").HasColumnType("character varying(255)").IsRequired();
        table.Property<string>("kind").HasColumnType("character varying(30)").IsRequired();
        table.Property<Guid?>("store_id").HasColumnType("uuid");
        table.Property<string?>("bank_code").HasColumnType("character varying(3)");
        table.Property<string?>("bank_name").HasColumnType("character varying(255)");
        table.Property<string?>("agency").HasColumnType("character varying(20)");
        table.Property<string?>("account_number").HasColumnType("character varying(30)");
        table.Property<string?>("pix_key").HasColumnType("character varying(255)");
        table.Property<decimal>("opening_balance").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<DateOnly>("opening_date").HasColumnType("date").IsRequired();
        table.Property<decimal>("current_balance").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<string?>("color").HasColumnType("character varying(7)");
        table.Property<bool>("active").HasColumnType("boolean").IsRequired().HasDefaultValueSql("true");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_financial_account");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_account_kind", "(kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment'))"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "store_id" }, "ix_financial_account_tenant_id_store_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_account_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_account_tenant_company");
    }
}
