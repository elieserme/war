using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    private static async Task LockEntryProductsAsync(DbWriteTx tx, Guid[] ids, CancellationToken ct)
    {
        var command = tx.Sql("""
            select id from active_product
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and id = any($2)
            order by id
            for no key update
            """);
        await using var reader = await command.ExecuteReaderAsync([tx.TenantId, ids], cancellationToken: ct);
        while (await reader.ReadAsync(ct)) { }
    }

    private static async Task RecomputeProductAverageCostsAsync(
        DbWriteTx tx, Guid[] ids, Dictionary<Guid, decimal> averages, CancellationToken ct)
    {
        // A separate statement sees committed balances after waiting for a concurrent entry.
        {
            var sumCmd = tx.Sql("""
                select product_id, sum(quantity * average_cost), sum(quantity)
                from stock_balance
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and product_id = any($2) and quantity > 0
                group by product_id
                """);
            await using var r = await sumCmd.ExecuteReaderAsync([tx.TenantId, ids], cancellationToken: ct);
            while (await r.ReadAsync(ct))
            {
                if (!r.IsDBNull(1) && !r.IsDBNull(2))
                {
                    var totalVal = r.GetDecimal(1);
                    var totalQty = r.GetDecimal(2);
                    if (totalQty > 0m)
                        averages[r.GetGuid(0)] = Scale(totalVal / totalQty, 4);
                }
            }
        }

        // Return the same fields used for product history without a second read per changed product.
        var spec = ProductsEndpoints.ProductSpec;
        var update = tx.Sql($"""
            update active_product p
            set average_cost = v.new_average, updated_at = $1, updated_by = $2
            from unnest($4::uuid[], $5::numeric[]) as v(product_key, new_average)
            where (p.tenant_id, p.company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null)
              and p.id = v.product_key and p.average_cost is distinct from v.new_average
            returning {spec.SelectColumnList}
            """);
        var snapshots = new Dictionary<Guid, string>();
        await using (var reader = await update.ExecuteReaderAsync([
            tx.Now, tx.ActorId == Guid.Empty ? null : tx.ActorId, tx.TenantId,
            ids, ids.Select(id => averages[id]).ToArray()
        ], cancellationToken: ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var product = GenericCrudEngine.ReadRecordRow(reader, spec);
                snapshots.Add(product.Id!.Value, GenericCrudEngine.BuildSnapshotJson(product));
            }
        }

        foreach (var id in ids)
        {
            if (snapshots.TryGetValue(id, out var snapshot))
                await tx.AuditAsync(spec.Entity, id, AuditRevType.Update, snapshot, ct);
        }
    }
}
