using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219204502_ReportSharing : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds scoped publication of saved report versions.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "report_share",
            schema: "reporting",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                report_id = table.Column<Guid>(type: "uuid", nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                tenant_wide = table.Column<bool>(type: "boolean", nullable: false),
                published_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_report_share", x => new { x.tenant_id, x.company_id, x.owner_id, x.id });
                table.ForeignKey(
                    name: "FK_report_share_report_version_tenant_id_company_id_owner_id_r~",
                    columns: x => new { x.tenant_id, x.company_id, x.owner_id, x.report_id, x.revision },
                    principalSchema: "reporting",
                    principalTable: "report_version",
                    principalColumns: new[] { "tenant_id", "company_id", "owner_id", "report_id", "revision" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_report_share_tenant_id_company_id_owner_id_report_id_revisi~",
            schema: "reporting",
            table: "report_share",
            columns: new[] { "tenant_id", "company_id", "owner_id", "report_id", "revision" },
            unique: true,
            filter: "revoked_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_report_share_tenant_id_tenant_wide_published_at",
            schema: "reporting",
            table: "report_share",
            columns: new[] { "tenant_id", "tenant_wide", "published_at" },
            filter: "revoked_at IS NULL");

        const string tenant = "nullif(current_setting('app.tenant_id',true),'')::uuid";
        const string company = "nullif(current_setting('app.company_id',true),'')::uuid";
        const string actor = "nullif(current_setting('app.actor_id',true),'')::uuid";
        const string author = $"tenant_id = {tenant} AND company_id = {company} AND owner_id = {actor}";
        migrationBuilder.Sql($"""
            -- The caller normally sees only one company. Fail closed if the function owner
            -- cannot verify the complete tenant, including companies without a membership.
            CREATE FUNCTION reporting.owns_all_companies(author uuid) RETURNS boolean
            LANGUAGE sql STABLE SECURITY DEFINER SET search_path = pg_catalog, pg_temp SET row_security = off
            AS $body$
                SELECT EXISTS (SELECT 1 FROM identity.company_user me
                    WHERE me.tenant_id = {tenant} AND me.company_id = {company} AND me.user_id = {actor} AND me.active)
                AND EXISTS (SELECT 1 FROM identity.tenant_user t
                    WHERE t.tenant_id = {tenant} AND t.user_id = author AND t.active)
                AND NOT EXISTS (
                    SELECT 1 FROM organization.company c WHERE c.tenant_id = {tenant}
                    AND NOT EXISTS (SELECT 1 FROM identity.company_user u
                        WHERE u.tenant_id = c.tenant_id AND u.company_id = c.id AND u.user_id = author
                        AND u.active AND 'owner' = ANY(u.roles)))
            $body$;
            REVOKE ALL ON FUNCTION reporting.owns_all_companies(uuid) FROM PUBLIC;
            ALTER TABLE reporting.report_share ENABLE ROW LEVEL SECURITY;
            ALTER TABLE reporting.report_share FORCE ROW LEVEL SECURITY;
            CREATE POLICY share_owner ON reporting.report_share FOR SELECT USING ({author});
            CREATE POLICY share_reader ON reporting.report_share FOR SELECT USING (
                tenant_id = {tenant} AND {actor} IS NOT NULL AND revoked_at IS NULL AND
                ((NOT tenant_wide AND company_id = {company}) OR
                 (tenant_wide AND reporting.owns_all_companies(owner_id))));
            CREATE POLICY share_add ON reporting.report_share FOR INSERT WITH CHECK (
                {author} AND revoked_at IS NULL AND (NOT tenant_wide OR reporting.owns_all_companies(owner_id)));
            CREATE POLICY share_revoke ON reporting.report_share FOR UPDATE
                USING ({author} AND revoked_at IS NULL) WITH CHECK ({author} AND revoked_at IS NOT NULL);
            CREATE POLICY published_version ON reporting.report_version FOR SELECT USING (
                tenant_id = {tenant} AND EXISTS (
                    SELECT 1 FROM reporting.report_share s WHERE s.tenant_id = report_version.tenant_id
                    AND s.company_id = report_version.company_id AND s.owner_id = report_version.owner_id
                    AND s.report_id = report_version.report_id AND s.revision = report_version.revision
                    AND s.revoked_at IS NULL AND (s.company_id = {company} OR
                        (s.tenant_wide AND report_version.store_id IS NULL AND reporting.owns_all_companies(s.owner_id)))));
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes report audience policies and publication records.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP POLICY published_version ON reporting.report_version");
        migrationBuilder.DropTable(
            name: "report_share",
            schema: "reporting");
        migrationBuilder.Sql("DROP FUNCTION reporting.owns_all_companies(uuid)");
    }
}
