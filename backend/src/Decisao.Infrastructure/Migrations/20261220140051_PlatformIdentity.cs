using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220140051_PlatformIdentity : Migration
{
    /// <inheritdoc />
    /// <remarks>Separates platform operator accounts and sessions from tenant identity.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "platform");

        migrationBuilder.CreateTable(
            name: "account",
            schema: "platform",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "text", nullable: false),
                name = table.Column<string>(type: "text", nullable: false),
                password_hash = table.Column<string>(type: "text", nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                last_login_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                protected_secret = table.Column<string>(type: "text", nullable: true),
                last_step = table.Column<long>(type: "bigint", nullable: false),
                challenge_hash = table.Column<string>(type: "text", nullable: true),
                challenge_expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                failures = table.Column<int>(type: "integer", nullable: false),
                locked_until = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_account", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "audit",
            schema: "platform",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                action = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_audit", x => x.id);
                table.ForeignKey(
                    name: "FK_audit_account_account_id",
                    column: x => x.account_id,
                    principalSchema: "platform",
                    principalTable: "account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "session",
            schema: "platform",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                account_id = table.Column<Guid>(type: "uuid", nullable: false),
                family_id = table.Column<Guid>(type: "uuid", nullable: false),
                access_hash = table.Column<string>(type: "text", nullable: false),
                refresh_hash = table.Column<string>(type: "text", nullable: false),
                access_expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_session", x => x.id);
                table.ForeignKey(
                    name: "FK_session_account_account_id",
                    column: x => x.account_id,
                    principalSchema: "platform",
                    principalTable: "account",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_account_challenge_hash1",
            schema: "platform",
            table: "account",
            column: "challenge_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_account_email1",
            schema: "platform",
            table: "account",
            column: "email",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_audit_account_id_created_at",
            schema: "platform",
            table: "audit",
            columns: new[] { "account_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_session_access_hash",
            schema: "platform",
            table: "session",
            column: "access_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_session_account_id_family_id",
            schema: "platform",
            table: "session",
            columns: new[] { "account_id", "family_id" });

        migrationBuilder.CreateIndex(
            name: "IX_session_refresh_hash",
            schema: "platform",
            table: "session",
            column: "refresh_hash",
            unique: true);
        foreach (var table in new[] { "account", "session", "audit" })
        {
            migrationBuilder.Sql($"""
                ALTER TABLE platform.{table} ENABLE ROW LEVEL SECURITY;
                ALTER TABLE platform.{table} FORCE ROW LEVEL SECURITY;
                CREATE POLICY platform_scope ON platform.{table}
                    USING (current_setting('app.platform_identity', true) = 'on')
                    WITH CHECK (current_setting('app.platform_identity', true) = 'on');
                """);
        }
    }

    /// <inheritdoc />
    /// <remarks>Drops platform operator credentials, sessions and their audit records.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "audit",
            schema: "platform");

        migrationBuilder.DropTable(
            name: "session",
            schema: "platform");

        migrationBuilder.DropTable(
            name: "account",
            schema: "platform");
    }
}
