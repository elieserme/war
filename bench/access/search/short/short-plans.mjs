import assert from 'node:assert/strict'
import { sql, signup, seed } from '../catalog.mjs'

const owner = await signup(process.argv[2], '11222333000181')
seed(owner, 0, 100000)
sql('vacuum analyze product')
const ids = sql("select tenant_id, company_uuid from public.company where id='11222333000181'").split('|')
for (const id of ids) assert.match(id, /^[0-9a-f-]{36}$/)
const variants = {
    original: c => `public.search_text(${c})`,
    inline: c => `lower(public.unaccent('public.unaccent'::regdictionary, ${c}))`,
    joined: () => "lower(public.unaccent('public.unaccent'::regdictionary, name || ' ' || sku || ' ' || coalesce(barcode,'')))"
}
for (const term of ['P1', 'pr', '77']) {
    for (const order of ['id', 'sku']) {
        for (let trial = 0; trial < 3; trial++) {
            for (let i = 0; i < 3; i++) {
                const variant = Object.keys(variants)[(trial + i) % 3]
                const fields = variant === 'joined' ? ['name'] : ['name', 'sku', 'barcode']
                const predicate = fields.map(c => `${variants[variant](c)} like public.search_text($3) escape '!'`).join(' or ')
                const result = JSON.parse(sql(`set role core_app;
                    set plan_cache_mode = force_custom_plan;
                    prepare lookup(uuid, uuid, text) as select id, name, sku, barcode from public.product
                    where tenant_id=$1 and company_uuid=$2 and deleted_at is null and (${predicate})
                    order by ${order} limit 20;
                    explain (analyze,buffers,format json,timing off) execute lookup('${ids[0]}','${ids[1]}','%${term}%')`))[0]
                assert.equal(result.Plan['Actual Rows'], term === 'P1' ? 1 : 20)
                const nodes = []
                function visit(node) {
                    nodes.push([node['Node Type'], node['Index Name'], node['Actual Rows'], node['Rows Removed by Filter']])
                    for (const child of node.Plans ?? []) visit(child)
                }
                visit(result.Plan)
                console.log(JSON.stringify({term, order, trial, variant, nodes, ms: result['Execution Time']}))
            }
        }
    }
}
