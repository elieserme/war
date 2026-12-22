using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218001043_FiscalDispatchQueue : Migration
{
    /// <inheritdoc />
    /// <remarks>Persists dispatch attempts so external submissions can resume after interruption.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "dispatch",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                is_return = table.Column<bool>(type: "boolean", nullable: false),
                access_key = table.Column<string>(type: "text", nullable: false),
                digest = table.Column<string>(type: "text", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                next_attempt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                code = table.Column<string>(type: "text", nullable: true),
                protocol = table.Column<string>(type: "text", nullable: true),
                protocol_xml = table.Column<string>(type: "text", nullable: true),
                checked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                service_code = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_dispatch", x => new { x.tenant_id, x.company_id, x.store_id, x.document_id });
                table.CheckConstraint("ck_dispatch", "status IN ('pending','lookup','authorized','rejected','review') AND attempts BETWEEN 0 AND 8 AND access_key ~ '^35[0-9]{18}55[0-9]{22}$' AND (status <> 'authorized' OR (protocol IS NOT NULL AND protocol_xml IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_dispatch_reservation_tenant_id_company_id_document_id",
                    columns: x => new { x.tenant_id, x.company_id, x.document_id },
                    principalSchema: "fiscal",
                    principalTable: "reservation",
                    principalColumns: new[] { "tenant_id", "company_id", "document_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_dispatch_tenant_id_company_id_access_key",
            schema: "fiscal",
            table: "dispatch",
            columns: new[] { "tenant_id", "company_id", "access_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_dispatch_tenant_id_company_id_document_id",
            schema: "fiscal",
            table: "dispatch",
            columns: new[] { "tenant_id", "company_id", "document_id" });

        migrationBuilder.CreateIndex(
            name: "IX_dispatch_tenant_id_company_id_store_id_next_attempt",
            schema: "fiscal",
            table: "dispatch",
            columns: new[] { "tenant_id", "company_id", "store_id", "next_attempt" },
            filter: "status IN ('pending','lookup')");

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE fiscal.dispatch ENABLE ROW LEVEL SECURITY;
            ALTER TABLE fiscal.dispatch FORCE ROW LEVEL SECURITY;
            CREATE POLICY company_scope ON fiscal.dispatch USING ({scope}) WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops dispatch state, including unresolved submissions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "dispatch",
            schema: "fiscal");
    }
}
