using Microsoft.EntityFrameworkCore;

namespace Decisao.Core.Migrations;

internal static partial class Schema
{
    private static void FiscalTaxRule(ModelBuilder model)
    {
        var table = model.Entity("fiscal_tax_rule");
        table.ToTable("fiscal_tax_rule");
        table.Property<Guid>("tenant_id").IsRequired();
        table.Property<Guid>("company_uuid").IsRequired();
        table.Property<Guid>("id").ValueGeneratedNever();
        table.Property<Guid>("store_id").IsRequired();
        table.Property<string>("scenario").HasColumnType("jsonb").IsRequired();
        table.Property<string>("policy").HasColumnType("jsonb").IsRequired();
        table.Property<DateOnly>("valid_from").IsRequired();
        table.Property<DateOnly?>("valid_until");
        table.Property<int>("version").IsRequired();
        table.Property<DateTimeOffset?>("deleted_at");
        table.HasKey("tenant_id", "company_uuid", "id").HasName("pk_fiscal_tax_rule");
        table.HasOne("fiscal_issuer", null).WithMany().HasForeignKey("tenant_id", "company_uuid", "store_id")
            .OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_fiscal_tax_rule_issuer");
        table.HasIndex("tenant_id", "company_uuid", "store_id", "scenario", "valid_from")
            .IsUnique().HasDatabaseName("uq_fiscal_tax_rule_period");
        table.HasIndex("tenant_id", "company_uuid", "store_id", "scenario", "version")
            .IsUnique().HasDatabaseName("uq_fiscal_tax_rule_version");
        table.ToTable(t => t.HasCheckConstraint("ck_fiscal_tax_rule", """
            version > 0 and (valid_until is null or valid_until > valid_from)
            and scenario = policy->'scenario'
            """));
    }
}
