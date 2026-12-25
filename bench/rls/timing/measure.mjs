import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { get } from 'node:http'
import { agent, send } from '../../access/saturation/client.mjs'

const [control, traced] = process.argv.slice(2)
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
assert.equal(sql('show pg_stat_statements.track_planning'), 'on')
assert.equal(sql("select relrowsecurity from pg_class where oid='public.color'::regclass"), 'f')
const sessions = []
for (const cnpj of ['11222333000181', '11444777000161']) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token } = JSON.parse(await send(control, 'auth/signup', null, { user, company }, 201))
    const { id } = JSON.parse(await send(control, 'colors', token, { name: 'BLUE', rgb: '#aaa' }, 201))
    assert.ok(id)
    sessions.push({ token, path: 'colors/' + id })
}
const [a,b] = sessions
const expected = await send(control, a.path, a.token)
const timings = async () => {
    let parts
    const start = performance.now()
    const data = await send(traced, a.path, a.token, undefined, 200, headers => {
        parts = headers['x-bench-ticks']
    })
    const http = performance.now() - start
    assert.ok(data.equals(expected))
    const ticks = parts.split(',').map(Number)
    const frequency = ticks.pop()
    assert.equal(ticks.length, 4)
    const ms = ticks.map(t => t * 1000 / frequency)
    assert.ok(ms.every(t => t >= 0) && ms.reduce((x,y) => x+y) <= http)
    return [...ms, http].map(t => +t.toFixed(6))
}
function ping() {
    return new Promise((resolve, reject) => {
        const headers = { Authorization: 'Bearer ' + a.token, 'X-Bench-Ping': '1' }
        const req = get({ agent, host: '127.0.0.1', port: traced, path: '/v1/' + a.path, headers }, res => {
            res.on('error', reject)
            res.on('end', () => {
                const frequency = Number(res.headers['x-bench-ticks']?.split(',').at(-1))
                const ms = Number(res.headers['x-bench-ping']) * 1000 / frequency
                if (res.statusCode !== 200 || !(ms > 0)) reject(new Error('Invalid ping'))
                else resolve(+ms.toFixed(6))
            })
            res.resume()
        })
        req.on('error', reject)
        req.setTimeout(15000, () => req.destroy(new Error('HTTP timeout')))
    })
}
const reset = () => sql('select pg_stat_statements_reset()')
const stats = () => JSON.parse(sql(`
    select json_object_agg_unique(kind, json_build_array(calls, plans, total_plan_time, total_exec_time, rows))
    from (
        select case
          when query like 'select m.status%join membership m%' then 'membership'
          when query like 'select set_config(%' then 'scope'
          when query like 'select id, name, rgb from color where tenant_id%' then 'color'
          when query in ('select 1', 'select $1') then 'ping'
          else 'unknown' end as kind, calls, plans, total_plan_time, total_exec_time, rows
        from pg_stat_statements where userid = 'core_app'::regrole and dbid = (select oid from pg_database where datname=current_database())
    ) s`))
// Capture first use separately. The steady-state statements may reuse their plans.
reset()
const first = { read: await timings(), db: stats() }
assert.deepEqual(Object.keys(first.db).sort(), ['color','membership','scope'])
for (const [calls, plans] of Object.values(first.db)) {
    assert.equal(calls, 1)
    assert.equal(plans, 1)
}
const samples = 60
for (let round = 0; round < 6; round++) {
    for (const enabled of round % 2 ? [true, false] : [false, true]) {
        sql(enabled ? 'alter table color enable row level security, force row level security'
                    : 'alter table color disable row level security, no force row level security')
        for (const port of [control, traced]) {
            await send(port, b.path, a.token, undefined, 404)
            await send(port, a.path, b.token, undefined, 404)
            assert.ok((await send(port, a.path, a.token)).equals(expected))
        }
        for (let i = 0; i < 12; i++) await timings()
        reset()
        const reads = []
        for (let i = 0; i < samples; i++) reads.push(await timings())
        const db = stats()
        assert.deepEqual(Object.keys(db).sort(), ['color','membership','scope'])
        for (const [, [calls,,,,rows]] of Object.entries(db)) {
            assert.equal(calls, samples)
            assert.equal(rows, samples)
        }
        for (let i = 0; i < 5; i++) await ping()
        reset()
        const pings = []
        for (let i = 0; i < 20; i++) pings.push(await ping())
        const pingDb = stats().ping
        assert.equal(pingDb[0], pings.length)
        console.log(JSON.stringify({round, enabled, reads, db, pings, pingDb, first: !round && !enabled ? first : undefined}))
    }
}
sql('alter table color disable row level security, no force row level security')
agent.destroy()
