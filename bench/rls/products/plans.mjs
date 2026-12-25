// Same recursive filter as the stock page. Keep fixture UUIDs out of the captured plans.
export function plans(sql, activate) {
    const keys = sql(
        'select tenant_id,company_uuid,id from product_category where parent_id is null order by name limit 1',
    ).split('|')
    const [tenant, company, parent] = keys.map((key) => {
        if (!/^[0-9a-f-]{36}$/.test(key)) throw Error('Invalid fixture')
        return "'" + key + "'"
    })
    for (const enabled of [false, true]) {
        activate(enabled, ['product'])
        for (const strategy of ['original', 'tenant', 'array']) {
            const plan = JSON.parse(
                sql(`
                begin;
                set local role core_app;
                set local plan_cache_mode = force_generic_plan;
                set local core.tenant_id = ${tenant};
                set local core.company_uuid = ${company};
                prepare stock(uuid,uuid,uuid,uuid,uuid,uuid,uuid) as
                select b.product_id,p.sku,p.name,b.warehouse_id,w.code,w.name,w.store_id,
                       b.quantity,b.reserved_quantity,b.average_cost,p.min_stock,b.last_movement_at
                from stock_balance b
                join active_product p on ${strategy !== 'original' ? 'p.tenant_id=b.tenant_id and' : ''} p.company_uuid=b.company_uuid and p.id=b.product_id
                join active_warehouse w on w.company_uuid=b.company_uuid and w.id=b.warehouse_id
                where b.tenant_id=$1 and b.company_uuid=$2 and p.category_id ${strategy === 'array' ? '= any(array(' : 'in ('}
                    with recursive tree(id) as (
                        select id from active_product_category where tenant_id=$3 and company_uuid=$4
                        and exists(select 1 from public.company where tenant_id=$3 and company_uuid=$4 and deleted_at is null)
                        and id=$5
                        union select c.id from active_product_category c join tree t on c.parent_id=t.id
                        where c.tenant_id=$6 and c.company_uuid=$7
                    ) select id from tree)${strategy === 'array' ? ')' : ''}
                order by p.name,w.code,b.id offset 0 limit 20;
                explain (analyze,buffers,format json) execute stock(${tenant},${company},${tenant},${company},${parent},${tenant},${company});
                rollback;`),
            )[0]
            const nodes = []
            function collect(node) {
                nodes.push([
                    node['Node Type'],
                    node['Relation Name'],
                    node['Actual Loops'],
                    node['Actual Rows'],
                    node['Shared Hit Blocks'],
                ])
                for (const child of node.Plans ?? []) collect(child)
            }
            collect(plan.Plan)
            console.log(JSON.stringify({ enabled, strategy, nodes }))
        }
    }
}
