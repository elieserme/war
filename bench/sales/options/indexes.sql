\ir balances.sql
-- Compare index keys, collation, predicates, expressions and uniqueness inside each table.
with definitions as (
    select i.indrelid, i.indexrelid, c.relam, i.indkey::text, i.indclass::text, i.indcollation::text,
           i.indoption::text, i.indnkeyatts, i.indisunique, i.indnullsnotdistinct,
           pg_get_expr(i.indpred,i.indrelid) as predicate, pg_get_expr(i.indexprs,i.indrelid) as expressions
    from pg_index i join pg_class c on c.oid=i.indexrelid
    where c.relnamespace='public'::regnamespace and i.indisvalid
), groups as (
    select array_agg(indexrelid::regclass::text order by indexrelid) as indexes
    from definitions group by indrelid,relam,indkey,indclass,indcollation,indoption,indnkeyatts,
        indisunique,indnullsnotdistinct,predicate,expressions having count(*)>1
)
select json_build_object('duplicates',coalesce(json_agg(indexes),'[]'::json),
  'indexes',(select count(*) from definitions)) from groups;

begin;
set local jit=off;
set local max_parallel_workers_per_gather=0;
-- Replay business columns relevant to the index with all other indexes cloned.
create temp table source_rows as
select m.*,row_number() over(order by id) as seq from public.stock_movement m
where tenant_id=public.core_tenant('12345678000195') and company_uuid=public.core_company('12345678000195');
update source_rows set reversal_of=id where seq%100=0;
create temp table timings (variant text,trial int,rows_written int, hits int, index_bytes bigint,
    total_bytes bigint,wal_bytes bigint,write_ms numeric,read_ms numeric);
do $$
declare
    variant text;
    idx regclass;
    write_plan json;
    read_plan json;
    hits int;
    rows_written int;
begin
    select count(*) into rows_written from source_rows;
    for trial in 0..6 loop
        foreach variant in array (case when trial%2=0 then array['full','partial'] else array['partial','full'] end) loop
            create table replay (like public.stock_movement including indexes);
            select indexrelid::regclass into strict idx from pg_index
            where indrelid='replay'::regclass and pg_get_indexdef(indexrelid) like '%(company_uuid, reversal_of)';
            execute format('drop index %s',idx);
            execute 'create index probe on replay(company_uuid,reversal_of)' ||
                    case when variant='partial' then ' where reversal_of is not null' else '' end;
            execute $sql$explain (analyze,wal,timing off,format json)
              insert into replay
              select company_uuid,id,average_cost_after,balance_after,created_at,created_by,deleted_at,direction,
                     notes,occurred_at,product_id,quantity,reason,reversal_of,source_id,source_type,total_cost,
                     unit_cost,warehouse_id,tenant_id from source_rows order by seq
              $sql$ into write_plan;
            analyze replay;
            select count(*) into hits from replay where reversal_of is not null;
            if hits<>rows_written/100 then raise exception 'Unexpected reversals'; end if;
            execute $sql$explain (analyze,timing off,format json)
              select sum((select count(*) from replay r where r.tenant_id=s.tenant_id
                        and r.company_uuid=s.company_uuid and r.reversal_of=s.id))
              from source_rows s where seq<=5000
              $sql$ into read_plan;
            if trial>0 then
                insert into timings values(variant,trial,rows_written,hits,pg_relation_size('probe'),
                  pg_total_relation_size('replay'),(write_plan->0->'Plan'->>'WAL Bytes')::bigint,
                  (write_plan->0->>'Execution Time')::numeric,(read_plan->0->>'Execution Time')::numeric);
            end if;
            drop table replay;
        end loop;
    end loop;
end $$;
select row_to_json(t) from timings t order by variant,trial;
rollback;
