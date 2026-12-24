-- Use an authorized read-only connection with the company scope already set.
-- Pass the company key with psql -v company=... . No row identifiers are returned.
select json_build_object('movements', count(*), 'reversals', count(reversal_of),
                         'percent', round(100.0 * count(reversal_of) / nullif(count(*), 0), 3))
from public.stock_movement
where tenant_id = public.core_tenant(:'company')
  and company_uuid = public.core_company(:'company');
