select public.core_tenant('12345678000195') as tenant, public.core_company('12345678000195') as company \gset

select count(*) as orders, sum(total) as sold,
       (select count(*) from sales_order_item
        where tenant_id = :'tenant' and company_uuid = :'company' and deleted_at is null) as items
from sales_order
where tenant_id = :'tenant' and company_uuid = :'company' and deleted_at is null and status = 'completed';

select count(*) as movements, sum(total_cost) as cost
from stock_movement
where tenant_id = :'tenant' and company_uuid = :'company' and reason = 'sale';

select count(*) as products, sum(quantity) as units
from stock_balance
where tenant_id = :'tenant' and company_uuid = :'company';

select count(*) as receipts, sum(amount) as received
from financial_transaction
where tenant_id = :'tenant' and company_uuid = :'company' and direction = 'credit' and deleted_at is null;
