with durations as (
    select key, xmin::text as tx,
           extract(epoch from updated - started) * 1000 as update_ms,
           extract(epoch from pg_xact_commit_timestamp(xmin) - updated) * 1000 as remaining_ms
    from public.sequence_probe
), pairs as (
    select tx from durations group by tx
    having count(*) = 2 and count(distinct key) = 2
)
select json_object_agg(key, stats) from (
    select key, json_build_object(
        'samples', count(*),
        'transactions', count(distinct tx),
        'commits', count(remaining_ms),
        'pairs', count(*) filter (where tx in (select tx from pairs)),
        'update_mean', round(avg(update_ms), 3),
        'update_p95', round((percentile_cont(0.95) within group (order by update_ms))::numeric, 3),
        'remaining_mean', round(avg(remaining_ms), 3),
        'remaining_p95', round((percentile_cont(0.95) within group (order by remaining_ms))::numeric, 3)
    ) as stats
    from durations group by key
) totals;
