using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Migrations
{
    /// <inheritdoc />
    public partial class EnumChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "ck_unit_decimals",
                table: "unit",
                sql: "decimals between 0 and 4");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_transfer_item_quantity",
                table: "stock_transfer_item",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_transfer_status",
                table: "stock_transfer",
                sql: "status in ('draft', 'completed', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_transfer_warehouses",
                table: "stock_transfer",
                sql: "from_warehouse_id <> to_warehouse_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_direction",
                table: "stock_movement",
                sql: "direction in ('in', 'out')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_quantity",
                table: "stock_movement",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movement_reason",
                table: "stock_movement",
                sql: "reason in ('initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_item_kind",
                table: "service_order_item",
                sql: "kind in ('product', 'service')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_item_quantity",
                table: "service_order_item",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_approval_status",
                table: "service_order",
                sql: "approval_status in ('pending', 'approved', 'rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_priority",
                table: "service_order",
                sql: "priority in ('low', 'normal', 'high', 'urgent')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_service_location",
                table: "service_order",
                sql: "service_location in ('in_store', 'on_site', 'remote')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_status",
                table: "service_order",
                sql: "status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_service_order_warranty_days",
                table: "service_order",
                sql: "warranty_days between 0 and 3650");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_payment_amount",
                table: "sales_order_payment",
                sql: "amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_payment_installments",
                table: "sales_order_payment",
                sql: "installments between 1 and 48");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_item_quantity",
                table: "sales_order_item",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_item_unit_price",
                table: "sales_order_item",
                sql: "unit_price >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_channel",
                table: "sales_order",
                sql: "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_order_status",
                table: "sales_order",
                sql: "status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_receipt_item_quantity",
                table: "purchase_receipt_item",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_receipt_status",
                table: "purchase_receipt",
                sql: "status in ('draft', 'confirmed', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_order_item_quantity",
                table: "purchase_order_item",
                sql: "quantity > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_order_item_unit_cost",
                table: "purchase_order_item",
                sql: "unit_cost >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_purchase_order_status",
                table: "purchase_order",
                sql: "status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_kind",
                table: "product",
                sql: "kind in ('product', 'service')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_origin",
                table: "product",
                sql: "origin between 0 and 8");

            migrationBuilder.AddCheckConstraint(
                name: "ck_product_warranty_days",
                table: "product",
                sql: "warranty_days >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_payment_method_kind",
                table: "payment_method",
                sql: "kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_partner_address_kind",
                table: "partner_address",
                sql: "kind in ('main', 'billing', 'shipping', 'other')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_partner_customer_or_supplier",
                table: "partner",
                sql: "is_customer or is_supplier");

            migrationBuilder.AddCheckConstraint(
                name: "ck_partner_ie_indicator",
                table: "partner",
                sql: "ie_indicator in ('contributor', 'exempt', 'non_contributor')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_partner_person_type",
                table: "partner",
                sql: "person_type in ('individual', 'company')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_count_scope",
                table: "inventory_count",
                sql: "scope in ('full', 'category', 'selected')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_inventory_count_status",
                table: "inventory_count",
                sql: "status in ('open', 'counting', 'closed', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_transfer_amount",
                table: "financial_transfer",
                sql: "amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_transaction_amount",
                table: "financial_transaction",
                sql: "amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_transaction_direction",
                table: "financial_transaction",
                sql: "direction in ('credit', 'debit')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_transaction_kind",
                table: "financial_transaction",
                sql: "kind in ('settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_title_kind",
                table: "financial_title",
                sql: "kind in ('receivable', 'payable')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_title_source_type",
                table: "financial_title",
                sql: "source_type in ('manual', 'sales_order', 'purchase_receipt', 'service_order', 'recurrence')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_title_status",
                table: "financial_title",
                sql: "status in ('open', 'partial', 'paid', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_title_total_amount",
                table: "financial_title",
                sql: "total_amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_installment_amount",
                table: "financial_installment",
                sql: "amount > 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_installment_status",
                table: "financial_installment",
                sql: "status in ('open', 'partial', 'paid', 'cancelled')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_category_dre_group",
                table: "financial_category",
                sql: "dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_category_kind",
                table: "financial_category",
                sql: "kind in ('income', 'expense')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_financial_account_kind",
                table: "financial_account",
                sql: "kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_cash_session_status",
                table: "cash_session",
                sql: "status in ('open', 'closed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_unit_decimals",
                table: "unit");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_transfer_item_quantity",
                table: "stock_transfer_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_transfer_status",
                table: "stock_transfer");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_transfer_warehouses",
                table: "stock_transfer");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_direction",
                table: "stock_movement");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_quantity",
                table: "stock_movement");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movement_reason",
                table: "stock_movement");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_item_kind",
                table: "service_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_item_quantity",
                table: "service_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_approval_status",
                table: "service_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_priority",
                table: "service_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_service_location",
                table: "service_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_status",
                table: "service_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_service_order_warranty_days",
                table: "service_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_payment_amount",
                table: "sales_order_payment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_payment_installments",
                table: "sales_order_payment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_item_quantity",
                table: "sales_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_item_unit_price",
                table: "sales_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_channel",
                table: "sales_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_order_status",
                table: "sales_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_receipt_item_quantity",
                table: "purchase_receipt_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_receipt_status",
                table: "purchase_receipt");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_order_item_quantity",
                table: "purchase_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_order_item_unit_cost",
                table: "purchase_order_item");

            migrationBuilder.DropCheckConstraint(
                name: "ck_purchase_order_status",
                table: "purchase_order");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_kind",
                table: "product");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_origin",
                table: "product");

            migrationBuilder.DropCheckConstraint(
                name: "ck_product_warranty_days",
                table: "product");

            migrationBuilder.DropCheckConstraint(
                name: "ck_payment_method_kind",
                table: "payment_method");

            migrationBuilder.DropCheckConstraint(
                name: "ck_partner_address_kind",
                table: "partner_address");

            migrationBuilder.DropCheckConstraint(
                name: "ck_partner_customer_or_supplier",
                table: "partner");

            migrationBuilder.DropCheckConstraint(
                name: "ck_partner_ie_indicator",
                table: "partner");

            migrationBuilder.DropCheckConstraint(
                name: "ck_partner_person_type",
                table: "partner");

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_count_scope",
                table: "inventory_count");

            migrationBuilder.DropCheckConstraint(
                name: "ck_inventory_count_status",
                table: "inventory_count");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_transfer_amount",
                table: "financial_transfer");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_transaction_amount",
                table: "financial_transaction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_transaction_direction",
                table: "financial_transaction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_transaction_kind",
                table: "financial_transaction");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_title_kind",
                table: "financial_title");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_title_source_type",
                table: "financial_title");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_title_status",
                table: "financial_title");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_title_total_amount",
                table: "financial_title");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_installment_amount",
                table: "financial_installment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_installment_status",
                table: "financial_installment");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_category_dre_group",
                table: "financial_category");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_category_kind",
                table: "financial_category");

            migrationBuilder.DropCheckConstraint(
                name: "ck_financial_account_kind",
                table: "financial_account");

            migrationBuilder.DropCheckConstraint(
                name: "ck_cash_session_status",
                table: "cash_session");
        }
    }
}
