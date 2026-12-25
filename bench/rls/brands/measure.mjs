import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const [previous, current] = process.argv.slice(2)
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
const tables = ['brand', 'brand_model']
for (const table of tables) {
    assert.equal(sql(`select count(*) from pg_policy p join pg_class c on c.oid=p.polrelid
        where c.oid='public.${table}'::regclass and p.polname='${table}_scope'
        and not c.relrowsecurity and not c.relforcerowsecurity`), '1')
}
function activate(enabled) {
    sql(tables.map(table => {
        const mode = enabled.includes(table) ? 'enable row level security, force' : 'disable row level security, no force'
        return `alter table public.${table} ${mode} row level security`
    }).join(';'))
}
async function setup(cnpj, label) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(16).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token } = JSON.parse(await send(current, 'auth/signup', null, { user, company }, 201))
    const ids = []
    for (let i = 0; i < 21; i++) {
        const name = 'Brand' + String(i).padStart(2, '0')
        const models = [3, 1, 2].map(n => ({ name: label + n }))
        const row = JSON.parse(await send(current, 'brands', token, { name, models }, 201))
        assert.deepEqual(row.models.map(m => m.name), models.map(m => m.name))
        ids.push(row.id)
    }
    return { token, label, ids }
}
const sessions = [await setup('11222333000181', 'A'), await setup('11444777000161', 'B')]
const [a] = sessions
const paths = { full: 'brands?sort=name&size=20', partial: 'brands?sort=name&size=20&page=1',
    detail: 'brands/' + a.ids[0], sync: 'sync/changes?limit=1000' }
await new Promise(resolve => setTimeout(resolve, 5100))
function content(route, response, session = a) {
    if (route !== 'sync') return response
    const page = JSON.parse(response)
    assert.equal(page.more, false)
    const brands = page.changes.filter(c => c.entity === 'brand')
    assert.equal(brands.length, 21)
    for (const row of brands) {
        assert.ok(session.ids.includes(row.id))
        assert.deepEqual(row.data.models.map(m => m.name), [3, 1, 2].map(n => session.label + n))
    }
    return Buffer.from(JSON.stringify(brands))
}
const reference = {}
for (const [route, path] of Object.entries(paths)) reference[route] = content(route, await send(previous, path, a.token))
async function verify(port) {
    await Promise.all(Array.from({ length: 32 }, async (_, i) => {
        const own = sessions[i % 2], other = sessions[1 - i % 2]
        const partial = i % 4 >= 2
        const rows = JSON.parse(await send(port, partial ? paths.partial : paths.full, own.token))
        assert.deepEqual(rows.map(row => row.id), partial ? own.ids.slice(20) : own.ids.slice(0, 20))
        for (const row of rows) assert.deepEqual(row.models.map(m => m.name), [3, 1, 2].map(n => own.label + n))
        await send(port, 'brands/' + other.ids[0], own.token, undefined, 404)
    }))
}
await verify(previous)
for (const enabled of [['brand'], ['brand_model'], tables]) {
    activate(enabled)
    await verify(current)
}
async function concurrent() {
    activate([])
    for (const [route, path] of Object.entries(paths)) {
        const requests = await Promise.all(sessions.map(async session => {
            const url = route === 'detail' ? 'brands/' + session.ids[0] : path
            const expected = content(route, await send(current, url, session.token), session)
            return async () => {
                const start = performance.now()
                const response = await send(current, url, session.token)
                const elapsed = performance.now() - start
                assert.ok(content(route, response, session).equals(expected), route)
                return elapsed
            }
        }))
        for (const clients of [8, 32]) {
            for (let round = 1; round <= 4; round++) {
                for (const enabled of [round % 2 === 0, round % 2 !== 0]) {
                    activate(enabled ? tables : [])
                    const workers = Array.from({ length: clients }, (_, i) => i)
                    await Promise.all(workers.map(i => requests[i % 2]()))
                    const start = performance.now()
                    const samples = (await Promise.all(workers.map(async i => {
                        const times = []
                        for (let j = 0; j < 128 / clients; j++) times.push(await requests[(i+j) % 2]())
                        return times
                    }))).flat()
                    const rps = samples.length * 1000 / (performance.now() - start)
                    samples.sort((a,b) => a-b)
                    const percentile = p => +samples[Math.ceil(p * samples.length) - 1].toFixed(3)
                    console.log(JSON.stringify({ route, clients, round, enabled, rps: Math.round(rps),
                        p50: percentile(.5), p95: percentile(.95) }))
                }
            }
        }
    }
}
if (process.env.BRAND_LOAD === '1') await concurrent()
else await sequential()

async function sequential() {
    const modes = ['previous', 'ready', 'enabled']
    for (let round = 0; round <= 9; round++) {
        for (let step = 0; step < 3; step++) {
            const mode = modes[(round + step) % 3]
            activate(mode === 'enabled' ? tables : [])
            const port = mode === 'previous' ? previous : current
            for (const [route, path] of Object.entries(paths)) {
                const samples = []
                for (let n = 0; n < 13; n++) {
                    const start = performance.now()
                    const response = await send(port, path, a.token)
                    const elapsed = performance.now() - start
                    assert.ok(content(route, response).equals(reference[route]), route)
                    if (n >= 3) samples.push(+elapsed.toFixed(4))
                }
                if (round) console.log(JSON.stringify({ round, mode, route, samples }))
            }
        }
    }
}
activate([])
for (const [route, path] of Object.entries(paths))
    assert.ok(content(route, await send(previous, path, a.token)).equals(reference[route]))
agent.destroy()
