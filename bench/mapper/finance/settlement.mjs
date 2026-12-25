import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomUUID } from 'node:crypto'
import { send } from '../../access/saturation/client.mjs'

const stages = [
    'auth', 'input', 'begin', 'operationLock', 'replay', 'items', 'installmentLock', 'titleBefore',
    'validation', 'accountLock', 'ledger', 'installmentWrite', 'titleRefresh', 'titleAfter',
    'snapshots', 'titleAudit', 'response', 'operationSave', 'notify', 'commit'
]

function parseTiming(header, duration) {
    assert.ok(header, 'Missing Server-Timing header on settlement')
    const metrics = header.split(', ').map(s => s.split(';dur='))
    assert.deepEqual(metrics.map(([name]) => name), stages)
    const values = metrics.map(([, value]) => Number(value))
    assert.ok(values.every(v => Number.isFinite(v) && v >= 0))
    assert.ok(values.reduce((a, b) => a + b) <= duration)
    return values
}

const sql = query => execFileSync('psql', ['-XAtq', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' })
const stats = `
    select json_build_object('calls', sum(calls), 'plan', sum(total_plan_time),
        'exec', sum(total_exec_time), 'locks', sum(calls) filter (where is_lock),
        'lockPlan', sum(total_plan_time) filter (where is_lock),
        'lockExec', sum(total_exec_time) filter (where is_lock),
        'auditWrite', sum(total_plan_time + total_exec_time) filter (where is_audit),
        'titleRead', sum(total_plan_time + total_exec_time) filter (where is_read),
        'refresh', sum(total_plan_time + total_exec_time) filter (where is_refresh))
    from (select calls, total_plan_time, total_exec_time,
        query ilike '%from active_financial_installment i%for update%' as is_lock,
        query ilike '%insert into public.audit_%' as is_audit,
        (query ilike '%from financial_title %' or query ilike '%from financial_installment %') as is_read,
        query ilike '%update active_financial_title t%' as is_refresh
        from pg_stat_statements where userid = 'core_app'::regrole and toplevel) s`

export async function measureSettlements({ ports, seed, reverse, token, get, rows, paid, entries, accountId, titleId }) {
    const compareRevision = process.env.BENCH_REVISION === '1'
    const compareAudit = process.env.BENCH_AUDIT === '1'
    const targets = rows.slice(0, 10)
    const reference = new Map()
    const pairs = 12
    for (let trial = 0; trial <= pairs; trial++) {
        for (const index of Boolean(trial % 2) !== reverse ? [0, 1] : [1, 0]) {
            const times = []
            const profile = process.env.BENCH_STAGES === '1' ? { stages, samples: [] } : undefined
            let header
            const capture = profile ? headers => { header = headers['server-timing'] } : undefined
            sql('select pg_stat_statements_reset()')
            for (const { id } of targets) {
                const body = { ...paid, id: randomUUID() }
                const start = performance.now()
                const data = await send(ports[index], 'financial-installments/' + id + '/settle', token, body, 200, capture)
                times.push(+(performance.now() - start).toFixed(4))
                if (profile) profile.samples.push(parseTiming(header, times.at(-1)))
                const result = JSON.parse(data)
                assert.equal(result.id, id)
                assert.equal(result.remaining, '70.00')
                if (!reference.has(id)) reference.set(id, data)
                assert.ok(reference.get(id).equals(data))
            }
            const db = JSON.parse(sql(stats))
            if (compareAudit) assert.equal(db.calls, targets.length * (index ? 18 : 20))
            if (compareRevision) assert.equal(db.calls, targets.length * (index ? 17 : 18))
            assert.equal(db.locks, targets.length)
            assert.ok(db.plan >= 0 && db.lockExec > 0)
            const posted = await get(entries.replace('size=1', 'size=' + targets.length))
            assert.deepEqual(new Set(posted.map(e => e.installmentId)), new Set(targets.map(t => t.id)))
            for (const entry of posted) {
                assert.equal(entry.reversedAt, null)
                assert.equal(entry.amount, '33.00')
                await send(seed, 'financial-transactions/' + entry.id + '/reverse', token, { id: randomUUID() })
            }
            assert.equal((await get('financial-accounts/' + accountId)).currentBalance, '1000.00')
            assert.equal((await get('financial-titles/' + titleId)).paidAmount, '0.00')
            if (trial) console.log(JSON.stringify({ trial, index, times, db, profile }))
        }
    }
    const revisions = await get('financial-titles/' + titleId + '/revisions')
    const updates = revisions.filter(r => r.type === 'update')
    assert.equal(updates.length, 4 * (pairs + 1) * targets.length)
    if (compareAudit || compareRevision) {
        // Each block repeats the same ten payments, followed by ten reversals.
        for (const [i, revision] of updates.entries()) {
            const offset = i % (2 * targets.length)
            assert.deepEqual(revision.data, updates[offset].data)
            const count = offset < targets.length ? offset + 1 : 2 * targets.length - offset - 1
            assert.equal(revision.data.paidAmount, (30 * count).toFixed(2))
        }
    }
}
