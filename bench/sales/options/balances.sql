-- Use the real constraints, triggers and indexes. The synthetic updates are rolled back.
begin;
set local jit=off;
create temp table balance_times (items int,variant text,trial int,ms numeric,wal_bytes bigint);
do $$
declare
    size int;
    trial int;
    variant text;
    key_text text := '12345678000195';
    tenant uuid := public.core_tenant(key_text);
    company uuid := public.core_company(key_text);
    ids uuid[];
    quantities numeric[];
    costs numeric[];
    plan json;
    stmt text;
begin
    foreach size in array array[11,100,500] loop
        select array_agg(id),array_agg(quantity),array_agg(average_cost)
          into ids,quantities,costs
          from (select id,quantity,average_cost from public.stock_balance
                where tenant_id=tenant and company_uuid=company order by id limit size) b;
        if cardinality(ids)<>size then raise exception 'Missing stock'; end if;
        for trial in 0..13 loop
            foreach variant in array (case when trial%2=0 then array['current','resolved']
                                         else array['resolved','current'] end) loop
                stmt := $sql$explain (analyze,wal,timing off,format json)
                    update public.stock_balance as b
                    set quantity=v.quantity,average_cost=v.average_cost,last_movement_at=$1,updated_at=$1
                    from unnest($2::uuid[],$3::numeric[],$4::numeric[]) as v(id,quantity,average_cost)
                    where b.id=v.id and $sql$ ||
                    case when variant='current' then 'b.tenant_id=public.core_tenant($5) and b.company_uuid=public.core_company($5)'
                         else 'b.tenant_id=$6 and b.company_uuid=$7' end;
                execute stmt into plan using clock_timestamp(),ids,quantities,costs,key_text,tenant,company;
                if (plan->0->'Plan'->'Plans'->0->>'Actual Rows')::numeric is distinct from size then
                    raise exception 'Unexpected number of balances';
                end if;
                if trial>=2 then
                    insert into balance_times values(size,variant,trial,(plan->0->>'Execution Time')::numeric,
                        (plan->0->'Plan'->>'WAL Bytes')::bigint);
                end if;
            end loop;
        end loop;
    end loop;
end $$;
select row_to_json(t) from balance_times t order by items,trial,variant;
rollback;
