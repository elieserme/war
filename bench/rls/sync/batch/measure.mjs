import assert from 'node:assert/strict'
import { setTimeout as sleep } from 'node:timers/promises'
import { send } from '../../../access/saturation/client.mjs'
import { explain, stats } from '../measure.mjs'

const extended = process.env.SYNC_EXTENDED === '1'
const posts = extended ? 128 : 32
const pages = extended ? 960 : 192

async function drain(port, token, cursor = '') {
    const ids = []
    for (let page = 0; page < 100; page++) {
        const path = 'sync/changes?limit=500' + (cursor ? '&since=' + encodeURIComponent(cursor) : '')
        const feed = JSON.parse(await send(port, path, token))
        ids.push(...feed.changes.filter(c => c.entity === 'service_order_question').map(c => c.id))
        cursor = feed.cursor
        if (!feed.more) return { ids, cursor }
    }
    assert.fail('Feed did not finish')
}

async function run(port, readers, writers, clients, count) {
    const reads = [], writes = []
    const start = performance.now()
    let lastRead
    const reading = Array.from({ length: clients - writers.length }, async (_, i) => {
        for (let n = i; n < count; n += clients - writers.length) {
            const { token, samples } = readers[n % readers.length]
            const [path, expected] = samples.at(-1)
            const then = performance.now()
            const result = await send(port, path, token)
            lastRead = performance.now()
            reads.push(+(lastRead - then).toFixed(3))
            assert.ok(result.equals(expected), 'Read changed')
        }
    })
    let overlap = 0
    const writing = writers.map(async ({ token, ids, offset }) => {
        for (let n = 0; n < posts; n++) {
            const body = { question: 'Write ' + (offset + ids.length), answerType: 'text' }
            const then = performance.now()
            const result = await send(port, 'service-order-questions', token, body, 201)
            writes.push(+(performance.now() - then).toFixed(3))
            if (reads.length < count) overlap++
            const { id } = JSON.parse(result)
            assert.ok(id)
            ids.push(id)
        }
    })
    await Promise.all([...reading, ...writing])
    assert.ok(!writers.length || overlap > 0)
    return { reads, writes, overlap, readMs: lastRead - start, elapsed: performance.now() - start }
}

export async function measure(before, after, sessions, sql, reverse) {
    const readers = sessions.slice(0, -2)
    const writers = sessions.slice(-2)
    const audits = () => Number(sql("select count(*) from audit_logs where entity_name = 'ServiceOrderQuestion'"))
    const index = 'bench_sync_question_page'
    for (const indexed of reverse ? [true, false] : [false, true]) {
        if (indexed) sql(`create index ${index} on public.service_order_question
            (tenant_id, company_uuid, updated_at, id) where deleted_at is null and updated_at is not null`)
        else if (reverse) sql(`drop index public.${index}`)
        sql('vacuum (analyze) public.service_order_question')
        const initial = audits()
        const indexBytes = indexed ? Number(sql(`select pg_relation_size('public.${index}')`)) : 0
        const plan = explain(sql, 77)
        for (const writer of writers) {
            const original = await drain(before, writer.token)
            assert.ok(original.ids.length >= 2000)
            assert.deepEqual((await drain(after, writer.token)).ids, original.ids)
            writer.cursor = original.cursor
            writer.offset = original.ids.length
            writer.ids = []
        }
        for (const clients of reverse ? [32, 8] : [8, 32]) {
            for (const concurrent of [false, true]) {
                for (const batched of reverse ? [true, false] : [false, true]) {
                    const port = batched ? after : before
                    await run(port, readers, [], clients, 128)
                    sql('select pg_stat_statements_reset()')
                    const result = await run(port, readers, concurrent ? writers : [], clients, pages)
                    const db = JSON.parse(sql(stats))
                    assert.equal(db.questionPage[0], pages)
                    console.log(JSON.stringify({ reverse, indexed, batched, clients, concurrent, indexBytes, plan, db, ...result }))
                }
            }
        }
        assert.equal(audits() - initial, 8 * posts)
        await sleep(5500)
        for (const { token, ids, cursor } of writers) {
            assert.equal(new Set(ids).size, 4 * posts)
            for (const port of [before, after]) {
                const replay = await drain(port, token, cursor)
                assert.deepEqual(replay.ids.sort(), ids.sort())
            }
        }
    }
}
