import assert from 'node:assert/strict'
import { send } from '../../access/saturation/client.mjs'

const routes = [
    ['sales', 'reports/sales-by-period?dateFrom=2026-01-01&dateTo=2026-01-31&format=csv',
        'select code, issue_date,%from active_sales_order%'],
    ['trash', 'service-order-questions/trash', 'select ar.revision_id,%from public.audit_record ar%']
]

async function batch(port, sessions, clients, count, path) {
    const samples = []
    const start = performance.now()
    await Promise.all(Array.from({ length: clients }, async (_, worker) => {
        for (let i = worker; i < count; i += clients) {
            const { token, reference } = sessions[i % sessions.length]
            const then = performance.now()
            const result = await send(port, path, token)
            samples.push(+(performance.now() - then).toFixed(3))
            assert.ok(result.equals(reference[path]), 'Response changed')
        }
    }))
    return { elapsed: performance.now() - start, samples }
}

export async function measure(before, after, sessions, sql, reverse) {
    assert.equal(sql('select count(*) from sales_order'), '0')
    sql(`insert into sales_order (company_uuid, tenant_id, id, store_id, warehouse_id, number, code,
            issue_date, status, channel, subtotal, total, paid_amount, total_cost, change_amount,
            discount_amount, discount_percent, freight_amount, general_discount_amount, other_amount)
        select c.company_uuid, c.tenant_id, uuidv7(), w.store_id, w.id, n, c.id || '-' || lpad(n::text, 4, '0'),
            date '2026-01-15', 'completed', 'counter', 12, 12, 12, 7, 0, 0, 0, 0, 0, 0
        from company c join warehouse w on w.company_uuid=c.company_uuid and w.is_default
        cross join generate_series(1, 250) n`)
    assert.equal(sql('select count(*) from sales_order'), String(250 * sessions.length))
    sql('analyze sales_order')
    for (const [i, s] of sessions.entries()) {
        const [detail] = s.samples[3]
        await send(i % 2 ? before : after, detail, s.token, undefined, 204, undefined, 'DELETE')
        s.reference = {}
        for (const [name, path] of routes) {
            const body = await send(before, path, s.token)
            if (name === 'sales') {
                const rows = body.toString().trim().split(/\r?\n/).slice(1)
                assert.equal(rows.length, 250)
                assert.ok(rows.every(row => row.includes(s.prefix)))
            } else {
                const trash = JSON.parse(body)
                assert.equal(trash.length, 1)
                assert.ok(trash[0].data.question.startsWith(s.prefix))
            }
            s.reference[path] = body
        }
    }
    for (const clients of reverse ? [32, 8] : [8, 32]) {
        for (const [name, path, query] of routes) {
            for (const candidate of reverse ? [true, false] : [false, true]) {
                const port = candidate ? after : before
                await batch(port, sessions, clients, 128, path)
                sql('select pg_stat_statements_reset()')
                const result = await batch(port, sessions, clients, 512, path)
                const db = JSON.parse(sql(`select json_build_array(sum(calls), sum(total_plan_time),
                    sum(total_exec_time), sum(shared_blks_hit + shared_blks_read), sum(rows))
                    from pg_stat_statements where userid='core_app'::regrole and query ilike '${query}'`))
                assert.equal(db[0], result.samples.length)
                assert.equal(db[4], db[0] * (name === 'sales' ? 250 : 1))
                console.log(JSON.stringify({ reverse, clients, name, candidate, db, ...result }))
            }
        }
    }
}
