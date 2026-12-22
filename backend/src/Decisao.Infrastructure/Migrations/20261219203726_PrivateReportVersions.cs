using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219203726_PrivateReportVersions : Migration
{
    /// <inheritdoc />
    /// <remarks>Preserves immutable report definitions for each author.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "reporting");

        migrationBuilder.CreateTable(
            name: "report_version",
            schema: "reporting",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                columns = table.Column<string[]>(type: "text[]", nullable: false),
                group_by = table.Column<string>(type: "text", nullable: false),
                date_from = table.Column<DateOnly>(type: "date", nullable: false),
                date_to = table.Column<DateOnly>(type: "date", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_report_version", x => new { x.tenant_id, x.company_id, x.owner_id, x.report_id, x.revision });
                table.CheckConstraint("ck_report_definition", "revision > 0 AND date_from <= date_to AND cardinality(columns) BETWEEN 1 AND 5 AND group_by IN ('none','day','month') AND length(trim(name)) > 0");
                table.ForeignKey(
                    name: "FK_report_version_company_user_owner_id_tenant_id_company_id",
                    columns: x => new { x.owner_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_report_version_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_report_version_owner_id_tenant_id_company_id",
            schema: "reporting",
            table: "report_version",
            columns: new[] { "owner_id", "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "IX_report_version_tenant_id_company_id_owner_id_operation_id",
            schema: "reporting",
            table: "report_version",
            columns: new[] { "tenant_id", "company_id", "owner_id", "operation_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_report_version_tenant_id_company_id_store_id",
            schema: "reporting",
            table: "report_version",
            columns: new[] { "tenant_id", "company_id", "store_id" });
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id',true),'')::uuid " +
            "AND company_id = nullif(current_setting('app.company_id',true),'')::uuid " +
            "AND owner_id = nullif(current_setting('app.actor_id',true),'')::uuid";
        migrationBuilder.Sql($"""
            ALTER TABLE reporting.report_version ENABLE ROW LEVEL SECURITY;
            ALTER TABLE reporting.report_version FORCE ROW LEVEL SECURITY;
            CREATE POLICY private_report_read ON reporting.report_version FOR SELECT USING ({scope});
            CREATE POLICY private_report_add ON reporting.report_version FOR INSERT WITH CHECK ({scope});
            """);
    }

    /// <inheritdoc />
    /// <remarks>Drops saved private report versions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "report_version",
            schema: "reporting");
    }
}
