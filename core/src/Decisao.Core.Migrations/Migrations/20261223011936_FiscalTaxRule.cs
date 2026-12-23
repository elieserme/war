using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223011936_FiscalTaxRule : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "fiscal_tax_rule",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                policy = table.Column<string>(type: "jsonb", nullable: false),
                scenario = table.Column<string>(type: "jsonb", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                version = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_tax_rule", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_fiscal_tax_rule", "version > 0 and (valid_until is null or valid_until > valid_from)\nand scenario = policy->'scenario'");
                table.ForeignKey(
                    name: "fk_fiscal_tax_rule_issuer",
                    columns: x => new { x.tenant_id, x.company_uuid, x.store_id },
                    principalTable: "fiscal_issuer",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_tax_rule_period",
            table: "fiscal_tax_rule",
            columns: new[] { "tenant_id", "company_uuid", "store_id", "scenario", "valid_from" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_tax_rule_version",
            table: "fiscal_tax_rule",
            columns: new[] { "tenant_id", "company_uuid", "store_id", "scenario", "version" },
            unique: true);
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_fiscal_tax_rule AFTER INSERT OR UPDATE OR DELETE ON public.fiscal_tax_rule
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalTaxRule');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "fiscal_tax_rule");
    }
}
