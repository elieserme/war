import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../access/saturation/client.mjs'

const [previous, current] = process.argv.slice(2)
const includeUsers = process.env.COMPARE_USERS === '1'
const batchDetail = process.env.BATCH_DETAIL === '1'
const compareScoped = process.env.COMPARE_SCOPED === '1'
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
assert.equal(sql("select relrowsecurity from pg_class where oid='color'::regclass"), 'f')
assert.equal(sql("select count(*) from pg_policy where polrelid='color'::regclass and polname='color_scope'"), '1')
const inventory = sql(`select c.relname from pg_class c join pg_attribute a on a.attrelid=c.oid
    where c.relnamespace='public'::regnamespace and c.relkind='r' and a.attname='tenant_id' order by c.relname`)
console.log(JSON.stringify({ tables: inventory.split('\n'), compareScoped, includeUsers }))
const scopes = []
for (const cnpj of ['11222333000181', '11444777000161']) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token, refreshToken } = JSON.parse(await send(current, 'auth/signup', null, { user, company }, 201))
    const { id } = JSON.parse(await send(current, 'colors', token, { name: 'BLUE' }, 201))
    assert.ok(id)
    scopes.push({ token, id, refreshToken })
}
const [a, b] = scopes
const change = enabled => sql(enabled
    ? 'alter table color enable row level security, force row level security'
    : 'alter table color disable row level security, no force row level security')
const get = (port, session, id, status = 200) => send(port, 'colors/' + id, session.token, undefined, status)
await get(current, a, b.id, 404)
await get(current, b, a.id, 404)
const reference = await get(previous, a, a.id)
assert.ok((await get(current, a, a.id)).equals(reference))
change(true)
if (compareScoped) assert.ok((await get(previous, a, a.id)).equals(reference))
else await get(previous, a, a.id, 404)
await get(current, a, b.id, 404)
await get(current, b, a.id, 404)
for (const session of scopes) {
    const created = JSON.parse(await send(current, 'colors', session.token, { name: 'GREEN' }, 201))
    assert.deepEqual(JSON.parse(await get(current, session, created.id)), created)
}
async function exerciseIsolation(port) {
    for (let i = 0; i < 20; i++) {
        await Promise.all(Array.from({ length: 8 }, async (_, n) => {
            const session = scopes[(i + n) % 2]
            const row = JSON.parse(await get(port, session, session.id))
            assert.equal(row.id, session.id)
            await get(port, session, scopes[(i + n + 1) % 2].id, 404)
        }))
    }
}
if (!compareScoped) change(false)
await exerciseIsolation(previous)
if (!compareScoped) change(true)
await exerciseIsolation(current)
const paths = { detail: 'colors/' + a.id, list: 'colors?sort=name&size=1', count: 'colors/count' }
if (includeUsers) {
    const [owner] = JSON.parse(await send(current, 'users', a.token))
    assert.ok(owner.isOwner)
    paths.users = 'users'
    paths.member = 'users/' + owner.id
    for (const port of [previous, current]) await send(port, paths.member, b.token, undefined, 404)
}
const expected = {}
for (const [name, path] of Object.entries(paths)) expected[name] = await send(current, path, a.token)
assert.ok(expected.detail.equals(reference))
assert.equal(JSON.parse(expected.count), 2)
assert.equal(JSON.parse(expected.list)[0].id, a.id)
for (let round = 0; round <= 9; round++) {
    for (let step = 0; step < 3; step++) {
        const mode = ['previous', 'ready', 'enabled'][(round + step) % 3]
        change(mode === 'enabled' || (compareScoped && mode === 'previous'))
        const port = mode === 'previous' ? previous : current
        for (const [name, path] of Object.entries(paths)) {
            const samples = []
            for (let n = 0; n < 23; n++) {
                const start = performance.now()
                const data = await send(port, path, a.token)
                const ms = performance.now() - start
                assert.ok(data.equals(expected[name]))
                if (n >= 3) samples.push(+ms.toFixed(4))
            }
            if (round) console.log(JSON.stringify({round, mode, name, samples}))
        }
    }
}
change(false)
assert.ok((await get(previous, a, a.id)).equals(reference))
assert.ok((await get(current, a, a.id)).equals(reference))
// Check actual rows returned by the detail command even before policy activation.
await send(current, 'auth/signout', a.token, { refreshToken: a.refreshToken }, 204)
for (const enabled of [false, true]) {
    change(enabled)
    sql('select pg_stat_statements_reset()')
    await get(current, a, a.id, 401)
    await get(current, b, a.id, 404)
    const pattern = batchDetail ? 'select d.id,%join color d on%' : 'select id, name, rgb from color where tenant_id%'
    const returned = () => sql(`select sum(calls), sum(rows) from pg_stat_statements where query like '${pattern}'`)
    assert.equal(returned(), batchDetail ? '2|0' : '1|0')
    await get(current, b, b.id)
    assert.equal(returned(), batchDetail ? '3|1' : '2|1')
}
change(false)
agent.destroy()
