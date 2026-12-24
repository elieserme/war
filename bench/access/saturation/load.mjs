import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { Worker } from 'node:worker_threads'
import { send, runClients, agent } from './client.mjs'

const [mode, group, ticks, oldPort, newPort, oldPid, newPid] = process.argv.slice(2)
const versions = [{ name: 'before', port: oldPort, pid: oldPid }, { name: 'after', port: newPort, pid: newPid }]
const threads = Number(process.env.BENCH_THREADS ?? 1)
assert.ok([1, 2].includes(threads))
const workers = []
const sql = query => execFileSync('psql', ['-XAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
const password = randomBytes(18).toString('hex') + 'Aa1!'
const clients = []
const profiles = ['owner', 'seller', 'multi']
const profile = process.env.BENCH_PROFILE ?? 'mixed'
const baseline = process.env.BENCH_BASELINE ?? 'separate'
const workload = process.env.BENCH_CONTROL ?? 'detail'
assert.ok(['detail', 'list', 'catalog'].includes(workload))
const control = workload === 'list'
const catalog = workload === 'catalog'
const split = process.env.BENCH_SPLIT === '1'
const deferred = baseline === 'aggregated'
assert.ok(!deferred || catalog)
assert.ok(!split || catalog)
const durationMs = Number(process.env.BENCH_DURATION_MS ?? 2500)
const warmupMs = Number(process.env.BENCH_WARMUP_MS ?? 500)
for (const ms of [durationMs, warmupMs]) assert.ok(Number.isSafeInteger(ms) && ms > 0)
assert.ok(profile === 'mixed' || profiles.includes(profile))
assert.ok(['separate', 'joined', 'aggregated'].includes(baseline))

function cnpj(index) {
    let digits = String(12345678 + index) + '0001'
    for (const weights of ['543298765432', '6543298765432']) {
        const r = [...digits].reduce((sum, digit, i) => sum + digit * weights[i], 0) % 11
        digits += r < 2 ? 0 : 11 - r
    }
    return digits
}

async function seed(index) {
    const company = { cnpj: cnpj(index), legalName: 'Benchmark LTDA', tradeName: 'Benchmark ' + index, taxRegime: 'mei' }
    const user = { name: 'Benchmark', email: 'owner' + index + '@example.test', password, acceptTerms: true }
    const owner = JSON.parse(await send(oldPort, 'auth/signup', null, { user, company }, 201)).accessToken
    const get = async (path, body) => JSON.parse(await send(oldPort, path, owner, body, body ? 201 : 200))
    const roles = new Map((await get('roles?size=100')).map(r => [r.code, r.id]))
    const users = [owner]
    for (const codes of [['seller'], ['seller', 'technician', 'stock_keeper']]) {
        const email = 'member' + index + '-' + users.length + '@example.test'
        await get('users/invitations', { email, roleIds: codes.map(code => roles.get(code)) })
        const link = sql(`select payload->>'link' from email_outbox where to_email='${email}' and template='invite'`)
        const invite = link.split('token=').at(-1)
        users.push(JSON.parse(await send(oldPort, 'auth/invitations/' + invite + '/accept', null,
            { name: 'Benchmark', password })).accessToken)
    }
    const unit = (await get('units?code=UN'))[0]
    const paths = []
    for (let i = 0; i < 8; i++) {
        const category = await get('product-categories', { name: 'Grupo ' + i })
        const color = await get('colors', { name: 'Cor ' + i })
        const product = await get('products', { sku: 'P' + i, name: 'Produto ' + i, categoryId: category.id,
            unitId: unit.id, salePrice: 10 })
        paths.push('products/' + product.id, 'colors/' + color.id, 'product-categories/' + category.id, 'units/' + unit.id)
    }
    for (const [profile, token] of users.entries()) {
        const samples = []
        for (const path of paths) {
            const data = await send(oldPort, path, token)
            assert.ok((await send(newPort, path, token)).equals(data))
            const row = JSON.parse(data)
            assert.equal(row.id, path.split('/')[1])
            if (path.startsWith('products/')) assert.equal(row.costPrice === null, profile === 1)
            samples.push({ path, data })
        }
        clients.push({ token, samples, profile, company: index })
    }
}

function meter(pid) {
    const fields = readFileSync('/proc/' + pid + '/stat', 'utf8').split(' ')
    const groupCpu = Object.fromEntries(readFileSync(group + '/cpu.stat', 'utf8').trim().split('\n')
        .map(line => line.split(' ')))
    return { api: (+fields[13] + +fields[14]) / ticks, pg: +groupCpu.usage_usec / 1e6,
        throttled: +(groupCpu.nr_throttled ?? 0), client: process.cpuUsage() }
}

function percentiles(times) {
    times.sort((a, b) => a - b)
    const n = times.length
    return { p50: times[Math.ceil(n / 2) - 1], p95: times[Math.ceil(n * .95) - 1], p99: times[Math.ceil(n * .99) - 1] }
}

async function load(version, concurrency, duration, operation) {
    const times = []
    const counts = Array(clients.length).fill(0)
    const begin = meter(version.pid)
    const start = performance.now()
    assert.equal(concurrency % threads, 0)
    const results = threads === 1
        ? [await runClients(clients, version.port, concurrency, duration, 0, 1, operation)]
        : await Promise.all(workers.map(worker => new Promise(resolve => {
            worker.once('message', resolve)
            worker.postMessage({ port: version.port, concurrency, duration, operation })
        })))
    const seconds = (performance.now() - start) / 1000
    const end = meter(version.pid)
    const cpu = process.cpuUsage(begin.client)
    const operations = { list: 0, search: 0, detail: 0 }
    const latency = {}
    for (const result of results) {
        for (const [kind, values] of Object.entries(result.times)) {
            if (catalog) operations[kind] += values.length
            for (const ms of values) times.push(ms)
        }
        result.counts.forEach((n, i) => { counts[i] += n })
    }
    if (split) {
        for (const kind of Object.keys(operations)) {
            if (operations[kind]) latency[kind] = percentiles(results.flatMap(r => r.times[kind] ?? []))
        }
    }
    const n = times.length
    return { requests: n, seconds, rps: n / seconds, ...percentiles(times), ...(split && { operation, latency }),
        apiCores: (end.api - begin.api) / seconds, pgCores: (end.pg - begin.pg) / seconds,
        clientCores: (cpu.user + cpu.system) / 1e6 / seconds, throttled: end.throttled - begin.throttled, counts, ...(catalog && { operations }) }
}

for (let i = 0; i < 4; i++) await seed(i)
for (const [i, client] of clients.entries()) {
    const other = clients[(i + 3) % clients.length]
    for (const { port } of versions)
        for (const sample of other.samples.slice(0, 4))
            await send(port, sample.path, client.token, null, 404)
}
if (profile !== 'mixed') {
    const selected = clients.filter(client => profiles[client.profile] === profile)
    clients.splice(0, clients.length, ...selected)
}
if (control) {
    const path = 'colors?size=20'
    for (const client of clients) {
        const data = await send(oldPort, path, client.token)
        assert.ok((await send(newPort, path, client.token)).equals(data))
        assert.equal(JSON.parse(data).length, 8)
        client.samples = [{ path, data }]
    }
}
if (catalog) {
    assert.ok(baseline === 'joined' || deferred)
    assert.equal(profile, 'mixed')
    for (const client of clients) {
        const products = client.samples.filter(s => s.path.startsWith('products/'))
        const samples = []
        for (const [i, detail] of products.entries()) {
            const path = i % 2 ? 'products?q=P' + i + '&size=5&page=0' : 'products?size=20&page=0'
            const data = await send(oldPort, path, client.token)
            assert.ok((await send(newPort, path, client.token)).equals(data))
            const rows = JSON.parse(data)
            assert.equal(rows.length, i % 2 ? 1 : 8)
            assert.ok(rows.some(row => 'products/' + row.id === detail.path))
            for (const row of rows) assert.equal(row.costPrice === null, client.profile === 1)
            samples.push({ path, data, kind: i % 2 ? 'search' : 'list' }, { ...detail, kind: 'detail' })
        }
        client.samples = samples
    }
    // Give sellers half of the catalog sessions.
    clients.push(...clients.filter(c => c.profile === 1))
}
if (threads > 1) {
    for (let offset = 0; offset < threads; offset++)
        workers.push(new Worker(new URL('./client.mjs', import.meta.url),
            { workerData: { clients, offset, stride: threads } }))
}
sql('VACUUM ANALYZE')
console.error('Verified company and role boundaries')
const levels = (process.env.BENCH_LEVELS ?? "2,8,20,48").split(",").map(Number)
for (const concurrency of levels) {
    assert.ok(Number.isInteger(concurrency) && concurrency >= 1 && concurrency <= 64)
    for (let trial = 1; trial <= 4; trial++) {
        const scenarios = split ? ['list', 'search', 'detail', 'mixed'] : [undefined]
        for (let i = 0; i < scenarios.length; i++) {
            const operation = scenarios[(i + trial - 1) % scenarios.length]
            for (const version of trial % 2 ? versions : versions.toReversed()) {
                await load(version, concurrency, warmupMs, operation)
                sql('select pg_stat_statements_reset()')
                const stats = await load(version, concurrency, durationMs, operation)
                const [calls, execMs, rows, accessCalls, accessExecMs] = sql(`
                    select sum(calls), sum(total_exec_time), sum(rows),
                           sum(calls) filter (where query like '%membership_role%'),
                           sum(total_exec_time) filter (where query like '%membership_role%')
                    from pg_stat_statements where userid='core_app'::regrole and query not ilike 'set local plan_cache_mode%'
                `).split('|').map(Number)
                if (split) assert.equal(accessCalls, stats.requests)
                const separate = baseline === 'separate' && version.name === 'before'
                const { list, search, detail } = stats.operations ?? {}
                if (catalog) {
                    assert.equal(list + search + detail, stats.requests)
                    if (!split || operation === 'mixed') assert.ok(Math.min(list, search, detail) > 0)
                    else assert.equal(stats.operations[operation], stats.requests)
                }
                const skipped = deferred && version.name === 'after' ? search : 0
                assert.equal(calls, catalog ? 3 * (list + search) + detail - skipped : stats.requests * (control ? 3 : separate ? 2 : 1))
                assert.ok(stats.counts.every(x => x > 0))
                const multi = stats.counts.reduce((sum, n, i) => sum + (clients[i].profile === 2 ? n : 0), 0)
                const expectedRows = catalog ? 10 * list + 3 * search + detail - skipped : stats.requests * (control ? 10 : separate ? 2 : 1)
                if (deferred) assert.equal(rows, expectedRows)
                if (baseline === 'joined') assert.equal(rows, expectedRows + (version.name === 'before' ? 2 * multi : 0))
                console.log(JSON.stringify({ mode, threads, profile, baseline, control, workload, durationMs, warmupMs, concurrency, trial,
                    version: version.name, ...(deferred && { skipped }), ...stats, calls, execMs, rows, ...(split && { accessExecMs }) }))
            }
        }
    }
}
agent.destroy()
for (const worker of workers) await worker.terminate()
