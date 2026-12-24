-- Test a self-contained reverse patch. Keep the existing audit tables unchanged.
begin;
set local jit = off;
set local max_parallel_workers_per_gather = 0;
set local default_toast_compression = 'pglz';
create function pg_temp.before_patch(previous jsonb, current_row jsonb)
returns jsonb language sql immutable strict as $$
    select coalesce(jsonb_object_agg(k,v), '{}'::jsonb)
    from jsonb_each(previous) as entries(k,v)
    where v::text is distinct from (current_row -> k)::text
$$;

-- Never infer null from a missing field. Store the full value if a key was added.
create function pg_temp.patchable(previous jsonb, current_row jsonb)
returns boolean language sql immutable as $$
    select case when jsonb_typeof(previous)='object' and jsonb_typeof(current_row)='object'
        then previous ?& array(select jsonb_object_keys(current_row))
        else false end
$$;
create temp view patched as
select company_uuid,id,action,created_at,entity_id,entity_name,new_values,
       case when is_patch then pg_temp.before_patch(old_values,new_values) else old_values end as old_values,
       user_id,tenant_id,is_patch
from public.audit_logs
cross join lateral (select pg_temp.patchable(old_values,new_values) as is_patch) flags;

create temp table results (variant text, trial int, rows_written bigint, patches bigint,
    relation_bytes bigint, wal_bytes bigint, write_ms numeric, read_ms numeric);

do $$
declare
    variant text;
    write_plan json;
    read_plan json;
    item record;
    restored jsonb;
    projection text;
    differs boolean;
    patches bigint;
begin
    for item in select a,b from (values
        ('{"a":null,"b":1.00}'::jsonb, '{"a":"x","b":1}'::jsonb),
        ('{"a":[1,null],"b":{}}','{"a":[2],"b":null}'),
        ('{"a":1,"b":null}','{"a":1}'), ('{}','{"b":null}'),
        ('{}','{}'), ('[1]','[2]'), ('null','{}'), (null,'{}'), ('{}',null)
    ) x(a,b) loop
        restored := case when pg_temp.patchable(item.a,item.b)
            then item.b || pg_temp.before_patch(item.a,item.b) else item.a end;
        if restored::text is distinct from item.a::text then raise exception 'Invalid patch'; end if;
    end loop;
    for trial in 0..6 loop
        foreach variant in array (case when trial%2=0 then array['default','delta']
                                         else array['delta','default'] end) loop
            create table replay (like public.audit_logs including indexes);
            if variant='delta' then
                alter table replay add column is_patch boolean not null;
                projection := 'case when is_patch then new_values || old_values else old_values end';
            else
                projection := 'old_values';
            end if;
            execute format('explain (analyze, wal, timing off, format json)
                insert into replay select company_uuid,id,action,created_at,entity_id,entity_name,
                  new_values || ''{}''::jsonb,old_values || ''{}''::jsonb,user_id,tenant_id%s from %s',
                case when variant='delta' then ',is_patch' else '' end,
                case when variant='delta' then 'patched' else 'public.audit_logs' end) into write_plan;
            execute format('explain (analyze, timing off, format json)
                select sum(coalesce(octet_length((%s)::text),0)+coalesce(octet_length(new_values::text),0)) from replay',
                projection) into read_plan;
            execute format('select exists (
                select 1 from public.audit_logs a full join
                (select company_uuid,id,action,created_at,entity_id,entity_name,new_values,%s as old_values,
                        user_id,tenant_id from replay) b using (company_uuid,id)
                where to_jsonb(a)::text is distinct from to_jsonb(b)::text
                   or a.old_values::text is distinct from b.old_values::text
                   or a.new_values::text is distinct from b.new_values::text)',projection) into differs;
            if differs then raise exception 'Snapshot mismatch'; end if;
            patches := 0;
            if variant='delta' then
                select count(*) into patches from replay where is_patch;
            end if;
            if trial>0 then
                insert into results values (variant,trial,(select count(*) from replay),patches,
                    pg_total_relation_size('replay'),(write_plan->0->'Plan'->>'WAL Bytes')::bigint,
                    (write_plan->0->>'Execution Time')::numeric,(read_plan->0->>'Execution Time')::numeric);
            end if;
            drop table replay;
        end loop;
    end loop;
end $$;
select row_to_json(r) from results r order by variant,trial;
rollback;
