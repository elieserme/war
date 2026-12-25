import assert from 'node:assert/strict'
import { seed } from './seed.mjs'
import { agent, send } from '../../access/saturation/client.mjs'

const [control, traced] = process.argv.slice(2)
assert.equal(process.env.DATABASE_MAX_CONNECTIONS, '20')
const { sql, owner, other, expected, profiles } = await seed(control)
const sizes = {}
async function sample(profile) {
    let header
    const start = performance.now()
    const data = await send(traced, owner.path, profiles[profile].accessToken, undefined, 200,
        headers => { header = headers['x-bench-membership'] })
    const http = performance.now() - start
    assert.ok(data.equals(expected))
    const ticks = header.split(',').map(BigInt)
    assert.equal(ticks.length, 13)
    const counts = ticks.slice(8,12).map(Number)
    sizes[profile] ??= counts
    assert.deepEqual(counts, sizes[profile])
    const us = ticks.slice(1,8).map((end, i) => Number(end - ticks[i]) * 1e6 / Number(ticks[12]))
    assert.ok(us.every(x => x >= 0) && us.reduce((a,b) => a + b) <= http * 1000)
    return [...us, http * 1000].map(x => +x.toFixed(3))
}
for (const [name, user] of Object.entries(profiles)) {
    for (const port of [control, traced]) {
        await send(port, other.path, user.accessToken, undefined, 404)
        await send(port, owner.path, other.accessToken, undefined, 404)
        assert.ok((await send(port, owner.path, user.accessToken)).equals(expected))
    }
    await sample(name)
    assert.equal(sizes[name][0], name === 'multi' ? 3 : 1)
    assert.equal(sizes[name][3], name === 'multi' ? 2 : 0)
}
async function run(profile, concurrency, count) {
    const results = []
    await Promise.all(Array.from({ length: concurrency }, async () => {
        for (let n = 0; n < count / concurrency; n++) results.push(await sample(profile))
    }))
    assert.equal(results.length, count)
    return results
}
// Exercise the pool before rotating profiles so the first one does not absorb most planning.
if (process.env.PREWARM_POOL === '1') {
    for (const name of Object.keys(profiles)) await run(name, 32, 192)
}
const names = Object.keys(profiles)
for (let round = 0; round < 3; round++) {
    for (let c = 0; c < 3; c++) {
        const concurrency = [1, 8, 32][(c + round) % 3]
        for (let p = 0; p < 3; p++) {
            const profile = names[(p + c + 2 * round) % 3]
            await run(profile, concurrency, Math.max(16, concurrency * 4))
            sql('select pg_stat_statements_reset()')
            const reads = await run(profile, concurrency, 96)
            const db = JSON.parse(sql(`
                select json_build_array(calls, plans, total_plan_time, total_exec_time, rows)
                from pg_stat_statements where userid = 'core_app'::regrole
                and query like 'select m.status%join membership m%'`))
            assert.equal(db[0], reads.length)
            assert.equal(db[4], reads.length)
            console.log(JSON.stringify({ round, concurrency, profile, counts: sizes[profile], db, reads }))
        }
    }
}
const { accessToken, refreshToken } = profiles.multi
await send(control, 'auth/signout', accessToken, { refreshToken }, 204)
for (const port of [control, traced]) await send(port, owner.path, accessToken, undefined, 401)
agent.destroy()
