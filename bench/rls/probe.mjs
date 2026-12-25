import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../access/saturation/client.mjs'

const port = process.argv[2]
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = query => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql("select count(*) from company"), '0')
const companies = ['11222333000181', '11444777000161']
const sessions = []
for (const cnpj of companies) {
    const user = { name: 'Test', email: cnpj + '@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const token = JSON.parse(await send(port, 'auth/signup', null, { user, company }, 201)).accessToken
    const { id } = JSON.parse(await send(port, 'colors', token, { name: 'probe', rgb: '#aaa' }, 201))
    assert.ok(id)
    sessions.push({ token, id })
}
const [a, b] = sessions
const read = (session, id, status) => send(port, 'colors/' + id, session.token, undefined, status)
await read(a, a.id, 200)
await read(a, b.id, 404)
const inventory = JSON.parse(sql(`
    select json_build_object('postgres', current_setting('server_version_num'),
        'tables', count(*) filter(where relkind = 'r'),
        'tenant', count(*) filter(where relkind = 'r' and tenant),
        'both', count(*) filter(where relkind = 'r' and tenant and company),
        'policiesEnabled', count(*) filter(where relrowsecurity),
        'activeViews', count(*) filter(where relkind = 'v' and relname like 'active\\_%'),
        'invoker', count(*) filter(where relkind = 'v' and relname like 'active\\_%'
            and reloptions && array['security_invoker=true','security_invoker=on']))
    from (select c.*, exists(select from pg_attribute where attrelid=c.oid and attname='tenant_id') tenant,
        exists(select from pg_attribute where attrelid=c.oid and attname='company_uuid') company
        from pg_class c where relnamespace = 'public'::regnamespace) x`))
console.log(JSON.stringify({inventory}))
sql(`
    insert into company (id, tenant_id, legal_name, trade_name, tax_regime)
    values ('00000000000000', public.core_tenant('11222333000181'), 'Sibling', 'Sibling', 'simples_nacional');
    insert into color (company_uuid, id, name) values (public.core_company('00000000000000'), uuidv7(), 'PROBE');`)
const installed = sql("select count(*) from pg_policy where polrelid='color'::regclass and polname='color_scope'") === '1'
if (!installed) sql(`
    create policy scope on color for all to core_app
        using (tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
           and company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid)
        with check (tenant_id = nullif(current_setting('core.tenant_id', true), '')::uuid
           and company_uuid = nullif(current_setting('core.company_uuid', true), '')::uuid);
`)
sql('alter table color enable row level security, force row level security')
const ownAfter = installed ? 200 : 404
await read(a, a.id, ownAfter)
const created = JSON.parse(await send(port, 'colors', a.token, { name: 'bound', rgb: '#abc' }, 201))
assert.ok(created.id)
await read(a, created.id, ownAfter)
assert.equal(sql("select count(*) from color where name='BOUND' and company_uuid=public.core_company('11222333000181')"), '1')
console.log(JSON.stringify({http: {ownBefore: 200, otherBefore: 404, ownAfter, create: 201, readAfterCreate: ownAfter}}))
agent.destroy()
execFileSync('dotnet', ['bench/rls/bin/Release/net11.0/Isolation.dll'], { stdio: 'inherit' })
