using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215003605_StoreDetails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "city",
            table: "store",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "city_ibge_code",
            table: "store",
            type: "character varying(7)",
            maxLength: 7,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "complement",
            table: "store",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "district",
            table: "store",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "email",
            table: "store",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "image_path",
            table: "store",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "is_headquarters",
            table: "store",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "number",
            table: "store",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "opening_hours",
            table: "store",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "phone",
            table: "store",
            type: "character varying(20)",
            maxLength: 20,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "state",
            table: "store",
            type: "character varying(2)",
            maxLength: 2,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "state_registration",
            table: "store",
            type: "character varying(30)",
            maxLength: 30,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "street",
            table: "store",
            type: "character varying(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "zip_code",
            table: "store",
            type: "character varying(8)",
            maxLength: 8,
            nullable: true);

        // The first store of each company is its headquarters
        migrationBuilder.Sql("""
            update store set is_headquarters = true where id in
              (select distinct on (tenant_id) id from store order by tenant_id, created_at nulls first, id)
            """);

        migrationBuilder.CreateIndex(
            name: "uq_store_headquarters",
            table: "store",
            column: "tenant_id",
            unique: true,
            filter: "is_headquarters");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "uq_store_headquarters",
            table: "store");

        migrationBuilder.DropColumn(
            name: "city",
            table: "store");

        migrationBuilder.DropColumn(
            name: "city_ibge_code",
            table: "store");

        migrationBuilder.DropColumn(
            name: "complement",
            table: "store");

        migrationBuilder.DropColumn(
            name: "district",
            table: "store");

        migrationBuilder.DropColumn(
            name: "email",
            table: "store");

        migrationBuilder.DropColumn(
            name: "image_path",
            table: "store");

        migrationBuilder.DropColumn(
            name: "is_headquarters",
            table: "store");

        migrationBuilder.DropColumn(
            name: "number",
            table: "store");

        migrationBuilder.DropColumn(
            name: "opening_hours",
            table: "store");

        migrationBuilder.DropColumn(
            name: "phone",
            table: "store");

        migrationBuilder.DropColumn(
            name: "state",
            table: "store");

        migrationBuilder.DropColumn(
            name: "state_registration",
            table: "store");

        migrationBuilder.DropColumn(
            name: "street",
            table: "store");

        migrationBuilder.DropColumn(
            name: "zip_code",
            table: "store");
    }
}
