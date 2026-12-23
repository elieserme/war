using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223005630_FiscalSeries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "fiscal_series",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                cnpj = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                environment = table.Column<string>(type: "character varying(13)", maxLength: 13, nullable: false),
                last_number = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                model = table.Column<int>(type: "integer", nullable: false),
                series = table.Column<int>(type: "integer", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                terminal_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_fiscal_series", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_fiscal_series", "environment = 'homologation' and model in (55,65) and series between 1 and 889\nand last_number between 0 and 999999999\nand (terminal_id is null or (model = 65 and last_number = 0))");
                table.ForeignKey(
                    name: "fk_fiscal_series_device",
                    columns: x => new { x.company_uuid, x.terminal_id },
                    principalTable: "sync_device",
                    principalColumns: new[] { "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_fiscal_series_issuer",
                    columns: x => new { x.tenant_id, x.company_uuid, x.store_id },
                    principalTable: "fiscal_issuer",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
            });

        migrationBuilder.CreateIndex(
            name: "IX_fiscal_series_company_uuid_terminal_id",
            table: "fiscal_series",
            columns: new[] { "company_uuid", "terminal_id" });

        migrationBuilder.CreateIndex(
            name: "IX_fiscal_series_tenant_id_company_uuid_store_id",
            table: "fiscal_series",
            columns: new[] { "tenant_id", "company_uuid", "store_id" });

        migrationBuilder.CreateIndex(
            name: "uq_fiscal_series_issuer",
            table: "fiscal_series",
            columns: new[] { "tenant_id", "company_uuid", "cnpj", "environment", "model", "series" },
            unique: true);
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_fiscal_series AFTER INSERT OR UPDATE OR DELETE ON public.fiscal_series
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('FiscalSeries');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "fiscal_series");
    }
}
