import assert from 'node:assert/strict'
import { send } from '../../access/saturation/client.mjs'

const index = 'bench_sync_question_page'
export const stats = `
    select coalesce(json_object_agg(kind, info), '{}') from (
        select kind, json_build_array(sum(calls), sum(plans), sum(total_plan_time), sum(total_exec_time), sum(rows), sum(blocks)) info
        from (
            select case
                when query ilike 'select t.updated_at, t.id from service_order_question %' then 'questionPage'
                when query ilike 'select t.updated_at, t.id from %' then 'otherPages'
                when query ilike '% from service_order_question where %' then 'questionData'
                when query ilike '%set_config(%' then 'checkpoint'
                when query ilike '%join membership m%' then 'access'
                when query ilike 'begin%' or query ilike 'commit%' then 'transaction'
                else 'other'
            end kind, calls, plans, total_plan_time, total_exec_time, rows, shared_blks_hit + shared_blks_read as blocks
            from pg_stat_statements where userid = 'core_app'::regrole
                and dbid = (select oid from pg_database where datname=current_database())
        ) grouped group by kind
    ) results`

export function explain(sql, limit) {
    // Keep plan structure and buffer counts only, without identifiers or data from the rows.
    const [tenant, company] = sql('select tenant_id, company_uuid from company order by id limit 1').split('|')
    for (const id of [tenant, company]) assert.match(id, /^[0-9a-f-]{36}$/)
    const result = sql(`begin; set local role core_app;
        set local core.tenant_id = '${tenant}';
        set local core.company_uuid = '${company}';
        explain (analyze, buffers, format json)
        select t.updated_at, t.id from service_order_question t
        where t.tenant_id = '${tenant}' and t.company_uuid = '${company}' and t.deleted_at is null
          and t.updated_at is not null and t.updated_at <= now()
        order by t.updated_at, t.id limit ${limit};
        rollback`)
    const describe = node => ({
        type: node['Node Type'], index: node['Index Name'], rows: node['Actual Rows'],
        buffers: node['Shared Hit Blocks'] + node['Shared Read Blocks'],
        children: node.Plans?.map(describe)
    })
    return describe(JSON.parse(result)[0].Plan)
}

async function batch(port, sessions, clients, count, mixed) {
    const samples = []
    const started = performance.now()
    await Promise.all(Array.from({ length: clients }, async (_, client) => {
        for (let n = client; n < count; n += clients) {
            const { token, samples: cases } = sessions[n % sessions.length]
            const route = mixed ? n % cases.length : cases.length - 1
            const [path, expected] = cases[route]
            let header
            const begin = performance.now()
            const body = await send(port, path, token, undefined, 200, h => { header = h['x-bench-sync'] })
            const ms = performance.now() - begin
            assert.ok(body.equals(expected), 'Response differs from the original API')
            if (route !== cases.length - 1) continue
            const trace = header.split(',').map(Number)
            const frequency = trace.pop()
            assert.ok(frequency > 0 && trace.length === 12 && trace.every(Number.isFinite))
            samples.push([+ms.toFixed(4), ...trace.map((v, i) =>
                i === 5 || i === 7 ? v : +(1000 * v / frequency).toFixed(4))])
        }
    }))
    return { elapsed: performance.now() - started, samples }
}

export async function profile(port, sessions, sql, reverse) {
    assert.equal(sql('select count(*) from service_order_question'), '64000')
    // Stabilize visibility before comparing index-only scans on a freshly seeded table.
    const fresh = process.env.SYNC_FRESH === '1'
    if (!fresh) sql('vacuum (analyze) public.service_order_question')
    sql('analyze public.audit_logs')
    for (const session of sessions) {
        const [path, first] = session.samples.at(-1)
        const { cursor, more } = JSON.parse(first)
        assert.ok(more && cursor)
        session.next = path + '&since=' + encodeURIComponent(cursor)
        session.expected = await send(process.argv[2], session.next, session.token)
    }
    for (const indexed of (reverse ? [true, false] : [false, true])) {
        if (indexed) sql(`create index ${index} on public.service_order_question
            (tenant_id, company_uuid, updated_at, id) where deleted_at is null and updated_at is not null`)
        else if (reverse) sql(`drop index public.${index}`)
        for (const session of sessions) {
            const next = await send(port, session.next, session.token)
            assert.ok(next.equals(session.expected), 'Cursor continuation changed')
            const firstIds = new Set(JSON.parse(session.samples.at(-1)[1]).changes.map(c => c.id))
            const changes = JSON.parse(next).changes
            assert.equal(changes.length, 100)
            assert.ok(changes.every(c => !firstIds.has(c.id) && c.data.question.startsWith(session.prefix)))
        }
        const plan = explain(sql, fresh ? 101 : 77)
        for (const clients of (reverse ? [32, 8, 1] : [1, 8, 32])) {
            for (const mixed of [false, true]) {
                const count = mixed ? 960 : 192
                await batch(port, sessions, clients, mixed ? 640 : 128, mixed)
                sql('select pg_stat_statements_reset()')
                const result = await batch(port, sessions, clients, count, mixed)
                const db = JSON.parse(sql(stats))
                assert.equal(result.samples.length, 192)
                assert.equal(db.questionPage[0], 192)
                console.log(JSON.stringify({ reverse, indexed, clients, mixed, plan, db, ...result }))
            }
        }
    }
}
