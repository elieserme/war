using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261217024527_Identity : Migration
{
    /// <inheritdoc />
    /// <remarks>Introduces company identities and authentication storage.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "identity");

        migrationBuilder.CreateTable(
            name: "account",
            schema: "identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                email = table.Column<string>(type: "text", nullable: false),
                phone = table.Column<string>(type: "text", nullable: true),
                password_hash = table.Column<string>(type: "text", nullable: false),
                accepted_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                failures = table.Column<int>(type: "integer", nullable: false),
                locked_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                protected_secret = table.Column<string>(type: "text", nullable: true),
                enabled_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                setup_expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                last_step = table.Column<long>(type: "bigint", nullable: false),
                recovery = table.Column<List<string>>(type: "text[]", nullable: false),
                challenge_hash = table.Column<string>(type: "text", nullable: true),
                challenge_expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                challenge_company = table.Column<Guid>(type: "uuid", nullable: true),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "registration",
            schema: "identity",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                details = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_registration", x => new { x.tenant_id, x.company_id });
                table.ForeignKey(
                    name: "FK_registration_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tenant_user",
            schema: "identity",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tenant_user", x => new { x.user_id, x.tenant_id });
                table.ForeignKey(
                    name: "FK_tenant_user_account_user_id",
                    column: x => x.user_id,
                    principalSchema: "identity",
                    principalTable: "account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_tenant_user_tenant_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "saas",
                    principalTable: "tenant",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "company_user",
            schema: "identity",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                document = table.Column<string>(type: "text", nullable: false),
                trade_name = table.Column<string>(type: "text", nullable: false),
                roles = table.Column<string[]>(type: "text[]", nullable: false),
                permissions = table.Column<string[]>(type: "text[]", nullable: false),
                all_stores = table.Column<bool>(type: "boolean", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_company_user", x => new { x.user_id, x.tenant_id, x.company_id });
                table.ForeignKey(
                    name: "FK_company_user_company_tenant_id_company_id",
                    columns: x => new { x.tenant_id, x.company_id },
                    principalSchema: "organization",
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_company_user_tenant_user_user_id_tenant_id",
                    columns: x => new { x.user_id, x.tenant_id },
                    principalSchema: "identity",
                    principalTable: "tenant_user",
                    principalColumns: new[] { "user_id", "tenant_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "login_session",
            schema: "identity",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                family_id = table.Column<Guid>(type: "uuid", nullable: false),
                refresh_hash = table.Column<string>(type: "text", nullable: false),
                expires = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked = table.Column<bool>(type: "boolean", nullable: false),
                xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_login_session", x => x.id);
                table.ForeignKey(
                    name: "FK_login_session_company_user_user_id_tenant_id_company_id",
                    columns: x => new { x.user_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "store_user",
            schema: "identity",
            columns: table => new
            {
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_id = table.Column<Guid>(type: "uuid", nullable: false),
                store_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_store_user", x => new { x.user_id, x.tenant_id, x.company_id, x.store_id });
                table.ForeignKey(
                    name: "FK_store_user_company_user_user_id_tenant_id_company_id",
                    columns: x => new { x.user_id, x.tenant_id, x.company_id },
                    principalSchema: "identity",
                    principalTable: "company_user",
                    principalColumns: new[] { "user_id", "tenant_id", "company_id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_store_user_store_tenant_id_company_id_store_id",
                    columns: x => new { x.tenant_id, x.company_id, x.store_id },
                    principalSchema: "organization",
                    principalTable: "store",
                    principalColumns: new[] { "tenant_id", "company_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_challenge_hash",
            schema: "identity",
            table: "account",
            column: "challenge_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_account_email",
            schema: "identity",
            table: "account",
            column: "email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_company_user_tenant_id_company_id",
            schema: "identity",
            table: "company_user",
            columns: new[] { "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "IX_company_user_user_id_document",
            schema: "identity",
            table: "company_user",
            columns: new[] { "user_id", "document" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_login_session_refresh_hash",
            schema: "identity",
            table: "login_session",
            column: "refresh_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_login_session_user_id_family_id",
            schema: "identity",
            table: "login_session",
            columns: new[] { "user_id", "family_id" });

        migrationBuilder.CreateIndex(
            name: "IX_login_session_user_id_tenant_id_company_id",
            schema: "identity",
            table: "login_session",
            columns: new[] { "user_id", "tenant_id", "company_id" });

        migrationBuilder.CreateIndex(
            name: "IX_store_user_tenant_id_company_id_store_id",
            schema: "identity",
            table: "store_user",
            columns: new[] { "tenant_id", "company_id", "store_id" });

        migrationBuilder.CreateIndex(
            name: "IX_tenant_user_tenant_id",
            schema: "identity",
            table: "tenant_user",
            column: "tenant_id");

        const string actor = "user_id = nullif(current_setting('app.actor_id', true), '')::uuid";
        const string scope = "tenant_id = nullif(current_setting('app.tenant_id', true), '')::uuid AND company_id = nullif(current_setting('app.company_id', true), '')::uuid";
        foreach (var table in new[] { "tenant_user", "company_user", "store_user", "registration" })
        {
            var predicate = table == "registration" ? scope : actor;
            migrationBuilder.Sql($"""
                ALTER TABLE identity.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE identity.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY identity_scope ON identity.{table}
                    USING ({predicate}) WITH CHECK ({predicate});
                """);
        }

        migrationBuilder.Sql($"""
            ALTER TABLE identity.login_session ENABLE ROW LEVEL SECURITY;
            ALTER TABLE identity.login_session FORCE ROW LEVEL SECURITY;
            CREATE POLICY sessions_by_actor ON identity.login_session
                USING ({actor}) WITH CHECK ({actor});
            CREATE POLICY refresh_lookup ON identity.login_session FOR SELECT
                USING (refresh_hash = nullif(current_setting('app.refresh_hash', true), ''));
            """);
    }

    /// <inheritdoc />
    /// <remarks>Removes the identity tables and their stored account data.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "login_session",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "registration",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "store_user",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "company_user",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "tenant_user",
            schema: "identity");

        migrationBuilder.DropTable(
            name: "account",
            schema: "identity");
    }
}
