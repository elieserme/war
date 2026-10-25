using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Core;

/// <summary>
/// The CHECK constraints of the columns, as the Flyway migrations of the Java API had them
/// (03 §0): the values of each enum and the ranges the API validates, kept by the database
/// too, so a row the API never wrote (a script, a bug) cannot hold another value. A new
/// value of an enum goes here, in Util/Enums.cs and in the [Pattern] of the entity.
/// </summary>
public static class Checks
{
    public static readonly (string Table, string Name, string Sql)[] All =
    [
        ("unit", "ck_unit_decimals", "decimals between 0 and 4"),
        ("partner", "ck_partner_person_type", "person_type in ('individual', 'company')"),
        ("partner", "ck_partner_ie_indicator", "ie_indicator in ('contributor', 'exempt', 'non_contributor')"),
        ("partner", "ck_partner_customer_or_supplier", "is_customer or is_supplier"),
        ("partner_address", "ck_partner_address_kind", "kind in ('main', 'billing', 'shipping', 'other')"),
        ("product", "ck_product_kind", "kind in ('product', 'service')"),
        ("product", "ck_product_origin", "origin between 0 and 8"),
        ("product", "ck_product_warranty_days", "warranty_days >= 0"),
        ("financial_account", "ck_financial_account_kind", "kind in ('cash', 'checking', 'savings', 'digital_wallet', 'card_receivables', 'investment')"),
        ("payment_method", "ck_payment_method_kind", "kind in ('cash', 'pix', 'debit_card', 'credit_card', 'bank_slip', 'bank_transfer', 'store_credit', 'voucher', 'other')"),
        ("financial_category", "ck_financial_category_kind", "kind in ('income', 'expense')"),
        ("financial_category", "ck_financial_category_dre_group", "dre_group in ('gross_revenue', 'deductions', 'cogs', 'operating_expenses', 'financial_income', 'financial_expenses', 'other')"),
        ("stock_movement", "ck_stock_movement_direction", "direction in ('in', 'out')"),
        ("stock_movement", "ck_stock_movement_reason", "reason in ('initial', 'purchase', 'sale', 'sale_return', 'service_order', 'service_order_return', 'adjustment', 'transfer_in', 'transfer_out', 'inventory', 'loss', 'internal_use', 'reversal')"),
        ("stock_movement", "ck_stock_movement_quantity", "quantity > 0"),
        ("stock_transfer", "ck_stock_transfer_status", "status in ('draft', 'completed', 'cancelled')"),
        ("stock_transfer", "ck_stock_transfer_warehouses", "from_warehouse_id <> to_warehouse_id"),
        ("stock_transfer_item", "ck_stock_transfer_item_quantity", "quantity > 0"),
        ("inventory_count", "ck_inventory_count_scope", "scope in ('full', 'category', 'selected')"),
        ("inventory_count", "ck_inventory_count_status", "status in ('open', 'counting', 'closed', 'cancelled')"),
        ("purchase_order", "ck_purchase_order_status", "status in ('draft', 'sent', 'partially_received', 'received', 'cancelled')"),
        ("purchase_order_item", "ck_purchase_order_item_quantity", "quantity > 0"),
        ("purchase_order_item", "ck_purchase_order_item_unit_cost", "unit_cost >= 0"),
        ("purchase_receipt", "ck_purchase_receipt_status", "status in ('draft', 'confirmed', 'cancelled')"),
        ("purchase_receipt_item", "ck_purchase_receipt_item_quantity", "quantity > 0"),
        ("cash_session", "ck_cash_session_status", "status in ('open', 'closed')"),
        ("sales_order", "ck_sales_order_channel", "channel in ('counter', 'pos', 'mobile', 'phone', 'online', 'field')"),
        ("sales_order", "ck_sales_order_status", "status in ('draft', 'quote', 'confirmed', 'completed', 'cancelled', 'expired')"),
        ("sales_order_item", "ck_sales_order_item_quantity", "quantity > 0"),
        ("sales_order_item", "ck_sales_order_item_unit_price", "unit_price >= 0"),
        ("sales_order_payment", "ck_sales_order_payment_amount", "amount > 0"),
        ("sales_order_payment", "ck_sales_order_payment_installments", "installments between 1 and 48"),
        ("financial_title", "ck_financial_title_kind", "kind in ('receivable', 'payable')"),
        ("financial_title", "ck_financial_title_total_amount", "total_amount > 0"),
        ("financial_title", "ck_financial_title_status", "status in ('open', 'partial', 'paid', 'cancelled')"),
        ("financial_title", "ck_financial_title_source_type", "source_type in ('manual', 'sales_order', 'purchase_receipt', 'service_order', 'recurrence')"),
        ("financial_installment", "ck_financial_installment_amount", "amount > 0"),
        ("financial_installment", "ck_financial_installment_status", "status in ('open', 'partial', 'paid', 'cancelled')"),
        ("financial_transfer", "ck_financial_transfer_amount", "amount > 0"),
        ("financial_transaction", "ck_financial_transaction_direction", "direction in ('credit', 'debit')"),
        ("financial_transaction", "ck_financial_transaction_amount", "amount > 0"),
        ("financial_transaction", "ck_financial_transaction_kind", "kind in ('settlement', 'manual', 'transfer', 'cash_opening', 'cash_withdrawal', 'cash_supply', 'cash_closing_adjustment', 'fee', 'reversal')"),
        ("service_order", "ck_service_order_status", "status in ('open', 'diagnosing', 'awaiting_approval', 'approved', 'in_progress', 'awaiting_parts', 'completed', 'delivered', 'cancelled')"),
        ("service_order", "ck_service_order_priority", "priority in ('low', 'normal', 'high', 'urgent')"),
        ("service_order", "ck_service_order_service_location", "service_location in ('in_store', 'on_site', 'remote')"),
        ("service_order", "ck_service_order_approval_status", "approval_status in ('pending', 'approved', 'rejected')"),
        ("service_order", "ck_service_order_warranty_days", "warranty_days between 0 and 3650"),
        ("service_order_item", "ck_service_order_item_kind", "kind in ('product', 'service')"),
        ("service_order_item", "ck_service_order_item_quantity", "quantity > 0"),
    ];

    public static void Configure(ModelBuilder model)
    {
        var byTable = model.Model.GetEntityTypes().Where(e => e.GetTableName() is not null && !e.IsOwned())
            .GroupBy(e => e.GetTableName()!).ToDictionary(g => g.Key, g => g.First().ClrType);
        foreach (var (table, name, sql) in All)
        {
            model.Entity(byTable[table]).ToTable(t => t.HasCheckConstraint(name, sql));
        }
    }
}
