using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222162505_CatalogRecovery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "uq_color_name",
            table: "color");

        migrationBuilder.DropIndex(
            name: "uq_brand_name",
            table: "brand");

        migrationBuilder.AddColumn<long>(
            name: "position",
            table: "brand_model",
            type: "bigint",
            nullable: false,
            defaultValue: 0L)
            .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn);

        migrationBuilder.CreateIndex(
            name: "uq_color_name",
            table: "color",
            columns: new[] { "tenant_id", "name" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_brand_name",
            table: "brand",
            columns: new[] { "tenant_id", "name" },
            unique: true,
            filter: "deleted_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "uq_color_name",
            table: "color");

        migrationBuilder.DropIndex(
            name: "uq_brand_name",
            table: "brand");

        migrationBuilder.DropColumn(
            name: "position",
            table: "brand_model");

        migrationBuilder.CreateIndex(
            name: "uq_color_name",
            table: "color",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_brand_name",
            table: "brand",
            columns: new[] { "tenant_id", "name" },
            unique: true);
    }
}
