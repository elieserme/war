using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Desktop.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class OutboxEntityIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_outbox_entity",
                table: "outbox",
                columns: new[] { "entity_id", "status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_outbox_entity",
                table: "outbox");
        }
    }
}
