using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Desktop.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class FiscalDocument : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "fiscal_document",
                columns: table => new
                {
                    id = table.Column<string>(type: "TEXT", nullable: false),
                    sale_id = table.Column<string>(type: "TEXT", nullable: false),
                    status = table.Column<string>(type: "TEXT", nullable: false),
                    created_at = table.Column<string>(type: "TEXT", nullable: false),
                    json = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fiscal_document", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_document_sale",
                table: "fiscal_document",
                columns: new[] { "sale_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_fiscal_document_status",
                table: "fiscal_document",
                column: "status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "fiscal_document");
        }
    }
}
