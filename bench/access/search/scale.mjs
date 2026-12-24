import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'

const ports = process.argv.slice(2)
const sql = query => execFileSync('psql', ['-XAtq', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
const signup = await fetch('http://127.0.0.1:' + ports[0] + '/v1/auth/signup', {
    method: 'POST', headers: { 'Content-Type': 'application/json', Connection: 'close' },
    body: JSON.stringify({
        company: { cnpj: '11222333000181', legalName: 'Benchmark LTDA', tradeName: 'Benchmark', taxRegime: 'mei' },
        user: { name: 'Benchmark', email: 'bench@example.test', password: randomBytes(18).toString('hex') + 'Aa1!', acceptTerms: true }
    })
})
assert.equal(signup.status, 201)
const headers = { Connection: 'close', Authorization: 'Bearer ' + (await signup.json()).accessToken }
const unit = await fetch('http://127.0.0.1:' + ports[0] + '/v1/units?code=UN', { headers })
const unitId = (await unit.json())[0].id
assert.match(unitId, /^[0-9a-f-]{36}$/)
const scope = "from public.company where id='11222333000181'"
assert.equal(sql('select count(*) ' + scope), '1')
const conditions = ['name', 'sku', 'barcode'].map((c, i) =>
    "public.search_text(" + c + ") like public.search_text($" + (i + 3) + ") escape '!'").join(' or ')

function plans(term, projection, mode) {
    assert.match(term, /^[a-zA-Z0-9]+$/)
    assert.match(projection, /^[a-z_, 0-9]+$/)
    const [tenant, company] = sql('select tenant_id, company_uuid ' + scope).split('|')
    const result = {}
    for (const part of ['count', 'page']) {
        const page = part === 'page'
        const plan = JSON.parse(sql(`set role core_app;
            set plan_cache_mode = ${mode};
            prepare search(uuid,uuid,text,text,text) as select ${page ? projection : 'count(*)'} from product
            where tenant_id=$1 and company_uuid=$2 and deleted_at is null and (${conditions})
            ${page ? 'order by id offset 0 limit 5' : ''};
            explain (analyze,buffers,format json,timing off)
            execute search('${tenant}','${company}','%${term}%','%${term}%','%${term}%')`))[0]
        const nodes = []
        function visit(node) {
            nodes.push({ type: node['Node Type'], index: node['Index Name'], rows: node['Actual Rows'],
                removed: node['Rows Removed by Filter'], recheck: node['Rows Removed by Index Recheck'],
                hits: node['Shared Hit Blocks'], reads: node['Shared Read Blocks'] })
            for (const child of node.Plans ?? []) visit(child)
        }
        visit(plan.Plan)
        result[part] = { ms: plan['Execution Time'], nodes }
    }
    return result
}

async function query(port, term, total) {
    const start = performance.now()
    const response = await fetch('http://127.0.0.1:' + port + '/v1/products?q=' + term + '&size=5&page=0', { headers })
    const body = await response.text()
    const ms = performance.now() - start
    assert.equal(response.status, 200)
    assert.equal(response.headers.get('x-total-count'), String(total))
    const link = response.headers.get('link').replaceAll('127.0.0.1:' + port, 'localhost')
    assert.equal(link.includes('rel="next"'), total > 5)
    assert.equal(JSON.parse(body).length, Math.min(total, 5))
    return { body, link, ms }
}

let previous = 0
for (const size of [1000, 10000, 100000]) {
    sql(`insert into product (tenant_id,company_uuid,id,unit_id,active,allow_fraction,average_cost,controls_stock,
        cost_price,kind,min_stock,name,origin,sale_price,sku,barcode,tags)
        select tenant_id,company_uuid,uuidv7(),'${unitId}',true,false,0,true,0,'product',0,
        'Produto ' || i,0,10,case when i=1 then 'P1' else 'SKU' || lpad(i::text,6,'0') end,
        (7890000000000+i)::text,'{}' from public.company cross join generate_series(${previous + 1},${size}) i
        where id='11222333000181'`)
    previous = size
    sql('vacuum analyze product')
    assert.equal(+sql('select count(*) from product'), size)
    for (const [term,total] of [['SKU000777',1],['P1',1],['Produto',size]]) {
        sql('select pg_stat_statements_reset()')
        const reference = await query(ports[0], term, total)
        const projection = sql(`select split_part(split_part(query,' from product ',1),'select ',2)
            from pg_stat_statements where userid='core_app'::regrole and query like 'select id,% from product %'`)
        assert.ok(projection.startsWith('id,'), projection)
        for (const mode of ['force_custom_plan', 'force_generic_plan'])
            console.log(JSON.stringify({ size, term, mode, plans: plans(term, projection, mode) }))
        const verify = result => {
            assert.equal(result.body, reference.body)
            assert.equal(result.link, reference.link)
        }
        verify(await query(ports[1], term, total))
        const repeats = size === 100000 ? 3 : size === 10000 ? 10 : 20
        for (let trial = 1; trial <= 4; trial++) {
            for (const version of trial % 2 ? [0,1] : [1,0]) {
                sql('select pg_stat_statements_reset()')
                const times = []
                for (let i = 0; i < repeats; i++) {
                    const response = await query(ports[version], term, total)
                    verify(response)
                    times.push(response.ms)
                }
                const [calls, counts, countMs, pageMs, settings] = sql(`select sum(calls),
                    coalesce(sum(calls) filter(where query like 'select count(*) from product %'),0),
                    coalesce(sum(total_exec_time) filter(where query like 'select count(*) from product %'),0),
                    sum(total_exec_time) filter(where query like 'select id,% from product %'),
                    coalesce(sum(calls) filter(where query ilike 'set local plan_cache_mode%'),0)
                    from pg_stat_statements where userid='core_app'::regrole`).split('|').map(Number)
                assert.equal(counts, version && total < 5 ? 0 : repeats)
                assert.ok(settings <= (version ? repeats + counts : 0))
                assert.equal(calls, repeats * 2 + counts + settings)
                assert.ok(pageMs > 0)
                console.log(JSON.stringify({ size, term, trial, version: version ? 'after' : 'before',
                    calls, counts, countMs, pageMs, settings, times }))
            }
        }
    }
}
