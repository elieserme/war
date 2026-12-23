using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223001717_FiscalIssuer : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "fiscal_issuer",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                municipal_registration = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                municipality = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: false),
                regime = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                service_provider = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                state = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                state_registration = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_issuer", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_fiscal_issuer", "revision > 0 and regime in ('mei','simples_nacional') and municipality ~ '^[0-9]{7}$'\nand (service_provider is null or service_provider = 'national')");
                table.ForeignKey(
                    name: "fk_fiscal_issuer_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
                table.ForeignKey(
                    name: "fk_fiscal_issuer_store",
                    columns: x => new { x.company_uuid, x.id },
                    principalTable: "store",
                    principalColumns: new[] { "company_uuid", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "IX_fiscal_issuer_company_uuid_id",
            table: "fiscal_issuer",
            columns: new[] { "company_uuid", "id" });
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_fiscal_issuer AFTER INSERT OR UPDATE OR DELETE ON public.fiscal_issuer
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalIssuer');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "fiscal_issuer");
    }
}
