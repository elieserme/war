import { readFileSync } from 'node:fs'
import assert from 'node:assert/strict'
import { setTimeout as sleep } from 'node:timers/promises'
import { send } from '../../../access/saturation/client.mjs'
import { sampleWaits, questionStats } from './scope/database.mjs'
import { stats } from '../measure.mjs'

const table = 'service_order_question'
const index = 'bench_sync_question_page'
const path = 'service-order-questions/'
const duration = process.env.SYNC_FIXED === '1' ? 6000 : 0
const mixed = process.env.SYNC_MIX === '1'

const compare = process.env.SYNC_COMPARE === '1'
const instrumented = process.env.SYNC_CPU_RUN !== undefined

function cpu(pid) {
    const pg = readFileSync(process.env.SYNC_PG_STAT, 'utf8')
    const api = readFileSync('/proc/' + pid + '/stat', 'utf8').split(' ')
    return {
        pg: Number(pg.match(/^usage_usec (\d+)/m)[1]) / 1000,
        api: (Number(api[13]) + Number(api[14])) * 1000 / Number(process.env.SYNC_TICKS),
    }
}
const time = start => +(performance.now() - start).toFixed(3)

async function drain(port, token, cursor = '') {
    const changes = new Map()
    for (let page = 0; page < 50; page++) {
        const url = 'sync/changes?limit=100' + (cursor ? '&since=' + encodeURIComponent(cursor) : '')
        const feed = JSON.parse(await send(port, url, token))
        for (const c of feed.changes) {
            if (c.entity !== table) continue
            assert.ok(!changes.has(c.id))
            changes.set(c.id, c.op === 'delete' ? null : c.data.question)
        }
        cursor = feed.cursor
        if (!feed.more) return { cursor, changes }
    }
    assert.fail('Unfinished feed')
}

async function block({ port, pid, cores, candidate }, session, other, sql, clients, writePercent) {
    const { token, prefix } = session
    const { changes, cursor } = await drain(port, token)
    assert.equal(changes.size, 2000)
    const ids = [...changes.keys()]
    await send(port, path + ids[0], other.token, undefined, 404)
    await send(port, path + ids[1], other.token, undefined, 404, undefined, 'DELETE')
    const expected = new Map()
    const reads = [], updates = [], deletes = []
    let finished = 0, end
    async function writeOne(offset, i) {
        const id = ids[2 * i + offset]
        assert.ok(id, 'Insufficient distinct questions for window')
        const question = offset ? null : prefix + 'revision-' + i
        expected.set(id, question)
        const start = performance.now()
        await send(port, path + id, token, offset ? undefined : { question, answerType: 'text' },
            204, undefined, offset ? 'DELETE' : 'PUT')
        const samples = offset ? deletes : updates
        samples.push(time(start))
    }
    async function write(offset) {
        for (let i = 0; duration ? performance.now() < end : i < 96; i++)
            await writeOne(offset, i)
        finished++
    }

    const [url, baseline] = session.samples.at(-1)
    const size = JSON.parse(baseline).changes.filter(c => c.entity === table).length
    const totals = Array(10).fill(0)
    let pages = 0
    function record(headers) {
        const trace = headers['x-bench-cpu'].split(',').map(Number)
        assert.equal(trace.length, 11)
        assert.ok(trace.every(x => Number.isFinite(x) && x >= 0))
        const frequency = trace.pop()
        assert.ok(frequency && trace[9] && trace[6] && trace[7] && trace[8])
        for (const [i, value] of trace.entries())
            totals[i] += i >= 6 && i <= 8 ? value : value * 1000 / frequency
        pages++
    }
    async function read(warm) {
        const start = performance.now()
        const body = await send(port, url, token, undefined, 200, instrumented && !warm ? record : undefined)
        if (warm) return assert.ok(body.equals(baseline))
        reads.push(time(start))
        const feed = JSON.parse(body)
        assert.ok(feed.more && feed.changes.length === 100)
        const rows = feed.changes.filter(c => c.entity === table)
        assert.equal(rows.length, size)
        assert.equal(new Set(rows.map(c => c.id)).size, size)
        assert.ok(rows.every(c => changes.get(c.id) === c.data.question && c.data.question.startsWith(prefix)))
    }
    const readers = Array.from({ length: mixed ? clients : clients - 2 })
    await Promise.all(readers.map(async () => {
        for (let i = 0; i < Math.ceil(128 / readers.length); i++) await read(true)
    }))
    sql('select pg_stat_statements_reset()')
    const waits = compare && sampleWaits()
    const before = duration && cpu(pid)
    const start = performance.now()
    end = start + duration
    if (mixed) {
        // One global sequence keeps the operation mix independent of the relative latencies.
        let sent = 0, writes = 0
        await Promise.all(readers.map(async () => {
            while (performance.now() < end) {
                const target = Math.floor(++sent * writePercent / 100)
                if (writes < target) {
                    const n = writes++
                    await writeOne(n % 2, Math.floor(n / 2))
                } else {
                    await read(false)
                }
            }
        }))
        assert.equal(updates.length + deletes.length, Math.floor(sent * writePercent / 100))
    } else {
        await Promise.all([write(0), write(1), ...readers.map(async () => {
            while (duration ? performance.now() < end : finished < 2) await read(false)
        })])
    }
    const elapsed = time(start)
    const fixed = {}
    if (duration) {
        const after = cpu(pid)
        fixed.windowMs = duration
        fixed.pgMs = after.pg - before.pg
        fixed.apiMs = after.api - before.api
        assert.ok(elapsed >= duration && fixed.pgMs > 0 && fixed.apiMs > 0)
    }
    if (instrumented) {
        assert.equal(pages, reads.length)
        fixed.cores = cores
        fixed.trace = totals
    }
    if (compare) {
        fixed.cores = cores
        fixed.candidate = candidate
        fixed.waits = await waits
        fixed.questions = JSON.parse(sql(questionStats))
        assert.equal(fixed.questions[0], reads.length)
    }
    const db = JSON.parse(sql(stats))
    assert.equal(db.questionPage[0], reads.length)
    assert.ok(reads.length > readers.length)
    const wal = Number(sql(`select coalesce(sum(wal_bytes),0) from pg_stat_statements
        where userid = 'core_app'::regrole and query ilike 'update %service_order_question%'`))
    assert.ok(wal > 0)
    return { token, cursor, expected, result: { ...fixed, clients, writePercent, elapsed, reads, updates, deletes, db, wal } }
}

