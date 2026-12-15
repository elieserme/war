using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CompletedSalesIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_sales_order_completed_at",
                table: "sales_order",
                columns: new[] { "tenant_id", "completed_at" },
                filter: "status = 'completed'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_sales_order_completed_at",
                table: "sales_order");
        }
    }
}
