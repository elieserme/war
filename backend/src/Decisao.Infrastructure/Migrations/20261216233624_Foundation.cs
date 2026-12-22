using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261216233624_Foundation : Migration
{
    /// <inheritdoc />
    /// <remarks>Creates the organization hierarchy, audit revisions and their row security policies.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "organization");

        migrationBuilder.EnsureSchema(
            name: "audit");

        migrationBuilder.EnsureSchema(
            name: "saas");

        migrationBuilder.EnsureSchema(
            name: "inventory");

        migrationBuilder.CreateTable(
            name: "revision",
            schema: "audit",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                changes = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_revision", x => new { x.tenant_id, x.company_id, x.id });
            });

        migrationBuilder.CreateTable(
            name: "tenant",
            schema: "saas",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tenant", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "company",
            schema: "organization",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                document = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                legal_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_company", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_company_document", "document ~ '^([0-9]{11}|[A-Z0-9]{12}[0-9]{2})$'");
                table.ForeignKey(
                    name: "FK_company_tenant_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "tenant",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "store",
            schema: "organization",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_store", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_store_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "warehouse",
            schema: "inventory",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_warehouse", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_warehouse_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_company_document",
            schema: "organization",
            table: "company",
            column: "document",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_revision_tenant_id_company_id_created_at",
            schema: "audit",
            table: "revision",
            columns: new[] { "tenant_id", "company_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_warehouse_tenant_id_company_id_store_id",
            schema: "inventory",
            table: "warehouse",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        const string tenant = "nullif(current_setting('app.tenant_id', true), '')::uuid";
        const string company = "nullif(current_setting('app.company_id', true), '')::uuid";
        // Fixed identifiers and predicates, never request data.
        // Apply the table-specific predicate for both reads and writes.
        void Protect(string table, string predicate)
        {
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table}
                    USING ({predicate}) WITH CHECK ({predicate});
                """);
        }

        Protect("saas.tenant", $"id = {tenant}");
        Protect("organization.company", $"tenant_id = {tenant} AND id = {company}");
        foreach (var table in new[] { "organization.store", "inventory.warehouse", "audit.revision" })
            Protect(table, $"tenant_id = {tenant} AND company_id = {company}");
    }

    /// <inheritdoc />
    /// <remarks>Drops the base organization and audit tables, including their history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "revision",
            schema: "audit");

        migrationBuilder.DropTable(
            name: "warehouse",
            schema: "inventory");

        migrationBuilder.DropTable(
            name: "store",
            schema: "organization");

        migrationBuilder.DropTable(
            name: "company",
            schema: "organization");

        migrationBuilder.DropTable(
            name: "tenant",
            schema: "saas");
    }
}
