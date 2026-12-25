import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { spawnSync } from 'node:child_process'
import { sql, signup, seed, query } from '../catalog.mjs'

const ports = process.argv.slice(2, 6)
const pids = process.argv.slice(6)
const names = ['baseline', 'auto', 'batch-custom', 'batch-auto']
assert.equal(ports.length, names.length)
const owner = await signup(ports[0], '11222333000181')
const other = await signup(ports[0], '12345678000195')
assert.notEqual(owner.unitId, other.unitId)
assert.equal(sql('select count(distinct tenant_id) from public.company'), '2')
seed(other, 0, 21)
seed(owner, 0, 100)
for (const port of ports) {
    for (const page of [0, 1, 2]) await query(port, other, 'pro', 21, page)
    await query(port, owner, 'missing', 0)
    await query(port, owner, 'pro', 100, 4)
    await query(port, owner, 'pro', 100, 5)
}

if (process.env.COUNT_LOAD2) {
    sql('vacuum analyze product')
    for (let trial = 0; trial < 4; trial++) {
        for (const offset of [0, 1, 3, 2]) {
            const index = (trial + offset) % 4
            const run = spawnSync(process.env.COUNT_LOAD2, [
                '-url', 'http://127.0.0.1:' + ports[index], '-pid', pids[index],
                '-email', owner.email, '-password', owner.password, '-endpoints', 'search',
                '-c', '8', '-time', '6s', '-out', process.env.COUNT_FILE
            ])
            assert.equal(run.status, 0)
            const lines = readFileSync(process.env.COUNT_FILE, 'utf8').trim().split('\n')
            assert.equal(lines.length, trial * 4 + [0, 1, 3, 2].indexOf(offset) + 1)
            const row = JSON.parse(lines.at(-1))
            assert.ok(row.requests > 0)
            assert.deepEqual(row.statuses, { 200: row.requests })
            console.log(JSON.stringify({ trial, strategy: names[index], ...row }))
        }
    }
} else {
    await scale()
}

async function scale() {
    let previous = 100
    for (const size of [100, 1000, 10000, 100000]) {
        if (size > previous) seed(owner, previous + 1, size)
        previous = size
        sql('vacuum analyze product')
        for (const term of ['pro', 'SKU000077', 'P1']) {
            const total = term === 'pro' ? size : 1
            const repeats = size === 100 ? 24 : size === 1000 ? 12 : term === 'SKU000077' ? 10 : size === 10000 ? 3 : 1
            const reference = await query(ports[0], owner, term, total)
            const verify = result => {
                assert.ok(result.body === reference.body)
                assert.equal(result.link, reference.link)
            }
            for (const port of ports) {
                for (let i = 0; i < (size === 100 ? 8 : 1); i++) verify(await query(port, owner, term, total))
            }
            for (let trial = 0; trial < 4; trial++) {
                for (const offset of [0, 1, 3, 2]) {
                    const version = (trial + offset) % 4
                    sql('select pg_stat_statements_reset()')
                    const times = []
                    for (let i = 0; i < repeats; i++) {
                        const result = await query(ports[version], owner, term, total)
                        verify(result)
                        times.push(result.ms)
                    }
                    const [counts, plans, planning, execution, pages, pagePlans] = sql(`
                        select coalesce(sum(calls) filter(where query ilike '%select count(%'),0),
                            coalesce(sum(plans) filter(where query ilike '%select count(%'),0),
                            coalesce(sum(total_plan_time) filter(where query ilike '%select count(%'),0),
                            coalesce(sum(total_exec_time) filter(where query ilike '%select count(%'),0),
                            sum(calls) filter(where query ilike '%select id,%'),
                            sum(plans) filter(where query ilike '%select id,%')
                        from pg_stat_statements where userid='core_app'::regrole and query ilike '% from product %'
                    `).split('|').map(Number)
                    assert.equal(pages, repeats)
                    assert.equal(counts, version < 2 && total < 20 ? 0 : repeats)
                    console.log(JSON.stringify({ size, term, trial, strategy: names[version],
                        counts, plans, planning, execution, pages, pagePlans, times }))
                }
            }
        }
    }
}
