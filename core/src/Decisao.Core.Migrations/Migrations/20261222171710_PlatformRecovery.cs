using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222171710_PlatformRecovery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "mfa_challenge",
            table: "platform_account",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "pending_totp_secret",
            table: "platform_account",
            type: "character varying(255)",
            nullable: true);

        migrationBuilder.AddColumn<string[]>(
            name: "totp_recovery_codes",
            table: "platform_account",
            type: "text[]",
            nullable: false,
            defaultValueSql: "('{}')");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "mfa_challenge",
            table: "platform_account");

        migrationBuilder.DropColumn(
            name: "pending_totp_secret",
            table: "platform_account");

        migrationBuilder.DropColumn(
            name: "totp_recovery_codes",
            table: "platform_account");
    }
}
