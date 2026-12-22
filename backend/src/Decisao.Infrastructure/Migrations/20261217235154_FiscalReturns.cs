using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217235154_FiscalReturns : Migration
{
    /// <inheritdoc />
    /// <remarks>Links return documents to their commercial sources.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "invoice_snapshot",
            schema: "purchasing",
            table: "document",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "return_document",
            schema: "simulation",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                sale_return_id = table.Column<Guid>(type: "uuid", nullable: true),
                purchase_return_id = table.Column<Guid>(type: "uuid", nullable: true),
                original_id = table.Column<Guid>(type: "uuid", nullable: true),
                request = table.Column<string>(type: "text", nullable: false),
                snapshot = table.Column<string>(type: "text", nullable: false),
                signed_xml = table.Column<string>(type: "text", nullable: false),
                digest = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_return_document", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.CheckConstraint("ck_return_source", "(sale_return_id IS NOT NULL AND original_id IS NOT NULL AND purchase_return_id IS NULL) OR (sale_return_id IS NULL AND original_id IS NULL AND purchase_return_id IS NOT NULL)");
                table.ForeignKey(
                    name: "FK_return_document_document_tenant_id_company_id_purchase_retu~",
                    columns: x => new { x.tenant_id, x.company_id, x.purchase_return_id },
                    principalSchema: "purchasing",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_return_document_document_tenant_id_company_id_store_id_orig~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.original_id },
                    principalSchema: "simulation",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_return_document_reservation_tenant_id_company_id_id",
                    columns: x => new { x.tenant_id, x.company_id, x.id },
                    principalSchema: "fiscal",
                    principalTable: "reservation",
                    principalColumns: new[] { "tenant_id", "company_id", "document_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_return_document_sale_return_tenant_id_company_id_sale_retur~",
                    columns: x => new { x.tenant_id, x.company_id, x.sale_return_id },
                    principalSchema: "sales",
                    principalTable: "sale_return",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_return_document_tenant_id_company_id_id",
            schema: "simulation",
            table: "return_document",
            columns: new[] { "tenant_id", "company_id", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_return_document_tenant_id_company_id_purchase_return_id",
            schema: "simulation",
            table: "return_document",
            columns: new[] { "tenant_id", "company_id", "purchase_return_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_return_document_tenant_id_company_id_sale_return_id",
            schema: "simulation",
            table: "return_document",
            columns: new[] { "tenant_id", "company_id", "sale_return_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_return_document_tenant_id_company_id_store_id_original_id",
            schema: "simulation",
            table: "return_document",
            columns: new[] { "tenant_id", "company_id", "store_id", "original_id" });

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE simulation.return_document ENABLE ROW LEVEL SECURITY;
            ALTER TABLE simulation.return_document FORCE ROW LEVEL SECURITY;
            CREATE POLICY company_scope ON simulation.return_document USING ({scope}) WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops fiscal return records and their original source links.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "return_document",
            schema: "simulation");

        migrationBuilder.DropColumn(
            name: "invoice_snapshot",
            schema: "purchasing",
            table: "document");
    }
}
