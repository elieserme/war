import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { randomBytes } from 'node:crypto'
import { agent, send } from '../../access/saturation/client.mjs'

const [previous, current] = process.argv.slice(2)
assert.equal(process.env.PGDATABASE, 'saturation')
assert.equal(process.env.PGHOST, '127.0.0.1')
const sql = (query) =>
    execFileSync('psql', ['-XqAt', '-v', 'ON_ERROR_STOP=1', '-c', query], { encoding: 'utf8' }).trim()
assert.equal(sql('select count(*) from company'), '0')
const product =
    sql("select count(*) from pg_policy where polrelid='public.product'::regclass and polname='product_scope'") ===
    '1'
const compare = process.env.COMPARE_ROUTE
assert.ok(!compare || ['brand', 'stock'].includes(compare))
const productOnly = process.env.PRODUCT_ONLY === '1'
assert.ok(!productOnly || (product && !compare))
const tables = ['brand', 'brand_model', 'unit', 'product_category']
if (product) tables.push('product')
function activate(on, targets = tables) {
    const mode = on ? 'enable row level security, force' : 'disable row level security, no force'
    sql(targets.map((t) => `alter table public.${t} ${mode} row level security`).join(';'))
}
async function setup(cnpj, label) {
    const user = {
        name: 'Test',
        email: cnpj + '@example.test',
        password: randomBytes(16).toString('hex') + 'Aa1!',
        acceptTerms: true,
    }
    const company = { cnpj, legalName: 'Test', tradeName: 'Test', taxRegime: 'mei' }
    const { accessToken: token } = JSON.parse(await send(current, 'auth/signup', null, { user, company }, 201))
    const api = async (path, body) => JSON.parse(await send(current, path, token, body, body ? 201 : 200))
    const unitId = (await api('units?code=UN'))[0].id
    const parentId = (await api('product-categories', { name: label })).id
    const warehouseId = (await api('warehouses?isDefault=true'))[0].id
    const items = []
    let brandId
    for (let i = 0; i < 21; i++) {
        const name = label + String(i).padStart(2, '0')
        const brand = await api('brands', { name, models: [3, 1, 2].map((n) => ({ name: label + n })) })
        brandId ??= brand.id
        const categoryId = (await api('product-categories', { name, parentId })).id
        const row = await api('products', {
            name,
            sku: name,
            unitId,
            categoryId,
            brandId: brand.id,
            salePrice: '10',
        })
        items.push({ productId: row.id, quantity: '10', unitCost: '4' })
    }
    await api('stock/adjustments', { warehouseId, reason: 'initial', items })
    const filter = '?categoryId=' + parentId
    return {
        token,
        paths: {
            brand: 'brands/' + brandId,
            unit: 'units/' + unitId,
            tree: 'product-categories/tree',
            search: 'products' + filter + '&sort=sku&size=20',
            stock: 'stock/balances' + filter + '&size=20',
            report: 'reports/price-list' + filter + '&format=csv',
        },
    }
}
activate(true)
const sessions = [await setup('11222333000181', 'A'), await setup('11444777000161', 'B')]
if (process.env.STOCK_PLANS === '1') {
    const { plans } = await import('./plans.mjs')
    plans(sql, activate)
}
activate(false)
for (const route of process.env.STOCK_PLANS === '1' ? [] : Object.keys(sessions[0].paths)) {
    if (compare && route !== compare) continue
    if (productOnly && ['brand', 'unit', 'tree'].includes(route)) continue
    let port = current
    const requests = await Promise.all(
        sessions.map(async ({ token, paths }) => {
            const expected = await send(previous, paths[route], token)
            if (['search', 'stock'].includes(route)) assert.equal(JSON.parse(expected).length, 20)
            if (route === 'tree') assert.equal(JSON.parse(expected)[0].children.length, 21)
            if (route === 'report') assert.ok(expected.length > 200)
            return async () => {
                const start = performance.now()
                const result = await send(port, paths[route], token)
                const ms = performance.now() - start
                assert.ok(result.equals(expected), route)
                return ms
            }
        }),
    )
    if (compare || productOnly) activate(true)
    for (const clients of [8, 32]) {
        for (let round = 1; round <= 4; round++) {
            for (const enabled of [round % 2 === 0, round % 2 !== 0]) {
                if (compare) port = enabled ? current : previous
                else activate(enabled, productOnly ? ['product'] : tables)
                if ((compare || enabled) && ['brand', 'unit'].includes(route))
                    await send(port, sessions[1].paths[route], sessions[0].token, undefined, 404)
                const workers = Array.from({ length: clients }, (_, i) => i)
                await Promise.all(workers.map((i) => requests[i % 2]()))
                sql('select pg_stat_statements_reset()')
                const start = performance.now()
                const count = route === 'brand' ? 2048 : 512
                const times = (
                    await Promise.all(
                        workers.map(async (i) => {
                            const samples = []
                            for (let j = 0; j < count / clients; j++) samples.push(await requests[(i + j) % 2]())
                            return samples
                        }),
                    )
                ).flat()
                const rps = Math.round((count * 1000) / (performance.now() - start))
                times.sort((a, b) => a - b)
                const p95 = +times[Math.ceil(count * 0.95) - 1].toFixed(3)
                const db =
                    route !== 'brand' && compare !== 'stock'
                        ? undefined
                        : JSON.parse(
                              sql(`
                    select json_build_object('calls',sum(calls),'planUs',round(sum(total_plan_time)*1000/${count}),
                        'execUs',round(sum(total_exec_time)*1000/${count}),'hits',round(sum(shared_blks_hit)::numeric/${count},2))
                    from pg_stat_statements where userid='core_app'::regrole and query ~* '${route === 'brand' ? 'from brand(_model)? ' : 'from stock_balance b'}'`),
                          )
                if (db) assert.equal(db.calls, count * 2)
                const mode = compare ? { version: enabled ? 'current' : 'previous' } : { enabled }
                console.log(JSON.stringify({ route, clients, round, ...mode, count, rps, p95, db }))
            }
        }
    }
    activate(false)
}
agent.destroy()
