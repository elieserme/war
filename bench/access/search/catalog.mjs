import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'

const sql = query => execFileSync('psql', ['-XAtq', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
const base = port => 'http://127.0.0.1:' + port + '/v1/'

async function signup(port, cnpj) {
    const email = 'bench' + cnpj + '@example.test'
    const password = randomBytes(18).toString('hex') + 'Aa1!'
    const res = await fetch(base(port) + 'auth/signup', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
            company: { cnpj, legalName: 'Benchmark LTDA', tradeName: 'Benchmark', taxRegime: 'mei' },
            user: { name: 'Benchmark', email, password, acceptTerms: true }
        })
    })
    assert.equal(res.status, 201)
    const headers = { Authorization: 'Bearer ' + (await res.json()).accessToken }
    const unit = await fetch(base(port) + 'units?code=UN', { headers })
    const unitId = (await unit.json())[0].id
    assert.match(unitId, /^[0-9a-f-]{36}$/)
    return { cnpj, headers, unitId, email, password }
}

function seed({ cnpj, unitId }, first, last) {
    assert.match(cnpj, /^\d{14}$/)
    sql(`insert into product (tenant_id,company_uuid,id,unit_id,active,allow_fraction,average_cost,controls_stock,
        cost_price,kind,min_stock,name,origin,sale_price,sku,barcode,tags,deleted_at)
        select tenant_id,company_uuid,uuidv7(),'${unitId}',true,false,0,true,0,'product',0,
        'Produto ' || i,0,10,case when i=1 then 'P1' else 'SKU' || lpad(i::text,6,'0') end,
        (7890000000000+i)::text,'{}',case when i=0 then now() end
        from public.company cross join generate_series(${first},${last}) i where id='${cnpj}'`)
}

async function query(port, owner, term, total, page = 0, sort = '') {
    const filters = 'q=' + term + (sort ? '&sort=' + sort : '')
    const path = 'products?' + filters + '&size=20&page=' + page
    const start = performance.now()
    const response = await fetch(base(port) + path, { headers: owner.headers, signal: AbortSignal.timeout(60000) })
    const body = await response.text()
    const ms = performance.now() - start
    assert.equal(response.status, 200)
    assert.equal(response.headers.get('x-total-count'), String(total))
    const link = (response.headers.get('link') ?? '').replaceAll('127.0.0.1:' + port, 'localhost')
    assert.equal(link.includes('rel="next"'), total > 20 * (page + 1))
    assert.equal(link.includes('rel="previous"'), page > 0)
    const last = Math.max(0, Math.ceil(total / 20) - 1)
    assert.ok(link.includes(`${filters}&page=${last}&size=20>; rel="last"`))
    const rows = JSON.parse(body)
    assert.equal(rows.length, Math.max(0, Math.min(total - 20 * page, 20)))
    for (const row of rows) assert.equal(row.unitId, owner.unitId)
    return { body, link, ms }
}

export { sql, signup, seed, query }
