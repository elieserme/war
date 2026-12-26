using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Stock;

public static partial class StockService
{
    public static async Task ReserveAsync(DbWriteTx tx, Guid warehouseId, IReadOnlyList<StockLine> lines, CancellationToken ct)
    {
        if (lines.Count == 0) return;
        var products = await LoadProductsAsync(tx, lines.Select(l => l.ProductId), ct);
        var stockedIds = lines.Where(l => products.TryGetValue(l.ProductId, out var p) && p.IsStocked).Select(l => l.ProductId).Distinct().ToArray();
        if (stockedIds.Length == 0) return;

        var allowNegative = await IsNegativeStockAllowedAsync(tx, ct);
        var balances = await LockBalancesAsync(tx, stockedIds, warehouseId, ct);
        var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!products.TryGetValue(line.ProductId, out var product) || !product.IsStocked) continue;
            var bal = balances[product.Id];
            var qty = Scale(line.Quantity, 4);
            if (!allowNegative && bal.Available < qty)
            {
                shortages[$"items[{i}]"] = [$"{product.Sku}: disponível {FormatTrimmed(bal.Available)}, necessário {FormatTrimmed(qty)}."];
                continue;
            }
            bal.Reserved = Scale(bal.Reserved + qty, 4);
        }

        if (shortages.Count > 0)
            throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais itens não têm saldo disponível.", shortages);

        await WriteReservedAsync(tx, balances.Values, ct);
    }

    public static async Task ReleaseAsync(DbWriteTx tx, Guid warehouseId, IReadOnlyList<StockLine> lines, CancellationToken ct)
    {
        if (lines.Count == 0) return;
        var products = await LoadProductsAsync(tx, lines.Select(l => l.ProductId), ct);
        var stockedIds = lines.Where(l => products.TryGetValue(l.ProductId, out var p) && p.IsStocked).Select(l => l.ProductId).Distinct().ToArray();
        if (stockedIds.Length == 0) return;

        var balances = await LockBalancesAsync(tx, stockedIds, warehouseId, ct);
        foreach (var line in lines)
        {
            if (!balances.TryGetValue(line.ProductId, out var bal)) continue;
            bal.Reserved = Math.Max(Scale(bal.Reserved - Scale(line.Quantity, 4), 4), 0m);
        }

        await WriteReservedAsync(tx, balances.Values, ct);
    }

    private static async Task WriteReservedAsync(DbWriteTx tx, IEnumerable<StockBalanceRow> balances, CancellationToken ct)
    {
        var batch = new PgWriteBatch(tx);
        foreach (var bal in balances)
        {
            batch.Add("update stock_balance set reserved_quantity = $1, updated_at = $2 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $3 and deleted_at is null) and id = $4", [bal.Reserved, tx.Now, tx.TenantId, bal.Id]);
        }
        await batch.ExecuteAsync(ct);
    }
}
