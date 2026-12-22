using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Core.Migrations.Migrations;

/// <inheritdoc />
public partial class _20261222180557_LogicalRecovery : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        AddRecovery(migrationBuilder);
        migrationBuilder.DropIndex(
            name: "uq_warehouse_code",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "uq_warehouse_default",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "uq_unit_code",
            table: "unit");

        migrationBuilder.DropIndex(
            name: "uq_store_headquarters",
            table: "store");

        migrationBuilder.DropIndex(
            name: "uq_store_name",
            table: "store");

        migrationBuilder.DropIndex(
            name: "uq_role_code",
            table: "role");

        migrationBuilder.DropIndex(
            name: "uq_purchase_receipt_invoice_key",
            table: "purchase_receipt");

        migrationBuilder.DropIndex(
            name: "uq_product_category_slug",
            table: "product_category");

        migrationBuilder.DropIndex(
            name: "uq_product_barcode",
            table: "product");

        migrationBuilder.DropIndex(
            name: "uq_product_sku",
            table: "product");

        migrationBuilder.DropIndex(
            name: "uq_partner_document",
            table: "partner");

        migrationBuilder.DropIndex(
            name: "uq_inventory_count_item_count_product",
            table: "inventory_count_item");

        migrationBuilder.DropIndex(
            name: "uq_contract_template_kind",
            table: "contract_template");

        migrationBuilder.DropIndex(
            name: "uq_brand_model_name_brand_id",
            table: "brand_model");

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_code",
            table: "warehouse",
            columns: new[] { "tenant_id", "code" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_default",
            table: "warehouse",
            columns: new[] { "tenant_id", "store_id" },
            unique: true,
            filter: "is_default AND deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_unit_code",
            table: "unit",
            columns: new[] { "tenant_id", "code" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_store_headquarters",
            table: "store",
            column: "tenant_id",
            unique: true,
            filter: "is_headquarters AND deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_store_name",
            table: "store",
            columns: new[] { "tenant_id", "name" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_role_code",
            table: "role",
            columns: new[] { "tenant_id", "code" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_purchase_receipt_invoice_key",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "invoice_key" },
            unique: true,
            filter: "invoice_key is not null and status <> 'cancelled' AND deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_product_category_slug",
            table: "product_category",
            columns: new[] { "tenant_id", "slug" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_product_barcode",
            table: "product",
            columns: new[] { "tenant_id", "barcode" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_product_sku",
            table: "product",
            columns: new[] { "tenant_id", "sku" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_partner_document",
            table: "partner",
            columns: new[] { "tenant_id", "document" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_inventory_count_item_count_product",
            table: "inventory_count_item",
            columns: new[] { "tenant_id", "inventory_count_id", "product_id" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_contract_template_kind",
            table: "contract_template",
            columns: new[] { "tenant_id", "kind" },
            unique: true,
            filter: "deleted_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_brand_model_name_brand_id",
            table: "brand_model",
            columns: new[] { "tenant_id", "name", "brand_id" },
            unique: true,
            filter: "deleted_at IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        DropRecovery(migrationBuilder);
        migrationBuilder.DropIndex(
            name: "uq_warehouse_code",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "uq_warehouse_default",
            table: "warehouse");

        migrationBuilder.DropIndex(
            name: "uq_unit_code",
            table: "unit");

        migrationBuilder.DropIndex(
            name: "uq_store_headquarters",
            table: "store");

        migrationBuilder.DropIndex(
            name: "uq_store_name",
            table: "store");

        migrationBuilder.DropIndex(
            name: "uq_role_code",
            table: "role");

        migrationBuilder.DropIndex(
            name: "uq_purchase_receipt_invoice_key",
            table: "purchase_receipt");

        migrationBuilder.DropIndex(
            name: "uq_product_category_slug",
            table: "product_category");

        migrationBuilder.DropIndex(
            name: "uq_product_barcode",
            table: "product");

        migrationBuilder.DropIndex(
            name: "uq_product_sku",
            table: "product");

        migrationBuilder.DropIndex(
            name: "uq_partner_document",
            table: "partner");

        migrationBuilder.DropIndex(
            name: "uq_inventory_count_item_count_product",
            table: "inventory_count_item");

        migrationBuilder.DropIndex(
            name: "uq_contract_template_kind",
            table: "contract_template");

        migrationBuilder.DropIndex(
            name: "uq_brand_model_name_brand_id",
            table: "brand_model");

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_code",
            table: "warehouse",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_warehouse_default",
            table: "warehouse",
            columns: new[] { "tenant_id", "store_id" },
            unique: true,
            filter: "is_default");

        migrationBuilder.CreateIndex(
            name: "uq_unit_code",
            table: "unit",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_store_headquarters",
            table: "store",
            column: "tenant_id",
            unique: true,
            filter: "is_headquarters");

        migrationBuilder.CreateIndex(
            name: "uq_store_name",
            table: "store",
            columns: new[] { "tenant_id", "name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_role_code",
            table: "role",
            columns: new[] { "tenant_id", "code" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_purchase_receipt_invoice_key",
            table: "purchase_receipt",
            columns: new[] { "tenant_id", "invoice_key" },
            unique: true,
            filter: "invoice_key is not null and status <> 'cancelled'");

        migrationBuilder.CreateIndex(
            name: "uq_product_category_slug",
            table: "product_category",
            columns: new[] { "tenant_id", "slug" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_product_barcode",
            table: "product",
            columns: new[] { "tenant_id", "barcode" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_product_sku",
            table: "product",
            columns: new[] { "tenant_id", "sku" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_partner_document",
            table: "partner",
            columns: new[] { "tenant_id", "document" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_inventory_count_item_count_product",
            table: "inventory_count_item",
            columns: new[] { "tenant_id", "inventory_count_id", "product_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_contract_template_kind",
            table: "contract_template",
            columns: new[] { "tenant_id", "kind" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "uq_brand_model_name_brand_id",
            table: "brand_model",
            columns: new[] { "tenant_id", "name", "brand_id" },
            unique: true);
    }
}
