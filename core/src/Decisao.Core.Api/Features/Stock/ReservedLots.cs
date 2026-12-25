using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

internal static class ReservedLots
{
    // The caller holds the product balance locks. Include other reservations even
    // when negative stock is allowed so a serial cannot be promised twice.
    internal static async Task CheckAsync(DbWriteTx tx, Guid warehouse, IReadOnlyList<StockLine> lines,
        bool creating, CancellationToken ct)
    {
        var demand = lines.SelectMany(line => (line.Lots ?? []).Select(l => (line.ProductId, l.Code, l.Quantity)))
            .GroupBy(l => (l.ProductId, l.Code)).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        if (demand.Count == 0) return;
        var cmd = tx.Sql("""
            with held as (
                select (item->>'productId')::uuid product_id, lot->>'code' code, sum((lot->>'quantity')::numeric) qty
                from stock_reservation r, jsonb_array_elements(r.body->'items') item,
                    jsonb_array_elements(item->'pendingLots') lot
                where (r.tenant_id, r.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                    and r.warehouse_id=$2 and r.status='active' and r.deleted_at is null
                group by 1,2
            )
            select l.product_id,l.code,b.quantity,coalesce(h.qty,0) from stock_lot l
            join stock_lot_balance b on (b.tenant_id,b.company_uuid,b.lot_id)=(l.tenant_id,l.company_uuid,l.id)
            left join held h on h.product_id=l.product_id and h.code=l.code
            where (l.tenant_id, l.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and l.deleted_at is null and b.deleted_at is null and b.warehouse_id=$2 and l.product_id=any($3) and l.code=any($4)
            """);
        await using var reader = await cmd.ExecuteReaderAsync([
            tx.TenantId,
            warehouse,
            demand.Keys.Select(k => k.ProductId).ToArray(),
            demand.Keys.Select(k => k.Code).ToArray()
        ], cancellationToken: ct);
        while (await reader.ReadAsync(ct))
        {
            if (!demand.Remove((reader.GetGuid(0), reader.GetString(1)), out var quantity)) continue;
            var held = reader.GetDecimal(3);
            if ((creating || held > 0) && reader.GetDecimal(2) - held < quantity)
                throw ProblemException.Conflict("insufficient_stock", "Saldo disponível do lote insuficiente.");
        }
        if (creating && demand.Count > 0)
            throw ProblemException.Conflict("insufficient_stock", "Lote indisponível neste depósito.");
    }
}
