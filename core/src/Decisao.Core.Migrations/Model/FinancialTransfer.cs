using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FinancialTransfer(ModelBuilder model)
    {
        var table = model.Entity("financial_transfer");
        table.ToTable("financial_transfer");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<Guid>("from_account_id").HasColumnType("uuid").IsRequired();
        table.Property<Guid>("to_account_id").HasColumnType("uuid").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(15,2)").IsRequired();
        table.Property<DateOnly>("transfer_date").HasColumnType("date").IsRequired();
        table.Property<string?>("description").HasColumnType("character varying(255)");
        table.Property<DateTimeOffset?>("created_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("created_by").HasColumnType("uuid");
        table.Property<DateTimeOffset?>("updated_at").HasColumnType("timestamp with time zone");
        table.Property<Guid?>("updated_by").HasColumnType("uuid");
        table.HasKey("company_uuid", "id").HasName("pk_financial_transfer");
        table.ToTable(t => t.HasCheckConstraint("ck_financial_transfer_accounts", "(from_account_id <> to_account_id)"));
        table.Property<DateTimeOffset?>("deleted_at").HasColumnType("timestamp with time zone");
        table.HasIndex(new[] { "company_uuid", "from_account_id" }, "ix_financial_transfer_tenant_id_from_account_id");
        table.HasIndex(new[] { "company_uuid", "to_account_id" }, "ix_financial_transfer_tenant_id_to_account_id");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_financial_transfer_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_financial_transfer_tenant_company");
    }
}
