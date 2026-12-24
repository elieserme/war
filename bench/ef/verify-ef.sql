select tenant_id as tenant, id as company
from organization.company where document = '12345678000195' \gset

select count(*) as orders, sum(total) as sold, sum(jsonb_array_length(lines)) as items
from sales.sale
where tenant_id = :'tenant' and company_id = :'company' and status = 'completed';

select count(*) as movements, sum(-delta * unit_cost) as cost
from inventory.movement
where tenant_id = :'tenant' and company_id = :'company' and reason = 'sale';

select count(*) as products, sum(quantity) as units
from inventory.balance
where tenant_id = :'tenant' and company_id = :'company';

select count(*) as receipts, sum(delta) as received
from finance.cash_entry
where tenant_id = :'tenant' and company_id = :'company' and sale_id is not null;
