import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../../access/saturation/client.mjs'

const port = process.argv[2]
const reverse = process.env.CATALOG_REVERSE === '1'
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
assert.equal(sql('select count(*) from company'), '0')
assert.equal(sql('show pg_stat_statements.track_planning'), 'on')
const tables = ['cost_center', 'service_order_question']
const paths = ['cost-centers', 'service-order-questions']
const routes = ['centerList', 'centerDetail', 'questionList', 'questionDetail', 'sync']
const sessions = []
function cnpj(index) {
    let digits = String(12345678 + index) + '0001'
    for (const weights of ['543298765432', '6543298765432']) {
        const r = [...digits].reduce((sum, digit, i) => sum + digit * weights[i], 0) % 11
        digits += r < 2 ? 0 : 11 - r
    }
    return digits
}

for (let i = 0; i < 32; i++) {
    const company = { cnpj: cnpj(i), legalName: 'Benchmark', tradeName: 'Benchmark', taxRegime: 'mei' }
    const user = { name: 'Test', email: i + '@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    const { accessToken } = JSON.parse(await send(port, 'auth/signup', null, { user, company }, 201))
    sessions.push({ token: accessToken, prefix: company.cnpj + '-' })
}
assert.equal(sql('select count(distinct tenant_id) from company'), '32')

function activate(enabled) {
    const mode = enabled ? 'enable row level security, force' : 'disable row level security, no force'
    sql(tables.map(table => `alter table public.${table} ${mode} row level security`).join(';'))
    for (const table of tables) {
        const active = sql(`set role core_app; select row_security_active('public.${table}')`)
        assert.equal(active, enabled ? 't' : 'f')
        if (enabled) assert.equal(sql(`set role core_app; select count(*) from public.${table}`), '0')
    }
}

async function seed(from, size) {
    activate(false)
    for (const [i, table] of tables.entries()) {
        const field = i ? 'question' : 'name'
        sql(`insert into public.${table} (tenant_id, company_uuid, id, ${field}, active, created_at, updated_at)
            select c.tenant_id, c.company_uuid, uuidv7(), c.id || '-' || lpad(n::text, 5, '0'), true,
                   now() - interval '1 minute', now() - interval '1 minute'
            from public.company c cross join generate_series(${from}, ${size}) n`)
        sql('analyze public.' + table)
        assert.equal(Number(sql('select count(*) from public.' + table)), sessions.length * size)
    }
    // Wait for signup records to reach the sync horizon before comparing responses.
    await new Promise(resolve => setTimeout(resolve, 5200))
    for (const session of sessions) {
        session.samples = []
        for (const [i, path] of paths.entries()) {
            const field = i ? 'question' : 'name'
            const list = path + '?size=25&page=1&sort=' + field
            const body = await send(port, list, session.token, undefined, 200,
                headers => assert.equal(Number(headers['x-total-count']), size))
            const rows = JSON.parse(body)
            assert.equal(rows.length, 25)
            assert.ok(rows.every(row => row[field].startsWith(session.prefix)))
            const detail = path + '/' + rows[0].id
            const record = await send(port, detail, session.token)
            assert.deepEqual(JSON.parse(record), rows[0])
            session.samples.push([list, body], [detail, record])
        }
        const sync = 'sync/changes?limit=100'
        const feed = await send(port, sync, session.token)
        const questions = JSON.parse(feed).changes.filter(row => row.entity === 'service_order_question')
        assert.ok(questions.length > 0 && questions.every(row => row.data.question.startsWith(session.prefix)))
        session.samples.push([sync, feed])
    }
}

async function batch(clients, count) {
    const times = routes.map(() => [])
    const start = performance.now()
    await Promise.all(Array.from({ length: clients }, async (_, client) => {
        for (let n = client; n < count; n += clients) {
            const { token, samples } = sessions[n % sessions.length]
            const route = n % routes.length
            const [path, expected] = samples[route]
            const then = performance.now()
            const result = await send(port, path, token)
            times[route].push(+(performance.now() - then).toFixed(3))
            assert.ok(result.equals(expected), routes[route])
        }
    }))
    return { elapsed: performance.now() - start, times: Object.fromEntries(routes.map((route, i) => [route, times[i]])) }
}

if (process.env.BENCH_CONTROL === 'scope-queries') {
    const { measure } = await import('../../bindings/measure.mjs')
    await seed(1, 100)
    activate(true)
    await measure(port, process.argv[3], sessions, sql, reverse)
} else if (process.env.BENCH_CONTROL === 'sync-company') {
    const { measure } = await import('../../sync/company/measure.mjs')
    await seed(1, 2000)
    activate(true)
    await measure(port, sessions, sql, reverse)
} else if (process.env.BENCH_CONTROL === 'sync-batch') {
    const { measure } = await import('../../sync/batch/measure.mjs')
    await seed(1, 2000)
    activate(true)
    await measure(port, process.argv[3], sessions, sql, reverse)
} else if (process.env.BENCH_CONTROL === 'sync-profile') {
    const { profile } = await import('../../sync/measure.mjs')
    await seed(1, 2000)
    activate(true)
    await profile(process.argv[3], sessions, sql, reverse)
} else {
    await load()
}
activate(false)
agent.destroy()

async function load() {
    for (const size of [100, 2000]) {
        await seed(size === 100 ? 1 : 101, size)
        for (let round = 0; round < 2; round++) {
            for (const enabled of (reverse === Boolean(round) ? [false, true] : [true, false])) {
                activate(enabled)
                await Promise.all(sessions.map(async ({ token }, i) => {
                    const other = sessions[(i + 1) % sessions.length]
                    for (const index of [1, 3]) await send(port, other.samples[index][0], token, undefined, 404)
                }))
                for (const clients of (reverse === Boolean(round) ? [1, 8, 32] : [32, 8, 1])) {
                    await batch(clients, 640)
                    sql('select pg_stat_statements_reset()')
                    const result = await batch(clients, 960)
                    const db = JSON.parse(sql(`select json_build_object('plans', sum(plans), 'plan', sum(total_plan_time),
                        'exec', sum(total_exec_time), 'calls', sum(calls)) from pg_stat_statements
                        where userid = 'core_app'::regrole and dbid = (select oid from pg_database where datname=current_database())`))
                    console.log(JSON.stringify({ reverse, size, round, enabled, clients, db, ...result }))
                }
            }
        }
    }
}
