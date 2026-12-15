using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261215012849_DesktopSync : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_sales_order_tenant_id_store_id",
            table: "sales_order");

        migrationBuilder.DropCheckConstraint(
            name: "ck_sales_order_channel",
            table: "sales_order");

        migrationBuilder.AddColumn<bool>(
            name: "late_entry",
            table: "sales_order",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "offline_at",
            table: "sales_order",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "stock_review",
            table: "sales_order",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "late_cash",
            table: "cash_session",
            type: "numeric(15,2)",
            precision: 15,
            scale: 2,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "sync_device",
            columns: table => new
            {
                tenant_id = table.Column<string>(type: "character varying(14)", maxLength: 14, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                user_id = table.Column<Guid>(type: "uuid", nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                platform = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                app_version = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                push_token = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                pending = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                last_seen_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                pushed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_sync_device", x => new { x.tenant_id, x.id });
                table.CheckConstraint("ck_sync_device_pending", "pending >= 0");
                table.CheckConstraint("ck_sync_device_platform", "platform in ('ios', 'android', 'windows')");
                table.ForeignKey(
                    name: "fk_sync_device_tenant_id",
                    column: x => x.tenant_id,
                    principalTable: "company",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_sync_device_user_id",
                    column: x => x.user_id,
                    principalTable: "custom_user",
                    principalColumn: "id");
            });

        migrationBuilder.CreateIndex(
            name: "ix_stock_balance_sync",
            table: "stock_balance",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_service_order_sync",
            table: "service_order",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_stock_review",
            table: "sales_order",
            columns: new[] { "tenant_id", "store_id" },
            filter: "stock_review");

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_sync",
            table: "sales_order",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.AddCheckConstraint(
            name: "ck_sales_order_channel",
            table: "sales_order",
            sql: "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field', 'desktop')");

        migrationBuilder.CreateIndex(
            name: "ix_product_sync",
            table: "product",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_partner_sync",
            table: "partner",
            columns: new[] { "tenant_id", "updated_at", "id" });

        migrationBuilder.CreateIndex(
            name: "ix_audit_record_sync_delete",
            table: "audit_record",
            columns: new[] { "tenant_id", "revision_id" },
            filter: "rev_type = 2");

        migrationBuilder.CreateIndex(
            name: "ix_sync_device_user_id",
            table: "sync_device",
            columns: new[] { "tenant_id", "user_id" });

        migrationBuilder.CreateIndex(
            name: "ix_sync_device_user_id1",
            table: "sync_device",
            column: "user_id");

        migrationBuilder.CreateIndex(
            name: "uq_sync_device_number",
            table: "sync_device",
            columns: new[] { "tenant_id", "number" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "sync_device");

        migrationBuilder.DropIndex(
            name: "ix_stock_balance_sync",
            table: "stock_balance");

        migrationBuilder.DropIndex(
            name: "ix_service_order_sync",
            table: "service_order");

        migrationBuilder.DropIndex(
            name: "ix_sales_order_stock_review",
            table: "sales_order");

        migrationBuilder.DropIndex(
            name: "ix_sales_order_sync",
            table: "sales_order");

        migrationBuilder.DropCheckConstraint(
            name: "ck_sales_order_channel",
            table: "sales_order");

        migrationBuilder.DropIndex(
            name: "ix_product_sync",
            table: "product");

        migrationBuilder.DropIndex(
            name: "ix_partner_sync",
            table: "partner");

        migrationBuilder.DropIndex(
            name: "ix_audit_record_sync_delete",
            table: "audit_record");

        migrationBuilder.DropColumn(
            name: "late_entry",
            table: "sales_order");

        migrationBuilder.DropColumn(
            name: "offline_at",
            table: "sales_order");

        migrationBuilder.DropColumn(
            name: "stock_review",
            table: "sales_order");

        migrationBuilder.DropColumn(
            name: "late_cash",
            table: "cash_session");

        migrationBuilder.CreateIndex(
            name: "ix_sales_order_tenant_id_store_id",
            table: "sales_order",
            columns: new[] { "tenant_id", "store_id" });

        migrationBuilder.AddCheckConstraint(
            name: "ck_sales_order_channel",
            table: "sales_order",
            sql: "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')");
    }
}
