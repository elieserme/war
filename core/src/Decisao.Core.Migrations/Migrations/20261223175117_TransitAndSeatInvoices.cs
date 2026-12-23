using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223175117_TransitAndSeatInvoices : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_transfer_status",
            table: "stock_transfer");

        migrationBuilder.DropIndex(
            name: "uq_invoice_period",
            table: "invoice");

        migrationBuilder.AddColumn<bool>(
            name: "annual_seat",
            table: "invoice",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_transfer_status",
            table: "stock_transfer",
            sql: "(status in ('draft', 'in_transit', 'completed', 'cancelled'))");

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_invoice_id",
            table: "seat_addon",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "uq_invoice_period",
            table: "invoice",
            columns: new[] { "company_id", "period_start" },
            unique: true,
            filter: "not annual_seat and (status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])");

        migrationBuilder.AddForeignKey(
            name: "FK_seat_addon_invoice_invoice_id",
            table: "seat_addon",
            column: "invoice_id",
            principalTable: "invoice",
            principalColumn: "id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_seat_addon_invoice_invoice_id",
            table: "seat_addon");

        migrationBuilder.DropCheckConstraint(
            name: "ck_stock_transfer_status",
            table: "stock_transfer");

        migrationBuilder.DropIndex(
            name: "IX_seat_addon_invoice_id",
            table: "seat_addon");

        migrationBuilder.DropIndex(
            name: "uq_invoice_period",
            table: "invoice");

        migrationBuilder.DropColumn(
            name: "annual_seat",
            table: "invoice");

        migrationBuilder.AddCheckConstraint(
            name: "ck_stock_transfer_status",
            table: "stock_transfer",
            sql: "(status in ('draft', 'completed', 'cancelled'))");

        migrationBuilder.CreateIndex(
            name: "uq_invoice_period",
            table: "invoice",
            columns: new[] { "company_id", "period_start" },
            unique: true,
            filter: "(status)::text = ANY (ARRAY[('open'::character varying)::text, ('paid'::character varying)::text])");
    }
}
