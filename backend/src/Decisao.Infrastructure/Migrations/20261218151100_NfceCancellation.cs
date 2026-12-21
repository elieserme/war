using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261218151100_NfceCancellation : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds tracking for retail cancellation requests and responses.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "cancel_attempts",
            schema: "fiscal",
            table: "dispatch",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "cancel_code",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cancel_digest",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "cancel_next",
            schema: "fiscal",
            table: "dispatch",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cancel_protocol",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cancel_reply",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cancel_status",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "cancel_until",
            schema: "fiscal",
            table: "dispatch",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "cancel_xml",
            schema: "fiscal",
            table: "dispatch",
            type: "text",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_dispatch_tenant_id_company_id_store_id_cancel_next",
            schema: "fiscal",
            table: "dispatch",
            columns: new[] { "tenant_id", "company_id", "store_id", "cancel_next" },
            filter: "cancel_status IN ('pending','lookup')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_cancel_sp65",
            schema: "fiscal",
            table: "dispatch",
            sql: "cancel_attempts BETWEEN 0 AND 8 AND (cancel_status IS NULL OR (authorizer = 'SP65' AND status = 'authorized' AND cancel_status IN ('pending','lookup','cancelled','review','rejected') AND cancel_xml IS NOT NULL AND cancel_digest IS NOT NULL AND cancel_until IS NOT NULL AND cancel_next IS NOT NULL AND (cancel_status <> 'cancelled' OR (cancel_protocol IS NOT NULL AND cancel_reply IS NOT NULL))))");
    }

    /// <inheritdoc />
    /// <remarks>Removes retail cancellation tracking and its indexes.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_dispatch_tenant_id_company_id_store_id_cancel_next",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropCheckConstraint(
            name: "ck_cancel_sp65",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_attempts",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_code",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_digest",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_next",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_protocol",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_reply",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_status",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_until",
            schema: "fiscal",
            table: "dispatch");

        migrationBuilder.DropColumn(
            name: "cancel_xml",
            schema: "fiscal",
            table: "dispatch");
    }
}
