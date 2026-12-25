import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { seed } from '../membership/seed.mjs'
import { agent, send } from '../../access/saturation/client.mjs'

const [group, ticks, ...args] = process.argv.slice(2)
assert.equal(args.length, 8)
const targets = [10, 20, 32, 40].map((pool, i) => ({ pool, port: args[i], pid: args[i+4] }))
const { sql, owner, other, profiles, expected } = await seed(targets[0].port)
const tokens = Object.values(profiles).map(u => u.accessToken)
function meter(pid) {
    const fields = readFileSync('/proc/' + pid + '/stat', 'utf8').split(' ')
    const pg = readFileSync(group + '/cpu.stat', 'utf8').match(/^usage_usec (\d+)/m)[1]
    return { api: (+fields[13] + +fields[14]) / ticks, pg: +pg / 1e6, client: process.cpuUsage() }
}
async function load(port, clients, duration) {
    const samples = []
    const start = performance.now()
    await Promise.all(Array.from({ length: clients }, async (_, i) => {
        let index = i
        do {
            const t = performance.now()
            const result = await send(port, owner.path, tokens[index++ % tokens.length])
            samples.push(performance.now() - t)
            assert.ok(result.equals(expected))
        } while (performance.now() - start < duration)
    }))
    return { elapsed: performance.now() - start, samples }
}
const repeat = process.env.POOL_REPEAT === '1'
const active = repeat ? [targets[1], targets[3]] : targets
for (const { port } of active) {
    for (const token of tokens) await send(port, other.path, token, undefined, 404)
    await send(port, owner.path, other.accessToken, undefined, 404)
    await load(port, 64, 1500)
}
for (let round = 0; round < (repeat ? 6 : 4); round++) {
    for (const clients of repeat ? [64] : round % 2 ? [64, 32, 8] : [8, 32, 64]) {
        for (const offset of repeat ? [0, 1] : [0, 1, 3, 2]) {
            const { port, pool, pid } = active[(offset + round) % active.length]
            await load(port, clients, 600)
            sql('select pg_stat_statements_reset()')
            const before = meter(pid)
            const { elapsed, samples } = await load(port, clients, repeat ? 8000 : 3000)
            const after = meter(pid)
            const client = process.cpuUsage(before.client)
            const db = JSON.parse(sql(`select json_build_array(calls, plans, total_plan_time, total_exec_time, rows)
                from pg_stat_statements where userid = 'core_app'::regrole
                and query like 'select m.status%join membership m%'`))
            const calls = samples.length
            assert.equal(db[0], calls)
            assert.equal(db[4], calls)
            samples.sort((a,b) => a-b)
            const [p50,p95,p99] = [.5,.95,.99].map(p => samples[Math.ceil(p*calls)-1])
            console.log(JSON.stringify({round, clients, pool, calls, elapsed, p50, p95, p99, db,
                pg: after.pg-before.pg, api: after.api-before.api, client: (client.user+client.system)/1e6}))
        }
    }
}
await send(targets[0].port, 'auth/signout', profiles.multi.accessToken, { refreshToken: profiles.multi.refreshToken }, 204)
for (const { port } of targets) await send(port, owner.path, profiles.multi.accessToken, undefined, 401)
agent.destroy()
