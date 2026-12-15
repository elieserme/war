using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215023548_ListIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_occurred_at",
            table: "stock_movement",
            columns: new[] { "tenant_id", "occurred_at", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_attendant_id",
            table: "service_order",
            columns: new[] { "tenant_id", "attendant_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_quote_valid_until",
            table: "sales_order",
            columns: new[] { "tenant_id", "valid_until" },
            filter: "status = 'quote'");

        migrationBuilder.CreateIndex(
            name: "ix_financial_transaction_date",
            table: "financial_transaction",
            columns: new[] { "tenant_id", "transaction_date", "id" },
            descending: new[] { false, true, true });

        migrationBuilder.CreateIndex(
            name: "ix_cash_session_sync",
            table: "cash_session",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_trash",
            table: "audit_record",
            columns: new[] { "tenant_id", "entity_type", "revision_id" },
            descending: new[] { false, false, true },
            filter: "rev_type = 2");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_stock_movement_occurred_at",
            table: "stock_movement");

        migrationBuilder.DropIndex(
            name: "ix_service_order_attendant_id",
            table: "service_order");

        migrationBuilder.DropIndex(
            name: "ix_sales_order_quote_valid_until",
            table: "sales_order");

        migrationBuilder.DropIndex(
            name: "ix_financial_transaction_date",
            table: "financial_transaction");

        migrationBuilder.DropIndex(
            name: "ix_cash_session_sync",
            table: "cash_session");

        migrationBuilder.DropIndex(
            name: "ix_audit_record_trash",
            table: "audit_record");
    }
}
