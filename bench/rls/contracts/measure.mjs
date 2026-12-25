import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const [previous, current] = process.argv.slice(2)
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
assert.equal(sql(`select count(*) from pg_policy p join pg_class c on c.oid = p.polrelid
    where c.oid='public.contract_template'::regclass and p.polname='contract_template_scope'
    and not c.relrowsecurity and not c.relforcerowsecurity`), '1')

function activate(enabled) {
    const mode = enabled ? 'enable row level security, force' : 'disable row level security, no force'
    sql(`alter table public.contract_template ${mode} row level security`)
}

async function setup(cnpj, label) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(16).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token } = JSON.parse(await send(current, 'auth/signup', null, { user, company }, 201))
    const create = async (path, body) => JSON.parse(await send(current, path, token, body, 201)).id
    const storeId = JSON.parse(await send(current, 'stores', token))[0].id
    const customerId = await create('partners', { personType: 'individual', name: 'Test' })
    const order = await create('service-orders', { storeId, customerId, reportedIssue: 'Test',
        equipments: [{ equipmentType: 'Test' }], items: [] })
    const id = await create('contract-templates', { kind: 'service_order', name: label, body: label + ' {{cliente.nome}}' })
    return { id, token, print: 'service-orders/' + order + '/print', label }
}

const sessions = [await setup('11222333000181', 'Alpha'), await setup('11444777000161', 'Beta')]
const [a] = sessions
const paths = { list: 'contract-templates', detail: 'contract-templates/' + a.id, print: a.print }
const reference = {}
for (const [key, path] of Object.entries(paths)) reference[key] = await send(previous, path, a.token)
assert.equal(JSON.parse(reference.print).contract.body, 'Alpha Test')

for (const port of [previous, current]) {
    activate(port === current)
    await Promise.all(Array.from({ length: 32 }, async (_, i) => {
        const own = sessions[i % 2], other = sessions[1 - i % 2]
        const rows = JSON.parse(await send(port, paths.list, own.token))
        assert.deepEqual(rows.map(row => row.id), [own.id])
        await send(port, 'contract-templates/' + other.id, own.token, undefined, 404)
        const response = JSON.parse(await send(port, own.print, own.token))
        assert.equal(response.contract.body, own.label + ' Test')
    }))
}
const modes = ['previous', 'ready', 'enabled']
for (let round = 0; round <= 9; round++) {
    for (let step = 0; step < 3; step++) {
        const mode = modes[(round + step) % 3]
        activate(mode === 'enabled')
        const port = mode === 'previous' ? previous : current
        for (const [route, path] of Object.entries(paths)) {
            const samples = []
            for (let n = 0; n < 13; n++) {
                const start = performance.now()
                const response = await send(port, path, a.token)
                const elapsed = performance.now() - start
                if (route === 'print') assert.deepEqual(JSON.parse(response).contract, JSON.parse(reference.print).contract)
                else assert.ok(response.equals(reference[route]))
                if (n >= 3) samples.push(+elapsed.toFixed(4))
            }
            if (round) console.log(JSON.stringify({ round, mode, route, samples }))
        }
    }
}
activate(false)
assert.ok((await send(previous, paths.detail, a.token)).equals(reference.detail))
assert.equal(JSON.parse(await send(previous, a.print, a.token)).contract.body, 'Alpha Test')
agent.destroy()
