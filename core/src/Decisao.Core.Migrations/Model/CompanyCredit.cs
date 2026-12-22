using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void CompanyCredit(ModelBuilder model)
    {
        var table = model.Entity("company_credit");
        table.ToTable("company_credit");
        table.Property<Guid>("company_uuid").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.Property<Guid>("id").HasColumnType("uuid").IsRequired().ValueGeneratedNever();
        table.Property<string>("company_id").HasColumnType("character varying(14)").IsRequired();
        table.Property<decimal>("amount").HasColumnType("numeric(12,2)").IsRequired();
        table.Property<Guid?>("invoice_id").HasColumnType("uuid");
        table.Property<string?>("reason").HasColumnType("character varying(500)");
        table.Property<Guid?>("account_id").HasColumnType("uuid");
        table.Property<DateTimeOffset>("created_at").HasColumnType("timestamp with time zone").IsRequired();
        table.HasKey("id").HasName("pk_company_credit");
        table.ToTable(t => t.HasCheckConstraint("ck_company_credit_amount", "(amount <> (0)::numeric)"));
        table.HasIndex(new[] { "account_id" }, "ix_company_credit_account_id");
        table.HasIndex(new[] { "company_id" }, "ix_company_credit_company_id");
        table.HasIndex(new[] { "invoice_id" }, "ix_company_credit_invoice_id");
        table.HasIndex(new[] { "company_uuid", "company_id" }, "ix_company_credit_scope");
        table.Property<Guid>("tenant_id").HasColumnType("uuid").IsRequired().ValueGeneratedOnAdd();
        table.HasIndex(new[] { "tenant_id", "company_uuid" }, "ix_company_credit_tenant_company");
        table.HasOne("company", null).WithMany().HasForeignKey("tenant_id", "company_uuid")
            .HasPrincipalKey("tenant_id", "company_uuid").OnDelete(DeleteBehavior.NoAction)
            .HasConstraintName("fk_company_credit_tenant_company");
    }
}
