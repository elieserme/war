-- The state of the new Go build (fiber v3, without row level security): no policy, no
-- forced rows and no default of tenant_id (the API names the column in every insert).
--
--   psql "$DATABASE_URL" -f bench/rls-off.sql

DO $$
DECLARE
    tables text[] := ARRAY[
        'audit_record', 'audit_revision', 'brand', 'brand_model', 'cash_session', 'color', 'cost_center',
        'document_sequence', 'financial_account', 'financial_category', 'financial_installment', 'financial_title',
        'financial_transaction', 'financial_transfer', 'inventory_count', 'inventory_count_item', 'membership',
        'membership_role', 'membership_store', 'partner', 'partner_address', 'partner_contact', 'payment_method',
        'payment_term', 'product', 'product_category', 'product_image', 'purchase_order', 'purchase_order_item',
        'purchase_receipt', 'purchase_receipt_item', 'role', 'sales_order', 'sales_order_item', 'sales_order_payment',
        'service_order', 'service_order_equipment', 'service_order_item', 'service_order_status_history',
        'stock_balance', 'stock_movement', 'stock_transfer', 'stock_transfer_item', 'store', 'unit', 'warehouse'];
    t text;
BEGIN
    FOREACH t IN ARRAY tables LOOP
        EXECUTE format(
            'drop policy if exists tenant_isolation on public.%I;
             alter table public.%I no force row level security;
             alter table public.%I disable row level security;
             alter table public.%I alter column tenant_id drop default;', t, t, t, t);
    END LOOP;
END $$;
