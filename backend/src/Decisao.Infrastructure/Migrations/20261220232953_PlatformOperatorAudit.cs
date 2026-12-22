using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261220232953_PlatformOperatorAudit : Migration
{
    /// <inheritdoc />
    /// <remarks>Extends audit constraints for changes to other platform operators.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit");

        migrationBuilder.AddCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit",
            sql: "(action = 'factor_reset' AND administrator_id IS NOT NULL AND administrator_id <> account_id\r\n    AND reason IS NOT NULL AND length(btrim(reason)) BETWEEN 1 AND 500)\r\nOR (action IN ('operator_created','operator_blocked','operator_unblocked')\r\n    AND administrator_id IS NOT NULL AND administrator_id <> account_id AND reason IS NULL)\r\nOR (action NOT IN ('factor_reset','operator_created','operator_blocked','operator_unblocked')\r\n    AND administrator_id IS NULL AND reason IS NULL)");
    }

    /// <inheritdoc />
    /// <remarks>Restores the earlier set of permitted operator audit actions.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit");

        migrationBuilder.AddCheckConstraint(
            name: "ck_platform_reset",
            schema: "platform",
            table: "audit",
            sql: "(action = 'factor_reset' AND administrator_id IS NOT NULL AND administrator_id <> account_id AND reason IS NOT NULL AND length(btrim(reason)) BETWEEN 1 AND 500) OR (action <> 'factor_reset' AND administrator_id IS NULL AND reason IS NULL)");
    }
}
