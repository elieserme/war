using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Infrastructure.Migrations;

/// <inheritdoc />
public partial class _20261219185939_SaleProvisionalCode : Migration
{
    /// <inheritdoc />
    /// <remarks>Keeps the terminal's provisional sale reference after synchronization.</remarks>
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "provisional_code",
            schema: "sales",
            table: "sale",
            type: "text",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_sale_tenant_id_company_id_provisional_code_store_id",
            schema: "sales",
            table: "sale",
            columns: new[] { "tenant_id", "company_id", "provisional_code", "store_id" },
            filter: "provisional_code IS NOT NULL");
    }

    /// <inheritdoc />
    /// <remarks>Removes the index and storage for provisional references.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_sale_tenant_id_company_id_provisional_code_store_id",
            schema: "sales",
            table: "sale");

        migrationBuilder.DropColumn(
            name: "provisional_code",
            schema: "sales",
            table: "sale");
    }
}
