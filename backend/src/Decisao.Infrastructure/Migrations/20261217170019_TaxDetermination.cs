using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217170019_TaxDetermination : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds versioned tax rules and saved assessments.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "tax");

        migrationBuilder.CreateTable(
            name: "rule_version",
            schema: "tax",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                selector = table.Column<string>(type: "text", nullable: false),
                valid_from = table.Column<DateOnly>(type: "date", nullable: false),
                valid_until = table.Column<DateOnly>(type: "date", nullable: true),
                version = table.Column<int>(type: "integer", nullable: false),
                policy = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_rule_version", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.CheckConstraint("ck_validity", "version > 0 AND (valid_until IS NULL OR valid_until > valid_from)");
                table.ForeignKey(
                    name: "FK_rule_version_issuer_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "fiscal",
                    principalTable: "issuer",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "calculation_item",
            schema: "tax",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                rule_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                competence = table.Column<DateOnly>(type: "date", nullable: false),
                request = table.Column<string>(type: "text", nullable: false),
                snapshot = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_calculation_item", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.ForeignKey(
                    name: "FK_calculation_item_product_tenant_id_company_id_product_id",
                    columns: x => new { x.tenant_id, x.company_id, x.product_id },
                    principalSchema: "catalog",
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_calculation_item_rule_version_tenant_id_company_id_store_id~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.rule_id },
                    principalSchema: "tax",
                    principalTable: "rule_version",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_calculation_item_tenant_id_company_id_product_id",
            schema: "tax",
            table: "calculation_item",
            columns: new[] { "tenant_id", "company_id", "product_id" });

        migrationBuilder.CreateIndex(
            name: "IX_calculation_item_tenant_id_company_id_store_id_competence",
            schema: "tax",
            table: "calculation_item",
            columns: new[] { "tenant_id", "company_id", "store_id", "competence" });

        migrationBuilder.CreateIndex(
            name: "IX_calculation_item_tenant_id_company_id_store_id_rule_id",
            schema: "tax",
            table: "calculation_item",
            columns: new[] { "tenant_id", "company_id", "store_id", "rule_id" });

        migrationBuilder.CreateIndex(
            name: "IX_rule_version_tenant_id_company_id_store_id_selector_valid_f~",
            schema: "tax",
            table: "rule_version",
            columns: new[] { "tenant_id", "company_id", "store_id", "selector", "valid_from" },
            unique: true);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "tax.rule_version", "tax.calculation_item" })
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Drops the fiscal calculation history and its supporting rule versions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "calculation_item",
            schema: "tax");

        migrationBuilder.DropTable(
            name: "rule_version",
            schema: "tax");
    }
}
