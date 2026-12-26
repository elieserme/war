using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    private sealed class LotBalanceRow
    {
        public Guid Id { get; init; }
        public decimal Quantity { get; set; }
    }

    private static async Task<Dictionary<Guid, LotBalanceRow>> LockLotBalancesAsync(
        DbWriteTx tx, Guid warehouseId, IEnumerable<LotRow> lots, CancellationToken ct)
    {
        // Use the same lot order for concurrent creation and row locking.
        var ordered = lots.OrderBy(lot => lot.Id).ToArray();
        var lotIds = ordered.Select(lot => lot.Id).ToArray();
        await tx.Sql("""
            insert into stock_lot_balance (company_uuid, id, lot_id, product_id, warehouse_id, quantity, updated_at)
            select (select public.core_company($1)), n.id, n.lot_id, n.product_id, $5, 0, $6
            from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, lot_id, product_id, pos)
            order by n.pos
            on conflict (company_uuid, lot_id, warehouse_id) do nothing
            """).ExecuteAsync([
            tx.TenantId,
            lotIds.Select(_ => Guid.CreateVersion7()).ToArray(),
            lotIds,
            ordered.Select(lot => lot.ProductId).ToArray(),
            warehouseId,
            tx.Now
        ], ct);

        var lotBalances = new Dictionary<Guid, LotBalanceRow>(lotIds.Length);
        {
            var lockBal = tx.Sql("""
                select id, lot_id, quantity
                from stock_lot_balance
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and warehouse_id = $2 and lot_id = any($3)
                order by lot_id
                for update
                """);
            await using var r = await lockBal.ExecuteReaderAsync([tx.TenantId, warehouseId, lotIds], cancellationToken: ct);
            while (await r.ReadAsync(ct))
                lotBalances[r.GetGuid(1)] = new LotBalanceRow { Id = r.GetGuid(0), Quantity = r.GetDecimal(2) };
        }
        return lotBalances;
    }

    private static async Task<HashSet<Guid>> LoadOccupiedSerialsAsync(
        DbWriteTx tx, IReadOnlyList<LotMovement> work,
        Dictionary<(Guid ProductId, string Code), LotRow> found, CancellationToken ct)
    {
        var inStockSerials = new HashSet<Guid>();
        // Tracking can change after stock reaches zero. Use the current product policy
        // even when a previous movement created this code as a regular lot.
        var serialIds = work.Where(line => line.Product.Tracking == "serial")
            .SelectMany(line => line.Lots.Select(item => found[(line.Product.Id, item.Code)].Id))
            .Distinct().ToArray();
        if (serialIds.Length == 0) return inStockSerials;

        var serCmd = tx.Sql("""
            select lot_id
            from stock_lot_balance
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and lot_id = any($2)
            group by lot_id
            having sum(quantity) > 0
            """);
        await using var r = await serCmd.ExecuteReaderAsync([tx.TenantId, serialIds], cancellationToken: ct);
        while (await r.ReadAsync(ct)) inStockSerials.Add(r.GetGuid(0));
        return inStockSerials;
    }
}
