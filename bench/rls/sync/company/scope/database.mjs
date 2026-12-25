import { execFile } from 'node:child_process'
import assert from 'node:assert/strict'

export const questionStats = `
    select json_build_array(sum(calls), sum(total_plan_time), sum(total_exec_time),
                            sum(shared_blks_hit + shared_blks_read))
    from pg_stat_statements where userid = 'core_app'::regrole
      and dbid = (select oid from pg_database where datname = current_database())
      and query ilike 'select %from service_order_question%where tenant_id%and id = any(%'`

// A separate connection observes only active backends. Never collect statements or identifiers.
export async function sampleWaits() {
    const query = `select 'sample|' || coalesce(json_object_agg(kind, n)::text, '{}')
        from (select coalesce(wait_event_type, 'None') kind, count(*) n
              from pg_stat_activity where datname=current_database()
              and usename='core_app' and state='active' group by 1) samples`
    const stdout = await new Promise((resolve, reject) => {
        const client = execFile('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1'],
            (error, data) => error ? reject(error) : resolve(data))
        client.stdin.end(query + '\n\\watch interval=0.05 count=110\n')
    })
    const samples = stdout.split('\n').filter(line => line.startsWith('sample|'))
    assert.ok(samples.length >= 110)
    const totals = {}
    for (const sample of samples) {
        for (const [kind, n] of Object.entries(JSON.parse(sample.slice(7))))
            totals[kind] = (totals[kind] ?? 0) + n
    }
    return totals
}
