using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261223174927_ClientFlows : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_inventory_count_status",
            table: "inventory_count");

        migrationBuilder.AddColumn<decimal>(
            name: "dispatch_cost",
            table: "stock_transfer_item",
            type: "numeric(15,4)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "lost",
            table: "stock_transfer_item",
            type: "numeric(15,4)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "received",
            table: "stock_transfer_item",
            type: "numeric(15,4)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "returned_quantity",
            table: "sales_order_item",
            type: "numeric(15,4)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "returned_amount",
            table: "sales_order",
            type: "numeric(15,2)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<bool>(
            name: "blind",
            table: "inventory_count",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "annual_seat_cycle",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ends_on = table.Column<DateOnly>(type: "date", nullable: false),
                starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                unit_price = table.Column<decimal>(type: "numeric(15,2)", precision: 15, scale: 2, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_annual_seat_cycle", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_seat_cycle", "starts_on < ends_on and unit_price >= 0");
                table.ForeignKey(
                    name: "fk_annual_seat_cycle_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
            });

        migrationBuilder.CreateTable(
            name: "operation_receipt",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "text", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "text", nullable: false),
                request_hash = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_operation_receipt", x => new { x.tenant_id, x.company_uuid, x.id });
                table.ForeignKey(
                    name: "fk_operation_receipt_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
            });

        migrationBuilder.CreateTable(
            name: "stock_reservation",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "jsonb", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                status = table.Column<string>(type: "text", nullable: false),
                warehouse_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_stock_reservation", x => new { x.tenant_id, x.company_uuid, x.id });
                table.ForeignKey(
                    name: "FK_stock_reservation_warehouse_company_uuid_warehouse_id",
                    columns: x => new { x.company_uuid, x.warehouse_id },
                    principalTable: "warehouse",
                    principalColumns: new[] { "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_stock_reservation_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
            });

        migrationBuilder.CreateTable(
            name: "seat_addon",
            columns: table => new
            {
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                company_uuid = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                cycle_id = table.Column<Guid>(type: "uuid", nullable: false),
                deleted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                quantity = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_seat_addon", x => new { x.tenant_id, x.company_uuid, x.id });
                table.CheckConstraint("ck_seat_quantity", "quantity > 0");
                table.ForeignKey(
                    name: "FK_seat_addon_annual_seat_cycle_tenant_id_company_uuid_cycle_id",
                    columns: x => new { x.tenant_id, x.company_uuid, x.cycle_id },
                    principalTable: "annual_seat_cycle",
                    principalColumns: new[] { "tenant_id", "company_uuid", "id" });
                table.ForeignKey(
                    name: "fk_seat_addon_company",
                    columns: x => new { x.tenant_id, x.company_uuid },
                    principalTable: "company",
                    principalColumns: new[] { "tenant_id", "company_uuid" });
            });

        migrationBuilder.AddCheckConstraint(
            name: "ck_inventory_count_status",
            table: "inventory_count",
            sql: "(status in ('open', 'counting', 'pending_approval', 'closed', 'cancelled'))");

        migrationBuilder.CreateIndex(
            name: "IX_annual_seat_cycle_tenant_id_starts_on",
            table: "annual_seat_cycle",
            columns: new[] { "tenant_id", "starts_on" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_operation_receipt_tenant_id_company_uuid_kind_document_id_c~",
            table: "operation_receipt",
            columns: new[] { "tenant_id", "company_uuid", "kind", "document_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_tenant_id_company_uuid_created_at_id",
            table: "seat_addon",
            columns: new[] { "tenant_id", "company_uuid", "created_at", "id" });

        migrationBuilder.CreateIndex(
            name: "IX_seat_addon_tenant_id_company_uuid_cycle_id",
            table: "seat_addon",
            columns: new[] { "tenant_id", "company_uuid", "cycle_id" });

        migrationBuilder.CreateIndex(
            name: "IX_stock_reservation_company_uuid_warehouse_id",
            table: "stock_reservation",
            columns: new[] { "company_uuid", "warehouse_id" });

        migrationBuilder.CreateIndex(
            name: "IX_stock_reservation_tenant_id_company_uuid_status_created_at",
            table: "stock_reservation",
            columns: new[] { "tenant_id", "company_uuid", "status", "created_at" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "operation_receipt");

        migrationBuilder.DropTable(
            name: "seat_addon");

        migrationBuilder.DropTable(
            name: "stock_reservation");

        migrationBuilder.DropTable(
            name: "annual_seat_cycle");

        migrationBuilder.DropCheckConstraint(
            name: "ck_inventory_count_status",
            table: "inventory_count");

        migrationBuilder.DropColumn(
            name: "dispatch_cost",
            table: "stock_transfer_item");

        migrationBuilder.DropColumn(
            name: "lost",
            table: "stock_transfer_item");

        migrationBuilder.DropColumn(
            name: "received",
            table: "stock_transfer_item");

        migrationBuilder.DropColumn(
            name: "returned_quantity",
            table: "sales_order_item");

        migrationBuilder.DropColumn(
            name: "returned_amount",
            table: "sales_order");

        migrationBuilder.DropColumn(
            name: "blind",
            table: "inventory_count");

        migrationBuilder.AddCheckConstraint(
            name: "ck_inventory_count_status",
            table: "inventory_count",
            sql: "(status in ('open', 'counting', 'closed', 'cancelled'))");
    }
}
