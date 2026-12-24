select count(*) as orders, sum(total) as revenue, sum(total_cost) as cost
from sales_order
where tenant_id = public.core_tenant('12345678000195') and company_uuid = public.core_company('12345678000195')
and deleted_at is null and status = 'completed';
select count(*) as balances, sum(quantity) as units
from stock_balance
where tenant_id = public.core_tenant('12345678000195') and company_uuid = public.core_company('12345678000195');
select count(*) as entries, sum(amount) as receipts from financial_transaction
where tenant_id = public.core_tenant('12345678000195') and company_uuid = public.core_company('12345678000195') and direction='credit';
select entity_type, count(*) from audit_record where tenant_id=public.core_tenant('12345678000195') and company_uuid=public.core_company('12345678000195') group by entity_type order by entity_type;

with audited as (
    select entity_id as order_id, (item->>'id')::uuid as id, (item->>'unitCost')::numeric as cost
    from audit_record
    cross join lateral jsonb_array_elements(data->'items') as items(item)
    where tenant_id = public.core_tenant('12345678000195')
      and company_uuid = public.core_company('12345678000195')
      and entity_type = 'SalesOrder' and rev_type = 0 and data->>'status' = 'completed'
), saved as (
    select sales_order_id as order_id, id, unit_cost as cost
    from sales_order_item
    where tenant_id = public.core_tenant('12345678000195')
      and company_uuid = public.core_company('12345678000195') and deleted_at is null
)
select count(saved.id) as saved_items, count(audited.id) as audited_items,
       count(*) filter (where saved.id is null or audited.id is null
                        or saved.cost is distinct from audited.cost) as mismatches
from saved full join audited using (order_id, id);

with movements as (
    select product_id, quantity, balance_after, unit_cost, total_cost,
           sum(quantity) over (partition by product_id order by occurred_at, id) as sold
    from stock_movement
    where tenant_id = public.core_tenant('12345678000195')
      and company_uuid = public.core_company('12345678000195')
      and reason = 'sale' and direction = 'out'
)
select count(*) as movements, count(*) filter (where balance_after <> 1000 - sold
    or unit_cost <> 4 or total_cost <> quantity * 4) as mismatches
from movements;
