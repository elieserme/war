using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223113031_NfceContingency : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_series",
            table: "fiscal_series");

        migrationBuilder.CreateTable(
            name: "nfce_contingency",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                series_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                terminal_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_nfce_contingency", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_nfce_contingency", "number between 1 and 999999999 and digest ~ '^[0-9A-F]{64}$'\nand request_hash ~ '^[0-9A-F]{64}$' and octet_length(body) > 28");
                table.ForeignKey(
                    name: "fk_nfce_contingency_sale",
                    columns: x => new { x.company_uuid, x.sale_id },
                    principalTable: "sales_order",
                    principalColumns: new[] { "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_nfce_contingency_series",
                    columns: x => new { x.tenant_id, x.company_uuid, x.series_id },
                    principalTable: "fiscal_series",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_series",
            table: "fiscal_series",
            sql: "environment = 'homologation' and model in (55,65) and series between 1 and 889\nand last_number between 0 and 999999999\nand (terminal_id is null or model = 65)");

        migrationBuilder.CreateIndex(
            name: "IX_nfce_contingency_company_uuid_sale_id",
            table: "nfce_contingency",
            columns: new[] { "company_uuid", "sale_id" });

        migrationBuilder.CreateIndex(
            name: "ix_nfce_contingency_store",
            table: "nfce_contingency",
            columns: new[] { "tenant_id", "company_uuid", "store_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "uq_nfce_contingency_number",
            table: "nfce_contingency",
            columns: new[] { "tenant_id", "company_uuid", "series_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_nfce_contingency_sale",
            table: "nfce_contingency",
            columns: new[] { "tenant_id", "company_uuid", "sale_id" },
            unique: true);
        migrationBuilder.Sql("""
            CREATE TRIGGER audit_nfce_contingency AFTER INSERT OR UPDATE OR DELETE ON public.nfce_contingency
              FOR EACH ROW EXECUTE FUNCTION public.core_audit_write('NfceContingency');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "nfce_contingency");

        migrationBuilder.DropCheckConstraint(
            name: "ck_fiscal_series",
            table: "fiscal_series");

        migrationBuilder.AddCheckConstraint(
            name: "ck_fiscal_series",
            table: "fiscal_series",
            sql: "environment = 'homologation' and model in (55,65) and series between 1 and 889\nand last_number between 0 and 999999999\nand (terminal_id is null or (model = 65 and last_number = 0))");
    }
}
