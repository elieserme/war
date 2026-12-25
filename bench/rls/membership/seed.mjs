import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { send } from '../../access/saturation/client.mjs'

export async function seed(control) {
    assert.equal(process.env.PGDATABASE, 'saturation')
    assert.equal(process.env.PGHOST, '127.0.0.1')
    const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
    assert.equal(sql('select count(*) from company'), '0')
    assert.equal(sql('show pg_stat_statements.track_planning'), 'on')
    assert.equal(sql("select relrowsecurity from pg_class where oid='public.color'::regclass"), 'f')
    sql('alter table public.color enable row level security, force row level security')
    // Allow the synthetic branch and both invited users in this disposable database.
    sql('update public.plan set max_stores = 2, max_users = 3 where is_default')
    const password = randomBytes(18).toString('hex') + 'Aa1!'
    async function signup(cnpj) {
        const user = { name: 'Test', email: cnpj + '@example.test', password, acceptTerms: true }
        const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
        const { accessToken } = JSON.parse(await send(control, 'auth/signup', null, { user, company }, 201))
        const { id } = JSON.parse(await send(control, 'colors', accessToken, { name: 'BLUE', rgb: '#aaa' }, 201))
        assert.ok(id)
        return { accessToken, path: 'colors/' + id }
    }
    const owner = await signup('11222333000181')
    const other = await signup('11444777000161')
    const admin = async (path, body) => JSON.parse(await send(control, path, owner.accessToken, body, body ? 201 : 200))
    const roles = new Map((await admin('roles?size=100')).map(r => [r.code, r.id]))
    const profiles = { owner }
    const storeIds = [(await admin('stores'))[0].id, (await admin('stores', { name: 'Branch' })).id]
    for (const [key, codes] of Object.entries({seller: ['seller'], multi: ['seller', 'technician', 'stock_keeper']})) {
        const email = key + '@example.test'
        const roleIds = codes.map(code => roles.get(code))
        await admin('users/invitations', { email, roleIds, storeIds: key === 'multi' ? storeIds : [] })
        const link = sql(`select payload->>'link' from email_outbox where to_email='${email}' and template='invite'`)
        const invite = link.split('token=').at(-1)
        assert.ok(invite)
        profiles[key] = JSON.parse(await send(control, 'auth/invitations/' + invite + '/accept', null,
            { name: 'Benchmark', password }))
    }
    const expected = await send(control, owner.path, owner.accessToken)
    return { sql, owner, other, expected, profiles }
}
