using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215004755_CompanySettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "cnae",
            table: "company",
            type: "character varying(7)",
            maxLength: 7,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "municipal_registration",
            table: "company",
            type: "character varying(50)",
            maxLength: 50,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "settings",
            table: "company",
            type: "jsonb",
            nullable: false,
            defaultValueSql: "'{}'");

        migrationBuilder.AddColumn<string>(
            name: "website",
            table: "company",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "cnae",
            table: "company");

        migrationBuilder.DropColumn(
            name: "municipal_registration",
            table: "company");

        migrationBuilder.DropColumn(
            name: "settings",
            table: "company");

        migrationBuilder.DropColumn(
            name: "website",
            table: "company");
    }
}
