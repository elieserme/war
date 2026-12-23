using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223144430_NfceDispatchStatus : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "cancel_protocol",
            table: "nfce_dispatch",
            type: "character varying(17)",
            maxLength: 17,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "checked_at",
            table: "nfce_dispatch",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "protocol",
            table: "nfce_dispatch",
            type: "character varying(17)",
            maxLength: 17,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "service_code",
            table: "nfce_dispatch",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "cancel_protocol",
            table: "nfce_dispatch");

        migrationBuilder.DropColumn(
            name: "checked_at",
            table: "nfce_dispatch");

        migrationBuilder.DropColumn(
            name: "protocol",
            table: "nfce_dispatch");

        migrationBuilder.DropColumn(
            name: "service_code",
            table: "nfce_dispatch");
    }
}
