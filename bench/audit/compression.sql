-- Use logged tables for WAL measurements. Never alter the source tables.
begin;
set local jit = off;
set local max_parallel_workers_per_gather = 0;
set local default_toast_compression = 'pglz';

create temp table measurements (
    source_table text, variant text, trial int, rows_written bigint, compressed_rows bigint,
    relation_bytes bigint, toast_bytes bigint, wal_bytes bigint, write_ms numeric, read_ms numeric
);

do $$
declare
    variants text[] := array['default', 'lz4', 'pglz_1024', 'lz4_1024', 'pglz_768', 'lz4_768',
                             'pglz_512_main', 'lz4_512_main'];
    src text;
    variant text;
    codec text;
    target text;
    field text;
    fields text[];
    projection text;
    match_keys text;
    read_expr text;
    compressed_expr text;
    write_plan json;
    read_plan json;
    differs boolean;
    compressed bigint;
begin
    foreach src in array array['audit_logs','audit_record'] loop
        if src='audit_logs' then
            fields := array['old_values','new_values'];
            projection := 'company_uuid,id,action,created_at,entity_id,entity_name,
                new_values || ''{}''::jsonb,old_values || ''{}''::jsonb,user_id,tenant_id';
            match_keys := 'company_uuid,id';
            read_expr := 'coalesce(octet_length(old_values::text),0)+coalesce(octet_length(new_values::text),0)';
            compressed_expr := 'pg_column_compression(old_values) is not null or pg_column_compression(new_values) is not null';
        else
            fields := array['data'];
            projection := 'company_uuid,revision_id,entity_type,entity_id,data || ''{}''::jsonb,deleted_at,rev_type,tenant_id';
            match_keys := 'company_uuid,revision_id,entity_type,entity_id';
            read_expr := 'octet_length(data::text)';
            compressed_expr := 'pg_column_compression(data) is not null';
        end if;
        for trial in 0..4 loop
            for pos in 1..cardinality(variants) loop
                variant := variants[case when trial%2=0 then pos else cardinality(variants)+1-pos end];
                codec := split_part(variant,'_',1);
                target := split_part(variant,'_',2);
                execute format('create table replay (like public.%I including indexes)',src);
                if target<>'' then
                    execute format('alter table replay set (toast_tuple_target=%s)',target::int);
                end if;
                foreach field in array fields loop
                    if variant<>'default' then
                        execute format('alter table replay alter column %I set compression %I',field,codec);
                    end if;
                    if split_part(variant,'_',3)='main' then
                        execute format('alter table replay alter column %I set storage main',field);
                    end if;
                end loop;
                -- Force detoasting before insertion so the source codec is not copied.
                execute format('explain (analyze, wal, timing off, format json)
                    insert into replay select %s from public.%I',projection,src) into write_plan;
                execute format('explain (analyze, timing off, format json)
                    select sum(%s) from replay',read_expr) into read_plan;
                execute format('select exists (
                    select 1 from public.%I a full join replay b using (%s)
                    where to_jsonb(a) is distinct from to_jsonb(b))',src,match_keys) into differs;
                if differs then raise exception 'Mismatch for % / %',src,variant; end if;
                execute format('select count(*) from replay where %s',compressed_expr) into compressed;
                if trial>0 then
                    insert into measurements
                    select src, variant, trial, (select count(*) from replay), compressed,
                        pg_total_relation_size(oid), pg_total_relation_size(reltoastrelid),
                        (write_plan->0->'Plan'->>'WAL Bytes')::bigint,
                        (write_plan->0->>'Execution Time')::numeric,
                        (read_plan->0->>'Execution Time')::numeric
                    from pg_class where oid='replay'::regclass;
                end if;
                drop table replay;
            end loop;
        end loop;
    end loop;
end $$;
select row_to_json(m) from measurements m order by source_table, variant, trial;
rollback;
