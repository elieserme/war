import assert from 'node:assert/strict'
import { sql, signup, seed, query } from '../catalog.mjs'

const ports = process.argv.slice(2)
assert.equal(ports.length, 2)
const owner = await signup(ports[0], '11222333000181')
const other = await signup(ports[0], '12345678000195')
assert.notEqual(owner.unitId, other.unitId)
assert.equal(sql('select count(distinct tenant_id) from public.company'), '2')
seed(other, 0, 21)
for (const port of ports) {
    for (const page of [0, 1, 2]) await query(port, other, 'pr', 21, page, 'sku')
    await query(port, other, 'P1', 1)
    await query(port, other, 'zz', 0)
}

let previous = -1
for (const size of [100, 1000, 10000, 100000]) {
    seed(owner, previous + 1, size)
    previous = size
    sql('vacuum analyze product')
    for (const [term, sort] of [['P1', ''], ['P1', 'sku'], ['pr', ''], ['SKU000077', ''], ['pro', '']]) {
        const total = term.startsWith('pr') ? size : 1
        const repeats = size === 100 ? 12 : size === 1000 ? 8 : size === 10000 ? 3 : 1
        const run = index => query(ports[index], owner, term, total, 0, sort)
        const reference = await run(0)
        function verify(result) {
            assert.ok(result.body === reference.body)
            assert.equal(result.link, reference.link)
        }
        verify(await run(1))
        for (let trial = 0; trial < 4; trial++) {
            for (const index of trial % 2 ? [1, 0] : [0, 1]) {
                const times = []
                for (let i = 0; i < repeats; i++) {
                    const response = await run(index)
                    verify(response)
                    times.push(response.ms)
                }
                console.log(JSON.stringify({size, term, sort, trial, version: index ? 'after' : 'before', times}))
            }
        }
    }
}
