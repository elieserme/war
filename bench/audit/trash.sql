-- Read only the schema of the Core tables. All data and views are session-local.
begin;
create temp table revisions (like public.audit_revision including indexes);
create temp table records (like public.audit_record including indexes);
insert into revisions (tenant_id, company_uuid, id, "timestamp")
select md5('tenant')::uuid, md5('company')::uuid, n, n from generate_series(1, 50000) n;
create temp view current_trash as
with latest as (
    select distinct on (ar.entity_id)
        ar.revision_id, ar.rev_type, ar.entity_id, ar.data, rev."timestamp", rev.user_id
    from records ar join revisions rev on rev.company_uuid = ar.company_uuid and rev.id = ar.revision_id
    where ar.tenant_id = md5('tenant')::uuid and ar.company_uuid = md5('company')::uuid and ar.entity_type='Product'
    order by ar.entity_id, ar.revision_id desc
)
select * from latest where rev_type=2 order by revision_id desc, entity_id desc;

create temp view candidate_trash as
select ar.revision_id, ar.rev_type, ar.entity_id, ar.data, rev."timestamp", rev.user_id
from records ar join revisions rev on rev.company_uuid=ar.company_uuid and rev.id=ar.revision_id
where ar.tenant_id=md5('tenant')::uuid and ar.company_uuid=md5('company')::uuid
  and ar.entity_type='Product' and ar.rev_type=2
  and not exists (
      select 1 from records newer
      where newer.company_uuid=ar.company_uuid and newer.tenant_id=ar.tenant_id
        and newer.entity_type=ar.entity_type and newer.entity_id=ar.entity_id
        and newer.revision_id>ar.revision_id
  )
order by ar.revision_id desc, ar.entity_id desc;

analyze revisions;
create temp table timings (frequency integer, visible integer, variant text, trial integer, ms float);
do $$
declare
    freq int;
    visible_count int;
    variant_name text;
    plan json;
begin
    foreach freq in array array[100, 10, 2] loop
        truncate records;
        -- Five versions per product. Half of the deleted products return on the last revision.
        insert into records (tenant_id,company_uuid,revision_id,entity_type,entity_id,rev_type,data)
        select md5('tenant')::uuid, md5('company')::uuid, n, 'Product', md5(p::text)::uuid,
           case when n<=10000 then 0
                when n>30000 and n<=40000 and p%(2*freq)=freq then 2
                when n>40000 and p%(2*freq)=0 then 2
                when n>40000 and p%freq=0 then 0 else 1 end,
           jsonb_build_object('sku',p,'name',repeat('product ',30),'version',n)
        from generate_series(1,50000) n cross join lateral (select (n-1)%10000+1 as p) ids;
        analyze records;
        select count(*) into visible_count from current_trash;
        if visible_count <> 5000/freq or exists (
            (select * from current_trash except all select * from candidate_trash)
            union all
            (select * from candidate_trash except all select * from current_trash)
        ) then raise exception 'Trash results differ'; end if;
        for i in 1..14 loop
            foreach variant_name in array (case when i%2=0 then array['current_trash','candidate_trash']
                else array['candidate_trash','current_trash'] end) loop
                execute format('explain (analyze, timing off, format json) select * from %I', variant_name) into plan;
                if i>2 then
                    insert into timings values (freq,visible_count,variant_name,i,(plan->0->>'Execution Time')::float);
                end if;
            end loop;
        end loop;
    end loop;
end $$;
select json_build_object('visible',visible,'variant',variant,'p50_ms',percentile_cont(0.5) within group(order by ms),
                         'ms',array_agg(ms order by trial))
from timings group by visible,variant order by visible,variant;
rollback;
