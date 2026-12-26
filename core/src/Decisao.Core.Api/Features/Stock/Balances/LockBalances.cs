using System.Data.Common;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Stock;

public sealed class StockBalanceRow
{
    public Guid Id { get; init; }
    public Guid ProductId { get; init; }
    public Guid WarehouseId { get; init; }
    public decimal Quantity { get; set; }
    public decimal Reserved { get; set; }
    public decimal AverageCost { get; set; }
    public decimal Available => Quantity - Reserved;
}

public readonly record struct BalanceKey(Guid WarehouseId, Guid ProductId) : IComparable<BalanceKey>
{
    public int CompareTo(BalanceKey other)
    {
        var w = WarehouseId.CompareTo(other.WarehouseId);
        return w != 0 ? w : ProductId.CompareTo(other.ProductId);
    }
}

public static partial class StockService
{
    public static async Task<Dictionary<Guid, StockBalanceRow>> LockBalancesAsync(DbWriteTx tx, IEnumerable<Guid> productIds, Guid warehouseId, CancellationToken ct)
    {
        var keys = productIds.Select(pid => new BalanceKey(warehouseId, pid)).ToArray();
        var locked = await LockBalanceKeysAsync(tx, keys, ct);
        return locked.ToDictionary(kv => kv.Key.ProductId, kv => kv.Value);
    }

    /// <summary>
    /// Creates missing stock_balance rows and locks all (warehouse_id, product_id) pairs in deterministic order.
    /// </summary>
    public static async Task<Dictionary<BalanceKey, StockBalanceRow>> LockBalanceKeysAsync(DbWriteTx tx, IEnumerable<BalanceKey> keys, CancellationToken ct)
    {
        var sorted = keys.Distinct().OrderBy(k => k).ToArray();
        var result = new Dictionary<BalanceKey, StockBalanceRow>(sorted.Length);
        if (sorted.Length == 0) return result;

        // A single existing balance needs neither creation nor lock ordering.
        if (sorted.Length == 1)
        {
            var key = sorted[0];
            var cmd = tx.Sql("""
                select id, product_id, warehouse_id, quantity, reserved_quantity, average_cost
                from stock_balance
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and warehouse_id = $2 and product_id = $3
                for update
                """);
            await using var reader = await cmd.ExecuteReaderAsync([tx.TenantId, key.WarehouseId, key.ProductId], cancellationToken: ct);
            if (await reader.ReadAsync(ct))
            {
                result.Add(key, ReadBalance(reader));
                return result;
            }
        }

        var freshIds = new Guid[sorted.Length];
        var warehouses = new Guid[sorted.Length];
        var products = new Guid[sorted.Length];
        for (var i = 0; i < sorted.Length; i++)
        {
            freshIds[i] = Guid.CreateVersion7();
            warehouses[i] = sorted[i].WarehouseId;
            products[i] = sorted[i].ProductId;
        }

        // ON CONFLICT covers concurrent creation after the existence check.
        await tx.Sql("""
            insert into stock_balance (company_uuid, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            select c.company_uuid, n.id, n.product_id, n.warehouse_id, 0, 0, 0, now()
            from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, product_id, warehouse_id, position)
            join public.company c on c.id = $1 and c.deleted_at is null
            where not exists (
                select 1 from stock_balance existing
                where existing.tenant_id = c.tenant_id and existing.company_uuid = c.company_uuid
                  and existing.product_id = n.product_id and existing.warehouse_id = n.warehouse_id)
            order by n.position
            on conflict (company_uuid, product_id, warehouse_id) do nothing
            """).ExecuteAsync([tx.TenantId, freshIds, products, warehouses], ct);

        var sel = tx.Sql("""
            select b.id, b.product_id, b.warehouse_id, b.quantity, b.reserved_quantity, b.average_cost
            from stock_balance b
            join unnest($2::uuid[], $3::uuid[]) as k(warehouse_id, product_id)
              on b.warehouse_id = k.warehouse_id and b.product_id = k.product_id
            where (b.tenant_id, b.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
            order by b.warehouse_id, b.product_id
            for update
            """);

        await using var r = await sel.ExecuteReaderAsync([tx.TenantId, warehouses, products], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var row = ReadBalance(r);
            result[new BalanceKey(row.WarehouseId, row.ProductId)] = row;
        }

        return result;
    }

    private static StockBalanceRow ReadBalance(DbDataReader r) => new()
    {
        Id = r.GetGuid(0),
        ProductId = r.GetGuid(1),
        WarehouseId = r.GetGuid(2),
        Quantity = r.GetDecimal(3),
        Reserved = r.GetDecimal(4),
        AverageCost = r.GetDecimal(5)
    };
}
