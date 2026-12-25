import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const profile = process.env.BENCH_CONTROL === 'catalog-profile'
const reverse = profile && process.env.CATALOG_REVERSE === '1'
const balanced = profile && process.env.CATALOG_BALANCED === '1'
const ports = process.argv.slice(2, 4)
const metrics = new Map(ports.map((port, index) => [port, process.argv[4 + index]]))
const [previous, current] = reverse ? ports.reverse() : ports
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
const catalogs = [
    ['cost_center', 'cost-centers', { name: 'Admin' }],
    ['service_order_question', 'service-order-questions', { question: 'Test?', answerType: 'text' }],
]
for (const [table] of catalogs) {
    assert.equal(sql(`select count(*) from pg_policy p join pg_class c on c.oid=p.polrelid
        where c.oid='public.${table}'::regclass and p.polname='${table}_scope'
        and not c.relrowsecurity and not c.relforcerowsecurity`), '1')
}
function activate(enabled) {
    const mode = enabled ? 'enable row level security, force' : 'disable row level security, no force'
    sql(catalogs.map(([table]) => `alter table public.${table} ${mode} row level security`).join(';'))
}
const sessions = []
for (const cnpj of ['11222333000181', '11444777000161']) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token } = JSON.parse(await send(current, 'auth/signup', null, { user, company }, 201))
    const ids = {}
    for (const [, path, body] of catalogs) ids[path] = JSON.parse(await send(current, path, token, body, 201)).id
    sessions.push({ token, ids })
}
const [a, b] = sessions
const paths = new Map()
for (const [, path] of catalogs) {
    const detail = path + '/' + a.ids[path]
    paths.set(path, await send(previous, path, a.token))
    paths.set(detail, await send(previous, detail, a.token))
    assert.deepEqual(JSON.parse(paths.get(path)), [JSON.parse(paths.get(detail))])
}
async function exerciseIsolation(port) {
    await Promise.all(Array.from({ length: 32 }, async (_, i) => {
        const own = sessions[i % 2], other = sessions[1 - i % 2]
        for (const [, path] of catalogs) {
            const rows = JSON.parse(await send(port, path, own.token))
            assert.deepEqual(rows.map(row => row.id), [own.ids[path]])
            await send(port, path + '/' + other.ids[path], own.token, undefined, 404)
        }
    }))
}
if (balanced) await exerciseIsolation(previous)
activate(true)
await exerciseIsolation(current)
// Let recent writes pass the sync feed's settling interval.
await new Promise(resolve => setTimeout(resolve, 5100))
const sync = 'sync/changes?limit=1000'
for (const { token, ids } of [a, b]) {
    const data = JSON.parse(await send(current, sync, token))
    assert.equal(data.more, false)
    assert.deepEqual(data.changes.filter(c => c.entity === 'service_order_question').map(c => c.id), [ids['service-order-questions']])
}
activate(false)
paths.set(sync, await send(previous, sync, a.token))
if (profile) {
    const { measure } = await import('./profile.mjs')
    await measure({ previous, current, reverse, paths, token: a.token, activate, sql, metrics, balanced })
} else {
    await compare()
}
activate(false)
for (const [path, expected] of paths) assert.ok((await send(previous, path, a.token)).equals(expected))
agent.destroy()

async function compare() {
    const modes = ['previous', 'ready', 'enabled']
    for (let round = 0; round <= 9; round++) {
        for (let step = 0; step < 3; step++) {
            const mode = modes[(round + step) % 3]
            activate(mode === 'enabled')
            const port = mode === 'previous' ? previous : current
            for (const [path, expected] of paths) {
                const samples = []
                for (let n = 0; n < 13; n++) {
                    const start = performance.now()
                    const data = await send(port, path, a.token)
                    const elapsed = performance.now() - start
                    assert.ok(data.equals(expected), path.split('/')[0])
                    if (n >= 3) samples.push(+elapsed.toFixed(4))
                }
                const route = path === sync ? 'sync' : path.split('/')[0] + (path.includes('/') ? '/detail' : '/list')
                if (round) console.log(JSON.stringify({ round, mode, route, samples }))
            }
        }
    }
}
