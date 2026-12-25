select count(distinct c.operator_id), count(distinct s.cash_session_id)
from sales_order s join cash_session c
  on c.company_uuid = s.company_uuid and c.tenant_id = s.tenant_id and c.id = s.cash_session_id
where s.tenant_id = :'tenant' and s.company_uuid = :'company' and s.deleted_at is null;

select count(*), count(distinct entity_id)
from audit_record
where tenant_id = :'tenant' and company_uuid = :'company' and entity_type = 'SalesOrder'
  and rev_type = 0 and data->>'status' = 'completed';

select entity_name, action, count(*) from audit_logs
where tenant_id = :'tenant' and company_uuid = :'company'
group by 1, 2 order by 1, 2;
