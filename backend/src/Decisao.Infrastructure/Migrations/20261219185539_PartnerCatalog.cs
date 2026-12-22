using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219185539_PartnerCatalog : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds the relationships used to share partners across companies.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "partner_catalog",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                catalog_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_partner_catalog", x => new { x.tenant_id, x.company_id });
                table.ForeignKey(
                    name: "FK_partner_catalog_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_partner_catalog_tenant_id_catalog_id",
            schema: "catalog",
            table: "partner_catalog",
            columns: new[] { "tenant_id", "catalog_id" });
        migrationBuilder.Sql("""
            ALTER TABLE catalog.partner_catalog ENABLE ROW LEVEL SECURITY;
            ALTER TABLE catalog.partner_catalog FORCE ROW LEVEL SECURITY;
            CREATE POLICY read_members ON catalog.partner_catalog FOR SELECT
                USING (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid);
            CREATE POLICY join_catalog ON catalog.partner_catalog FOR INSERT
                WITH CHECK (tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid
                    AND company_id = nullif(current_setting('app.company_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes partner sharing relationships.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "partner_catalog",
            schema: "catalog");
    }
}
