using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261222164324_CompletedSalesByStoreDate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_sale_completed_by_store_date",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "store_id", "issue_date" },
            filter: "status = 'completed' AND service_order_id IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_sale_completed_by_store_date",
            schema: "sales",
            table: "sale");
    }
}
