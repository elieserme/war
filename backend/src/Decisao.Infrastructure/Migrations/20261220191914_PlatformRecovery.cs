using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220191914_PlatformRecovery : Migration
{
    /// <inheritdoc />
    /// <remarks>Adds recovery state for platform second factors.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "administrator_id",
            schema: "platform",
            table: "audit",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "reason",
            schema: "platform",
            table: "audit",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<List<string>>(
            name: "recovery",
            schema: "platform",
            table: "account",
            type: "text[]",
            nullable: false,
            defaultValueSql: "ARRAY[]::text[]");

        migrationBuilder.AddColumn<bool>(
            name: "recovery_required",
            schema: "platform",
            table: "account",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_audit_administrator_id",
            schema: "platform",
            table: "audit",
            column: "administrator_id");

        migrationBuilder.AddCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit",
            sql: "(action = 'factor_reset' AND administrator_id IS NOT NULL AND administrator_id <> account_id AND reason IS NOT NULL AND length(btrim(reason)) BETWEEN 1 AND 500) OR (action <> 'factor_reset' AND administrator_id IS NULL AND reason IS NULL)");

        migrationBuilder.AddForeignKey(
            name: "FK_audit_account_administrator_id",
            schema: "platform",
            table: "audit",
            column: "administrator_id",
            principalSchema: "platform",
            principalTable: "account",
            principalColumn: "id",
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    /// <remarks>Removes the additional operator recovery state and references.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_audit_account_administrator_id",
            schema: "platform",
            table: "audit");

        migrationBuilder.DropIndex(
            name: "IX_audit_administrator_id",
            schema: "platform",
            table: "audit");

        migrationBuilder.DropCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit");

        migrationBuilder.DropColumn(
            name: "administrator_id",
            schema: "platform",
            table: "audit");

        migrationBuilder.DropColumn(
            name: "reason",
            schema: "platform",
            table: "audit");

        migrationBuilder.DropColumn(
            name: "recovery",
            schema: "platform",
            table: "account");

        migrationBuilder.DropColumn(
            name: "recovery_required",
            schema: "platform",
            table: "account");
    }
}
