using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218152258_NfceInvalidation : Migration
{
    /// <inheritdoc />
    /// <remarks>Tracks attempts to invalidate unused retail number intervals.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "invalidation",
            schema: "fiscal",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                series_id = table.Column<Guid>(type: "uuid", nullable: false),
                series = table.Column<int>(type: "integer", nullable: false),
                cnpj = table.Column<string>(type: "text", nullable: false),
                year = table.Column<int>(type: "integer", nullable: false),
                first = table.Column<int>(type: "integer", nullable: false),
                last = table.Column<int>(type: "integer", nullable: false),
                request = table.Column<string>(type: "text", nullable: false),
                signed_xml = table.Column<string>(type: "text", nullable: false),
                digest = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                status = table.Column<string>(type: "text", nullable: false),
                started_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                code = table.Column<string>(type: "text", nullable: true),
                protocol = table.Column<string>(type: "text", nullable: true),
                reply_xml = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invalidation", x => new { x.tenant_id, x.company_id, x.store_id, x.id });
                table.CheckConstraint("ck_invalidation", "series BETWEEN 1 AND 889 AND year BETWEEN 2000 AND 2099 AND first BETWEEN 1 AND 999999999 AND last BETWEEN first AND 999999999 AND last-first < 1000 AND status IN ('pending','sending','invalidated','review','rejected') AND (status <> 'invalidated' OR (code IS NOT NULL AND code='102' AND protocol IS NOT NULL AND reply_xml IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_invalidation_number_series_tenant_id_company_id_store_id_se~",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id, x.series_id },
                    principalSchema: "fiscal",
                    principalTable: "number_series",
                    principalColumns: new[] { "tenant_id", "company_id", "store_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_invalidation_tenant_id_company_id_store_id_created_at",
            schema: "fiscal",
            table: "invalidation",
            columns: new[] { "tenant_id", "company_id", "store_id", "created_at" },
            filter: "status IN ('pending','sending')");

        migrationBuilder.CreateIndex(
            name: "IX_invalidation_tenant_id_company_id_store_id_series_id_first",
            schema: "fiscal",
            table: "invalidation",
            columns: new[] { "tenant_id", "company_id", "store_id", "series_id", "first" },
            unique: true);

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE fiscal.invalidation ENABLE ROW LEVEL SECURITY;
            ALTER TABLE fiscal.invalidation FORCE ROW LEVEL SECURITY;
            CREATE POLICY company_scope ON fiscal.invalidation USING ({scope}) WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes numbering invalidation requests and their evidence.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "invalidation",
            schema: "fiscal");
    }
}
