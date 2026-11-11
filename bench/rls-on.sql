-- The row level security of the old builds (the huma/echo one, which sets app.tenant_id
-- per connection): the policy of the 46 company tables, the forced rows and the default of
-- tenant_id. The new Go build (fiber, without RLS) runs against the opposite state.
--
--   psql "$DATABASE_URL" -f bench/rls-on.sql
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
            'alter table public.%I enable row level security;
             alter table public.%I force row level security;
             drop policy if exists tenant_isolation on public.%I;
             create policy tenant_isolation on public.%I
                 using (tenant_id = current_setting(''app.tenant_id'', true))
                 with check (tenant_id = current_setting(''app.tenant_id'', true));
             alter table public.%I alter column tenant_id set default current_setting(''app.tenant_id'');', t, t, t, t, t);
    END LOOP;
END $$;
