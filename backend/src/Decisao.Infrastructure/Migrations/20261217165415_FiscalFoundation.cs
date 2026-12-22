using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217165415_FiscalFoundation : Migration
{
    /// <inheritdoc />
    /// <remarks>Establishes issuer configuration and number reservations.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "fiscal");

        migrationBuilder.CreateTable(
            name: "issuer",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                cnpj = table.Column<string>(type: "text", nullable: false),
                state = table.Column<string>(type: "text", nullable: false),
                municipality = table.Column<string>(type: "text", nullable: false),
                regime = table.Column<string>(type: "text", nullable: false),
                state_registration = table.Column<string>(type: "text", nullable: true),
                municipal_registration = table.Column<string>(type: "text", nullable: true),
                service_provider = table.Column<string>(type: "text", nullable: true),
                revision = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_issuer", x => new { x.tenant_id, x.company_id, x.store_id });
                table.ForeignKey(
                    name: "FK_issuer_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "credential",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                fingerprint = table.Column<string>(type: "text", nullable: false),
                valid_from = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                valid_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                protected_bundle = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_credential", x => new { x.tenant_id, x.company_id, x.store_id });
                table.ForeignKey(
                    name: "FK_credential_issuer_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "fiscal",
                    principalTable: "issuer",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "number_series",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                environment = table.Column<string>(type: "text", nullable: false),
                model = table.Column<int>(type: "integer", nullable: false),
                series = table.Column<int>(type: "integer", nullable: false),
                terminal_id = table.Column<Guid>(type: "uuid", nullable: true),
                last_number = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_number_series", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.CheckConstraint("ck_number_series", "model IN (55,65) AND series BETWEEN 1 AND 889 AND last_number BETWEEN 0 AND 999999999 AND environment = 'homologation' AND (terminal_id IS NULL OR model = 65)");
                table.ForeignKey(
                    name: "FK_number_series_issuer_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "fiscal",
                    principalTable: "issuer",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "reservation",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                series_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                issuer_revision = table.Column<int>(type: "integer", nullable: false),
                reserved_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_reservation", x => new { x.tenant_id, x.company_id, x.document_id });
                table.CheckConstraint("ck_reserved_number", "number BETWEEN 1 AND 999999999");
                table.ForeignKey(
                    name: "FK_reservation_number_series_tenant_id_company_id_store_id_ser~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.series_id },
                    principalSchema: "fiscal",
                    principalTable: "number_series",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_issuer_tenant_id_company_id_cnpj",
            schema: "fiscal",
            table: "issuer",
            columns: new[] { "tenant_id", "company_id", "cnpj" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_number_series_tenant_id_company_id_store_id_environment_mod~",
            schema: "fiscal",
            table: "number_series",
            columns: new[] { "tenant_id", "company_id", "store_id", "environment", "model", "series" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_number_series_tenant_id_company_id_store_id_environment_ter~",
            schema: "fiscal",
            table: "number_series",
            columns: new[] { "tenant_id", "company_id", "store_id", "environment", "terminal_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_reservation_tenant_id_company_id_store_id_series_id_number",
            schema: "fiscal",
            table: "reservation",
            columns: new[] { "tenant_id", "company_id", "store_id", "series_id", "number" },
            unique: true);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "fiscal.issuer", "fiscal.credential", "fiscal.number_series", "fiscal.reservation" })
            migrationBuilder.Sql($"""
                ALTER TABLE {table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE {table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON {table} USING ({scope}) WITH CHECK ({scope});
                """);
    }

    /// <inheritdoc />
    /// <remarks>Removes issuer and series data used to prevent number reuse.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "credential",
            schema: "fiscal");

        migrationBuilder.DropTable(
            name: "reservation",
            schema: "fiscal");

        migrationBuilder.DropTable(
            name: "number_series",
            schema: "fiscal");

        migrationBuilder.DropTable(
            name: "issuer",
            schema: "fiscal");
    }
}