export async function measure(port, sessions, sql, reverse) {
    const blocks = []
    const servers = [{ port, pid: process.env.SYNC_API_PID }]
    if (instrumented) {
        const pids = process.env.SYNC_API_PIDS.split(' ')
        assert.equal(pids.length, 3)
        servers.length = 0
        for (let i = 0; i < 3; i++)
            servers.push({ port: process.argv[2 + i], pid: pids[i], cores: 2 ** i })
    }
    if (compare) {
        const pids = process.env.SYNC_API_PIDS.split(' ')
        assert.equal(pids.length, 4)
        servers.length = 0
        for (const [i, pid] of pids.entries())
            servers.push({ port: process.argv[2 + i], pid, cores: i < 2 ? 1 : 2, candidate: i % 2 === 1 })
        if (reverse) servers.reverse()
    }
    const scenarios = [8, 32].flatMap(clients =>
        (mixed ? [5, 20, 40] : [undefined]).map(percent => [clients, percent]))
    if (reverse) scenarios.reverse()
    for (const indexed of compare ? [false] : reverse ? [true, false] : [false, true]) {
        if (indexed) sql(`create index ${index} on public.service_order_question
            (tenant_id, company_uuid, updated_at, id) where deleted_at is null and updated_at is not null`)
        else if (reverse && !compare) sql(`drop index public.${index}`)
        for (const [clients, percent] of scenarios) {
            if (instrumented && indexed && percent !== 20) continue
            for (let i = 0; i < servers.length; i++) {
                const server = servers[(i + Number(process.env.SYNC_CPU_RUN || 0)) % servers.length]
                const item = await block(server, sessions[blocks.length], sessions.at(-1), sql, clients, percent)
                blocks.push({ ...item, port: server.port })
                console.log(JSON.stringify({ reverse, indexed, ...item.result }))
            }
        }
    }
    await sleep(5500)
    for (const { token, cursor, expected, port: source } of blocks) {
        for (let repeat = 0; repeat < 2; repeat++) {
            const feed = await drain(repeat ? port : source, token, cursor)
            assert.deepEqual(feed.changes, expected)
            assert.equal((await drain(port, token, feed.cursor)).changes.size, 0)
        }
    }
    const updates = blocks.reduce((n, b) => n + b.result.updates.length, 0)
    const deletes = blocks.reduce((n, b) => n + b.result.deletes.length, 0)
    assert.equal(sql(`select count(*) from service_order_question where deleted_at is not null`), String(deletes))
    assert.equal(sql(`select count(*) from service_order_question where question like '%-revision-%' and deleted_at is null`), String(updates))
    for (const action of ['update', 'delete']) {
        assert.equal(sql(`select count(distinct a.entity_id) from audit_logs a join service_order_question q
            on a.entity_id=q.id::text and a.company_uuid=q.company_uuid and a.tenant_id=q.tenant_id
            where a.entity_name='ServiceOrderQuestion' and a.action='${action}' and a.user_id is not null
            and a.new_values->>'question'=q.question and (q.deleted_at is not null) = ('${action}'='delete')`), String(action === 'delete' ? deletes : updates))
    }
    assert.equal(sql("select count(*) from audit_logs where entity_name='ServiceOrderQuestion' and action <> 'create'"), String(updates + deletes))
}
