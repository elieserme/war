using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217030306_AccessManagement : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds role grants, invitations and access management rules.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "disabled",
            schema: "identity",
            table: "store_user",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "ip",
            schema: "identity",
            table: "login_session",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "last_used_at",
            schema: "identity",
            table: "login_session",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.AddColumn<DateTime>(
            name: "started_at",
            schema: "identity",
            table: "login_session",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.AddColumn<string>(
            name: "user_agent",
            schema: "identity",
            table: "login_session",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "commission_percent",
            schema: "identity",
            table: "company_user",
            type: "numeric",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<Guid>(
            name: "default_store_id",
            schema: "identity",
            table: "company_user",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "invalid_before",
            schema: "identity",
            table: "company_user",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "job_title",
            schema: "identity",
            table: "company_user",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "joined_at",
            schema: "identity",
            table: "company_user",
            type: "timestamp with time zone",
            nullable: false,
            defaultValueSql: "now()");

        migrationBuilder.AddColumn<string>(
            name: "locale",
            schema: "identity",
            table: "account",
            type: "text",
            nullable: false,
            defaultValue: "pt-BR");

        migrationBuilder.AddColumn<string>(
            name: "reset_hash",
            schema: "identity",
            table: "account",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "reset_until",
            schema: "identity",
            table: "account",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "invitation",
            schema: "identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                document = table.Column<string>(type: "text", nullable: false),
                trade_name = table.Column<string>(type: "text", nullable: false),
                email = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: true),
                token_hash = table.Column<string>(type: "text", nullable: false),
                role_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                store_ids = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invitation", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_invitation_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "mail_outbox",
            schema: "identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                payload = table.Column<string>(type: "text", nullable: false),
                next_attempt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                sent_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_mail_outbox", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "profile",
            schema: "identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                code = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                description = table.Column<string>(type: "text", nullable: true),
                permission_codes = table.Column<string[]>(type: "text[]", nullable: false),
                archived = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_profile", x => new { x.tenant_id, x.company_id, x.id });
                table.ForeignKey(
                    name: "FK_profile_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_reset_hash",
            schema: "identity",
            table: "account",
            column: "reset_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_invitation_tenant_id_company_id_email",
            schema: "identity",
            table: "invitation",
            columns: new[] { "tenant_id", "company_id", "email" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_invitation_token_hash",
            schema: "identity",
            table: "invitation",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_mail_outbox_next_attempt",
            schema: "identity",
            table: "mail_outbox",
            column: "next_attempt",
            filter: "sent_at IS NULL AND attempts < 6");

        migrationBuilder.CreateIndex(
            name: "IX_profile_tenant_id_company_id_code",
            schema: "identity",
            table: "profile",
            columns: new[] { "tenant_id", "company_id", "code" },
            unique: true);
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "profile", "invitation" })
            migrationBuilder.Sql($"""
                ALTER TABLE identity.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE identity.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY company_scope ON identity.{table} USING ({scope}) WITH CHECK ({scope});
                """);
        migrationBuilder.Sql("""
            CREATE POLICY invitation_preview ON identity.invitation FOR SELECT
                USING (token_hash = nullif(current_setting('app.invitation_hash', true), ''));
            """);
        // The membership directory is opened only by company administration operations.
        foreach (var table in new[] { "company_user", "store_user" })
        {
            const string directory = "current_setting('app.directory', true) = 'on'";
            migrationBuilder.Sql($"""
                CREATE POLICY company_directory ON identity.{table}
                    USING ({scope} AND {directory}) WITH CHECK ({scope} AND {directory});
                """);
        }
    }

    /// <inheritdoc />
    /// <remarks>Removes the access rules and directory records introduced with delegated access.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP POLICY company_directory ON identity.company_user;
            DROP POLICY company_directory ON identity.store_user;
            """);
        migrationBuilder.DropTable(
            name: "invitation",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "mail_outbox",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "profile",
            schema: "identity");

        migrationBuilder.DropIndex(
            name: "IX_account_reset_hash",
            schema: "identity",
            table: "account");

        migrationBuilder.DropColumn(
            name: "disabled",
            schema: "identity",
            table: "store_user");

        migrationBuilder.DropColumn(
            name: "ip",
            schema: "identity",
            table: "login_session");

        migrationBuilder.DropColumn(
            name: "last_used_at",
            schema: "identity",
            table: "login_session");

        migrationBuilder.DropColumn(
            name: "started_at",
            schema: "identity",
            table: "login_session");

        migrationBuilder.DropColumn(
            name: "user_agent",
            schema: "identity",
            table: "login_session");

        migrationBuilder.DropColumn(
            name: "commission_percent",
            schema: "identity",
            table: "company_user");

        migrationBuilder.DropColumn(
            name: "default_store_id",
            schema: "identity",
            table: "company_user");

        migrationBuilder.DropColumn(
            name: "invalid_before",
            schema: "identity",
            table: "company_user");

        migrationBuilder.DropColumn(
            name: "job_title",
            schema: "identity",
            table: "company_user");

        migrationBuilder.DropColumn(
            name: "joined_at",
            schema: "identity",
            table: "company_user");

        migrationBuilder.DropColumn(
            name: "locale",
            schema: "identity",
            table: "account");

        migrationBuilder.DropColumn(
            name: "reset_hash",
            schema: "identity",
            table: "account");

        migrationBuilder.DropColumn(
            name: "reset_until",
            schema: "identity",
            table: "account");
    }
}
