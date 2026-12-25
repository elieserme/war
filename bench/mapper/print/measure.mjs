import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const ports = process.argv.slice(2)
const reverse = process.env.BENCH_REVERSE === '1'
const seed = ports[reverse ? 1 : 0]
const sql = query => execFileSync('psql', ['-XAtq', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
const company = { cnpj: '11222333000181', legalName: 'Benchmark LTDA', tradeName: 'Benchmark', taxRegime: 'mei' }
const user = { name: 'Benchmark', email: 'print@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
const token = JSON.parse(await send(seed, 'auth/signup', null, { user, company }, 201)).accessToken
const read = async path => JSON.parse(await send(seed, path, token))
const create = async (path, body) => JSON.parse(await send(seed, path, token, body, 201)).id
const storeId = (await read('stores'))[0].id
const unitId = (await read('units?code=UN'))[0].id
const productId = await create('products', { sku: 'A', name: 'Item', unitId, salePrice: '10' })
const partner = await create('partners', {
    personType: 'individual', name: 'Teste', isSupplier: true, isCustomer: true,
    phone: '1133334444', mobile: '11999990000',
    addresses: [{ street: 'Rua A', number: '1', complement: 'Sala B', city: 'Campinas', state: 'SP', isDefault: true }]
})
const items = [{ productId, quantity: '1' }]
const cases = [
    ['sale', 'sales-orders', { storeId, customerId: partner, items }],
    ['anonymous', 'sales-orders', { storeId, items }],
    ['service', 'service-orders', { storeId, customerId: partner, contactPhone: '1133335555',
        reportedIssue: 'Teste', equipments: [{ equipmentType: 'Teste' }] }],
    ['purchase', 'purchase-orders', { storeId, supplierId: partner, items: [{ ...items[0], unitCost: '5' }] }]
]

async function allocated(port) {
    const response = await fetch('http://127.0.0.1:' + port + '/__allocated')
    assert.equal(response.status, 200)
    const bytes = Number(await response.text())
    assert.ok(Number.isSafeInteger(bytes) && bytes > 0)
    return bytes
}

const overhead = []
for (const port of ports) {
    const snapshots = []
    for (let i = 0; i < 16; i++) snapshots.push(await allocated(port))
    const deltas = snapshots.slice(5).map((v, i) => v - snapshots[i + 4])
    overhead.push(deltas.sort((a, b) => a - b)[5])
}
for (const [name, resource, body] of cases) {
    const path = resource + '/' + await create(resource, body) + '/print'
    const expected = await send(seed, path, token)
    const doc = JSON.parse(expected)
    assert.equal(doc.company.document, company.cnpj)
    if (name === 'service') assert.equal(doc.customer.phone, body.contactPhone)
    if (name === 'purchase') assert.equal(doc.supplier.address, 'Rua A, 1 — Campinas/SP')
    else assert.ok(doc.contract.body.length > 0)
    for (const port of ports)
        for (let i = 0; i < 8; i++) assert.ok(expected.equals(await send(port, path, token)))
    for (let trial = 1; trial <= 8; trial++) {
        for (const index of Boolean(trial % 2) !== reverse ? [0, 1] : [1, 0]) {
            const port = ports[index]
            sql('select pg_stat_statements_reset()')
            const times = []
            const start = await allocated(port)
            for (let i = 0; i < 30; i++) {
                const t = performance.now()
                const bytes = await send(port, path, token)
                times.push(performance.now() - t)
                assert.ok(expected.equals(bytes))
            }
            const bytes = (await allocated(port) - start - overhead[index]) / times.length
            const calls = Number(sql("select sum(calls) from pg_stat_statements where userid='core_app'::regrole"))
            assert.ok(calls > 0 && calls % times.length === 0)
            console.log(JSON.stringify({ name, trial, version: index ? 'after' : 'before',
                calls: calls / times.length, bytes: Math.round(bytes), times: times.map(ms => +ms.toFixed(4)) }))
        }
    }
}
agent.destroy()
