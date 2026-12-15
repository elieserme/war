using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215201936_StockTracking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "lots",
            table: "stock_transfer_item",
            type: "jsonb",
            nullable: false,
            defaultValueSql: "'[]'");

        migrationBuilder.AddColumn<string>(
            name: "lots",
            table: "service_order_item",
            type: "jsonb",
            nullable: false,
            defaultValueSql: "'[]'");

        migrationBuilder.AddColumn<string>(
            name: "lots",
            table: "sales_order_item",
            type: "jsonb",
            nullable: false,
            defaultValueSql: "'[]'");

        migrationBuilder.AddColumn<string>(
            name: "lots",
            table: "purchase_receipt_item",
            type: "jsonb",
            nullable: false,
            defaultValueSql: "'[]'");

        migrationBuilder.AddColumn<string>(
            name: "tracking",
            table: "product",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: "none");

        migrationBuilder.CreateTable(
            name: "stock_lot",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                code = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                expiration_date = table.Column<DateOnly>(type: "date", nullable: true),
                manufacturing_date = table.Column<DateOnly>(type: "date", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: true),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_lot", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_lot_kind", "kind in ('serial', 'lot')");
                table.ForeignKey(
                    name: "fk_stock_lot_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "stock_lot_balance",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                product_id = table.Column<Guid>(type: "uuid", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false),
                updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_lot_balance", x => new { x.tenant_id, x.id });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_lot_id",
                    columns: x => new { x.tenant_id, x.lot_id },
                    principalTable: "stock_lot",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_product_id",
                    columns: x => new { x.tenant_id, x.product_id },
                    principalTable: "product",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_lot_balance_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_stock_lot_balance_warehouse_id",
                    columns: x => new { x.tenant_id, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "tenant_id", "id" });
            });

        migrationBuilder.CreateTable(
            name: "stock_movement_lot",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                lot_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(15,4)", precision: 15, scale: 4, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_movement_lot", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_stock_movement_lot_quantity", "quantity > 0");
                table.ForeignKey(
                    name: "fk_stock_movement_lot_lot_id",
                    columns: x => new { x.tenant_id, x.lot_id },
                    principalTable: "stock_lot",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_lot_movement_id",
                    columns: x => new { x.tenant_id, x.movement_id },
                    principalTable: "stock_movement",
                    principalColumns: new[] { "tenant_id", "id" });
                table.ForeignKey(
                    name: "fk_stock_movement_lot_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_product_tracking",
            table: "product",
            sql: "tracking in ('none', 'serial', 'lot')");

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_code",
            table: "stock_lot",
            columns: new[] { "tenant_id", "code" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_expiration_date",
            table: "stock_lot",
            columns: new[] { "tenant_id", "expiration_date" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_lot_product_id_code",
            table: "stock_lot",
            columns: new[] { "tenant_id", "product_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_balance_product_id_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "product_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_lot_balance_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "uq_stock_lot_balance_lot_id_warehouse_id",
            table: "stock_lot_balance",
            columns: new[] { "tenant_id", "lot_id", "warehouse_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_lot_lot_id",
            table: "stock_movement_lot",
            columns: new[] { "tenant_id", "lot_id" });

        migrationBuilder.CreateIndex(
            name: "ix_stock_movement_lot_movement_id",
            table: "stock_movement_lot",
            columns: new[] { "tenant_id", "movement_id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "stock_lot_balance");

        migrationBuilder.DropTable(
            name: "stock_movement_lot");

        migrationBuilder.DropTable(
            name: "stock_lot");

        migrationBuilder.DropCheckConstraint(
            name: "ck_product_tracking",
            table: "product");

        migrationBuilder.DropColumn(
            name: "lots",
            table: "stock_transfer_item");

        migrationBuilder.DropColumn(
            name: "lots",
            table: "service_order_item");

        migrationBuilder.DropColumn(
            name: "lots",
            table: "sales_order_item");

        migrationBuilder.DropColumn(
            name: "lots",
            table: "purchase_receipt_item");

        migrationBuilder.DropColumn(
            name: "tracking",
            table: "product");
    }
}
