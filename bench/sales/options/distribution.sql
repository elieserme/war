-- Run only in the synthetic benchmark database. Compare space at equal row counts.
\set company 12345678000195
\ir reversal-profile.sql
begin;
create temp table sample as
select company_uuid, id, row_number() over (order by id) as seq
from public.stock_movement
where tenant_id = public.core_tenant(:'company') and company_uuid = public.core_company(:'company');
create temp table sizes (percent int, movements bigint, reversals bigint, full_bytes bigint, partial_bytes bigint);
do $$
declare
    pct int;
begin
    foreach pct in array array[0,1,10,50] loop
        create temp table replay as
            select company_uuid, case when seq % 100 < pct then id end as reversal_of from sample;
        create index full_probe on replay(company_uuid, reversal_of);
        create index partial_probe on replay(company_uuid, reversal_of) where reversal_of is not null;
        insert into sizes select pct, count(*), count(reversal_of),
            pg_relation_size('full_probe'), pg_relation_size('partial_probe') from replay;
        drop table replay;
    end loop;
end $$;
select row_to_json(s) from sizes s order by percent;
rollback;
