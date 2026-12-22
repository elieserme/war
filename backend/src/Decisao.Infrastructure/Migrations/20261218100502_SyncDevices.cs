using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218100502_SyncDevices : Migration
{
    /// <inheritdoc />
    /// <remarks>Persists terminal registrations and device numbers.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "sync_device",
            schema: "catalog",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                platform = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                app_version = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                protected_push_token = table.Column<string>(type: "text", nullable: true),
                pending = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_sync_device", x => new { x.tenant_id, x.company_id, x.id });
                table.CheckConstraint("ck_sync_device", "number > 0 AND pending >= 0 AND platform IN ('android','ios','windows')");
                table.ForeignKey(
                    name: "FK_sync_device_company_user_user_id_tenant_id_company_id",
                    columns: x => new { x.user_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_sync_device_tenant_id_company_id_number",
            schema: "catalog",
            table: "sync_device",
            columns: new[] { "tenant_id", "company_id", "number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_sync_device_user_id_tenant_id_company_id",
            schema: "catalog",
            table: "sync_device",
            columns: new[] { "user_id", "tenant_id", "company_id" });

        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE catalog.sync_device ENABLE ROW LEVEL SECURITY;
            ALTER TABLE catalog.sync_device FORCE ROW LEVEL SECURITY;
            CREATE POLICY company_scope ON catalog.sync_device USING ({scope}) WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops terminal identity and revocation history.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sync_device",
            schema: "catalog");
    }
}
