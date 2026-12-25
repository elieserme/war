import assert from 'node:assert/strict'
import { randomBytes, randomUUID } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const ports = process.argv.slice(2)
const reverse = process.env.BENCH_REVERSE === '1'
const seed = ports[reverse ? 1 : 0]
const user = { name: 'Benchmark', email: 'ledger@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
const company = { cnpj: '11222333000181', legalName: 'Benchmark LTDA', tradeName: 'Benchmark', taxRegime: 'mei' }
const token = JSON.parse(await send(seed, 'auth/signup', null, { user, company }, 201)).accessToken
const get = async path => JSON.parse(await send(seed, path, token))
const create = async (path, body) => JSON.parse(await send(seed, path, token, body, 201)).id
const accountId = await create('financial-accounts', { name: 'Test', kind: 'checking', openingBalance: '1000' })
const categoryId = (await get('financial-categories?code=1.02'))[0].id
const titleId = await create('financial-titles', {
    kind: 'receivable', description: 'Teste', categoryId, totalAmount: '2000',
    installments: Array.from({ length: 20 }, () => ({ dueDate: '2025-01-01', amount: '100' }))
})
const list = 'financial-installments?kind=receivable&size=20'
const initial = await send(seed, list, token)
const rows = JSON.parse(initial)
assert.equal(rows.length, 20)
const id = rows[0].id
const detail = 'financial-installments/' + id
const original = await send(seed, detail, token)
assert.deepEqual(JSON.parse(original), rows[0])
const entries = 'financial-transactions?kind=settlement&accountId=' + accountId + '&size=1'
const paid = { accountId, amount: '30', expectedRemaining: '100', interest: '2.10', fine: '1.25', discount: '0.35', paidAt: '2025-01-01' }

if (process.env.BENCH_CONTROL === 'settlement') {
    const { measureSettlements } = await import('./settlement.mjs')
    await measureSettlements({ ports, seed, reverse, token, get, rows, paid, entries, accountId, titleId })
} else {
    await measureCycles()
}
assert.ok((await send(seed, list, token)).equals(initial))
agent.destroy()

async function allocated(port) {
    const res = await fetch('http://127.0.0.1:' + port + '/__allocated')
    assert.equal(res.status, 200)
    const bytes = Number(await res.text())
    assert.ok(Number.isSafeInteger(bytes) && bytes > 0)
    return bytes
}

async function measureCycles() {
    const overhead = []
    for (const port of ports) {
        const samples = []
        for (let i = 0; i < 16; i++) samples.push(await allocated(port))
        overhead.push(samples.slice(5).map((v, i) => v - samples[i + 4]).sort((a, b) => a - b)[5])
    }

    let settlement
    async function measure(index, name, trial, count) {
        const port = ports[index]
        const other = ports[1 - index]
        const times = []
        const start = await allocated(port)
        for (let i = 0; i < count; i++) {
            if (name === 'cycle') {
                const body = { ...paid, id: randomUUID() }
                const t = performance.now()
                const result = await send(port, detail + '/settle', token, body)
                const settled = performance.now() - t
                settlement ??= result
                assert.ok(settlement.equals(result))
                assert.equal(JSON.parse(result).remaining, '70.00')
                const [entry] = JSON.parse(await send(other, entries, token))
                assert.equal(entry.amount, '33.00')
                assert.equal(entry.installmentId, id)
                assert.equal(entry.reversedAt, null)
                const path = 'financial-transactions/' + entry.id + '/reverse'
                const request = { id: randomUUID() }
                const begin = performance.now()
                const refund = await send(port, path, token, request)
                times.push([settled, performance.now() - begin])
                assert.equal(JSON.parse(refund).balanceAfter, '1000.00')
                if (i === 0) {
                    assert.ok((await send(other, path, token, request)).equals(refund))
                    assert.ok((await send(other, detail + '/settle', token, body)).equals(result))
                    assert.ok((await send(other, detail, token)).equals(original))
                }
            } else {
                const t = performance.now()
                const data = await send(port, name === 'list' ? list : detail, token)
                times.push([performance.now() - t])
                assert.ok((name === 'list' ? initial : original).equals(data))
            }
        }
        const bytes = (await allocated(port) - start - overhead[index]) / count
        if (trial) console.log(JSON.stringify({ name, version: index ? 'after' : 'before', trial,
            bytes: Math.round(bytes), times: times.map(pair => pair.map(ms => +ms.toFixed(4))) }))
    }

    for (const name of ['detail', 'list', 'cycle']) {
        for (let trial = 0; trial <= 8; trial++) {
            for (const index of Boolean(trial % 2) !== reverse ? [0, 1] : [1, 0])
                await measure(index, name, trial, trial === 0 ? 3 : name === 'cycle' ? 5 : 30)
        }
    }
    assert.equal((await get('financial-accounts/' + accountId)).currentBalance, '1000.00')
    assert.equal((await get('financial-titles/' + titleId)).paidAmount, '0.00')
    const revisions = await get('financial-titles/' + titleId + '/revisions')
    assert.equal(revisions.filter(r => r.type === 'update').length, 172)
}
