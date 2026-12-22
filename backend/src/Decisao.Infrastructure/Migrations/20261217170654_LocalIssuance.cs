using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217170654_LocalIssuance : Migration
{
    /// <inheritdoc />
    /// <remarks>Stores locally generated fiscal documents and events.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "simulation");

        migrationBuilder.CreateTable(
            name: "document",
            schema: "simulation",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                sale_id = table.Column<Guid>(type: "uuid", nullable: false),
                reservation_id = table.Column<Guid>(type: "uuid", nullable: true),
                model = table.Column<string>(type: "text", nullable: false),
                category = table.Column<string>(type: "text", nullable: false),
                request = table.Column<string>(type: "text", nullable: false),
                snapshot = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                signed_xml = table.Column<string>(type: "text", nullable: true),
                digest = table.Column<string>(type: "text", nullable: true),
                protocol = table.Column<string>(type: "text", nullable: true),
                revision = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_document", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.CheckConstraint("ck_document_type", "(model IN ('55','65') AND category = 'goods' AND reservation_id IS NOT NULL AND reservation_id = id) OR (model = 'nfse' AND category = 'service' AND reservation_id IS NULL)");
                table.ForeignKey(
                    name: "FK_document_issuer_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "fiscal",
                    principalTable: "issuer",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_reservation_tenant_id_company_id_reservation_id",
                    columns: x => new { x.tenant_id, x.company_id, x.reservation_id },
                    principalSchema: "fiscal",
                    principalTable: "reservation",
                    principalColumns: new[] { "tenant_id", "company_id", "document_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_document_sale_tenant_id_company_id_sale_id",
                    columns: x => new { x.tenant_id, x.company_id, x.sale_id },
                    principalSchema: "sales",
                    principalTable: "sale",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document_event",
            schema: "simulation",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                request = table.Column<string>(type: "text", nullable: false),
                action = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                reason = table.Column<string>(type: "text", nullable: true),
                protocol = table.Column<string>(type: "text", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_document_event", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.ForeignKey(
                    name: "FK_document_event_document_tenant_id_company_id_store_id_docum~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.document_id },
                    principalSchema: "simulation",
                    principalTable: "document",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_reservation_id",
            schema: "simulation",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "reservation_id" });

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_sale_id_category",
            schema: "simulation",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "sale_id", "category" },
            unique: true,
            filter: "status NOT IN ('cancelled','rejected','abandoned')");

        migrationBuilder.CreateIndex(
            name: "IX_document_tenant_id_company_id_store_id_status_created_at",
            schema: "simulation",
            table: "document",
            columns: new[] { "tenant_id", "company_id", "store_id", "status", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_document_event_tenant_id_company_id_store_id_document_id_re~",
            schema: "simulation",
            table: "document_event",
            columns: new[] { "tenant_id", "company_id", "store_id", "document_id", "revision" },
            unique: true);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "simulation.document", "simulation.document_event" })
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Removes the local archive and document event history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "document_event",
            schema: "simulation");

        migrationBuilder.DropTable(
            name: "document",
            schema: "simulation");
    }
}
