using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215004242_UserMfa : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "totp_enabled_at",
            table: "custom_user",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "totp_last_step",
            table: "custom_user",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<List<string>>(
            name: "totp_recovery_codes",
            table: "custom_user",
            type: "text[]",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.AddColumn<string>(
            name: "totp_secret",
            table: "custom_user",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "totp_enabled_at",
            table: "custom_user");

        migrationBuilder.DropColumn(
            name: "totp_last_step",
            table: "custom_user");

        migrationBuilder.DropColumn(
            name: "totp_recovery_codes",
            table: "custom_user");

        migrationBuilder.DropColumn(
            name: "totp_secret",
            table: "custom_user");
    }
}
