using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    private readonly record struct LotMovement(
        int Index, ProductStockInfo Product, Guid MovementId, IReadOnlyList<LotQty> Lots);

    private static async Task MoveLotsAsync(
        DbWriteTx tx,
        Guid warehouseId,
        string direction,
        IReadOnlyList<LotMovement> work,
        bool allowNegative,
        CancellationToken ct)
    {
        var found = await ResolveLotsAsync(tx, direction, work, allowNegative, ct);
        var lotBalances = await LockLotBalancesAsync(tx, warehouseId, found.Values, ct);
        HashSet<Guid> inStockSerials = direction == DirectionIn
            ? await LoadOccupiedSerialsAsync(tx, work, found, ct)
            : [];

        var lotShortages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var moveBatch = new PgWriteBatch(tx);

        foreach (var movement in work)
        {
            for (var i = 0; i < movement.Lots.Count; i++)
            {
                var item = movement.Lots[i];
                var lot = found[(movement.Product.Id, item.Code)];
                var balance = lotBalances[lot.Id];
                var path = $"items[{movement.Index}].lots[{i}]";

                if (direction == DirectionIn)
                {
                    if (movement.Product.Tracking == "serial" && (inStockSerials.Contains(lot.Id) || balance.Quantity > 0m))
                        throw ProblemException.Invalid(path + ".code", $"{movement.Product.Sku}: o número de série {item.Code} já está no estoque.");
                    balance.Quantity = Scale(balance.Quantity + item.Quantity, 4);
                }
                else
                {
                    if (!allowNegative && balance.Quantity < item.Quantity)
                    {
                        lotShortages[path] = [$"{movement.Product.Sku}, {NounOf(movement.Product.Tracking)} {item.Code}: disponível {FormatTrimmed(balance.Quantity)}, necessário {FormatTrimmed(item.Quantity)}."];
                        continue;
                    }
                    balance.Quantity = Scale(balance.Quantity - item.Quantity, 4);
                }

                moveBatch.Add("""
                    insert into stock_movement_lot (company_uuid, id, movement_id, lot_id, quantity)
                    values (public.core_company($1), $2, $3, $4, $5)
                    """, [tx.TenantId, Guid.CreateVersion7(), movement.MovementId, lot.Id, item.Quantity]);
            }
        }

        if (lotShortages.Count > 0)
            throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais lotes não têm saldo disponível.", lotShortages);

        foreach (var balance in lotBalances.Values)
        {
            moveBatch.Add("update stock_lot_balance set quantity = $3, updated_at = $4 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2", [tx.TenantId, balance.Id, balance.Quantity, tx.Now]);
        }

        await moveBatch.ExecuteAsync(ct);
    }
}
