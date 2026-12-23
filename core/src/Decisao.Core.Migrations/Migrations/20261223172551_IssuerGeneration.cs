using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223172551_IssuerGeneration : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "sync_generation",
            table: "fiscal_issuer",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "sync_generation",
            table: "fiscal_issuer");
    }
}
