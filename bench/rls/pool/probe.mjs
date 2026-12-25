import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { readFileSync } from 'node:fs'
import { agent } from '../../access/saturation/client.mjs'
import { seed } from '../membership/seed.mjs'

const { sql } = await seed(process.argv[2])
agent.destroy()
const source = readFileSync('core/src/Decisao.Core.Api/Infrastructure/Security/MembershipReader.cs', 'utf8')
const access = source.split('internal const string AccessSql = """')[1].split('"""')[0].trim()
assert.ok(access.startsWith('select m.status'))
execFileSync('dotnet', ['bench/rls/bin/Release/net11.0/Isolation.dll', 'membership'],
    { input: access, stdio: ['pipe','inherit','inherit'] })
const psql = input => execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1'], { input, encoding: 'utf8' })
function compact(node) {
    const fields = ['Node Type','Relation Name','Index Name','Actual Rows','Actual Loops','Rows Removed by Filter',
        'Shared Hit Blocks','Shared Read Blocks','Sort Method','Plan Rows']
    const result = Object.fromEntries(fields.filter(k => k in node).map(k => [k,node[k]]))
    if (node.Plans) result.Plans = node.Plans.map(compact)
    return result
}
for (const scaled of [false,true]) {
    if (scaled) psql(readFileSync('bench/rls/pool/scale.sql'))
    sql('analyze membership, membership_role, membership_store, custom_user, refresh_token, company, role, invoice, subscription')
    const counts = JSON.parse(sql(`select json_build_array((select count(*) from membership),
        (select count(*) from membership_role),(select count(*) from membership_store),(select count(*) from refresh_token))`))
    for (const mode of ['force_generic_plan','force_custom_plan']) {
        const [result] = JSON.parse(psql(`
            set role core_app;
            select m.id as member, t.family_id as family
            from membership m join public.custom_user u on u.id=m.user_id
            join public.refresh_token t on t.tenant_id=m.tenant_id and t.company_uuid=m.company_uuid and t.user_id=m.user_id
            where m.tenant_id=public.core_tenant('11222333000181') and m.company_uuid=public.core_company('11222333000181')
              and u.email='multi@example.test' and m.deleted_at is null and t.revoked_at is null
            \\gset
            set plan_cache_mode=${mode};
            prepare access_query(uuid,text,uuid,integer) as ${access};
            explain (analyze, buffers, timing off, format json)
                execute access_query(:'member','11222333000181',:'family',7);
        `))
        assert.equal(result.Plan['Actual Rows'], 1)
        console.log(JSON.stringify({ scaled, mode, counts, plan: compact(result.Plan) }))
    }
}
