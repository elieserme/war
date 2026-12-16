using System.Globalization;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Features.Stock;

public sealed record ProductStockInfo(
    Guid Id,
    string Sku,
    string Kind,
    bool ControlsStock,
    decimal CostPrice,
    string Tracking)
{
    public bool IsStocked => ControlsStock && Kind != "service";
    public bool IsTracked => Tracking is "lot" or "serial";
}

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

public sealed record StockLine(
    Guid ProductId,
    decimal Quantity,
    decimal? UnitCost = null,
    string? Notes = null);

public sealed record StockMoveSource(
    string Reason,
    string? SourceType = null,
    Guid? SourceId = null,
    Guid? ReversalOf = null);

public sealed record StockMovedResult(Guid MovementId, decimal UnitCost);

/// <summary>
/// Port of api/internal/stock/service.go: the single atomic ledger for all stock changes,
/// deterministic balance locking, weighted average cost recalculation, and reservations.
/// </summary>
public static class StockService
{
    public const string DirectionIn = "in";
    public const string DirectionOut = "out";

    public static decimal Scale(decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero);

    public static async Task<bool> IsNegativeStockAllowedAsync(DbWriteTx tx, CancellationToken ct)
    {
        await using var cmd = tx.CreateCommand("select settings from public.company where id = $1");
        cmd.Parameters.AddWithValue(tx.TenantId);
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("allowNegativeStock", out var prop) && prop.ValueKind == JsonValueKind.True)
                return true;
        }
        catch
        {
            // ignore malformed settings JSON
        }
        return false;
    }

    public static async Task<Dictionary<Guid, ProductStockInfo>> LoadProductsAsync(DbWriteTx tx, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var unique = ids.Distinct().ToArray();
        var map = new Dictionary<Guid, ProductStockInfo>(unique.Length);
        if (unique.Length == 0) return map;

        await using var cmd = tx.CreateCommand("""
            select id, sku, kind, controls_stock, cost_price, tracking
            from product
            where tenant_id = $1 and id = any($2)
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(unique);

        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var info = new ProductStockInfo(
                r.GetGuid(0),
                r.GetString(1),
                r.GetString(2),
                r.GetBoolean(3),
                r.GetDecimal(4),
                r.GetString(5));
            map[info.Id] = info;
        }
        return map;
    }

    public static async Task RequireWarehouseAsync(DbWriteTx tx, Guid? warehouseId, string field, CancellationToken ct)
    {
        if (warehouseId is null)
            throw ProblemException.Invalid(field, "Depósito não encontrado.");

        await using var cmd = tx.CreateCommand("select active from warehouse where tenant_id = $1 and id = $2");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(warehouseId.Value);
        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is not bool active)
            throw ProblemException.Invalid(field, "Depósito não encontrado.");
        if (!active)
            throw ProblemException.Invalid(field, "O depósito está inativo.");
    }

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

        var freshIds = new Guid[sorted.Length];
        var warehouses = new Guid[sorted.Length];
        var products = new Guid[sorted.Length];
        for (var i = 0; i < sorted.Length; i++)
        {
            freshIds[i] = Guid.CreateVersion7();
            warehouses[i] = sorted[i].WarehouseId;
            products[i] = sorted[i].ProductId;
        }

        await using (var ins = tx.CreateCommand("""
            insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            select $1, n.id, n.product_id, n.warehouse_id, 0, 0, 0, now()
            from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, product_id, warehouse_id, position)
            order by n.position
            on conflict (tenant_id, product_id, warehouse_id) do nothing
            """))
        {
            ins.Parameters.AddWithValue(tx.TenantId);
            ins.Parameters.AddWithValue(freshIds);
            ins.Parameters.AddWithValue(products);
            ins.Parameters.AddWithValue(warehouses);
            await ins.ExecuteNonQueryAsync(ct);
        }

        await using var sel = tx.CreateCommand("""
            select b.id, b.product_id, b.warehouse_id, b.quantity, b.reserved_quantity, b.average_cost
            from stock_balance b
            join unnest($2::uuid[], $3::uuid[]) as k(warehouse_id, product_id)
              on b.warehouse_id = k.warehouse_id and b.product_id = k.product_id
            where b.tenant_id = $1
            order by b.warehouse_id, b.product_id
            for update
            """);
        sel.Parameters.AddWithValue(tx.TenantId);
        sel.Parameters.AddWithValue(warehouses);
        sel.Parameters.AddWithValue(products);

        await using var r = await sel.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var row = new StockBalanceRow
            {
                Id = r.GetGuid(0),
                ProductId = r.GetGuid(1),
                WarehouseId = r.GetGuid(2),
                Quantity = r.GetDecimal(3),
                Reserved = r.GetDecimal(4),
                AverageCost = r.GetDecimal(5)
            };
            result[new BalanceKey(row.WarehouseId, row.ProductId)] = row;
        }

        return result;
    }

    /// <summary>
    /// Computes weighted average cost for an entry or preserves it for an exit (pure helper, unit-tested).
    /// </summary>
    public static (decimal NewQuantity, decimal NewAverageCost, decimal MovementUnitCost) ComputeMovement(
        decimal currentQty,
        decimal currentAvgCost,
        string direction,
        decimal moveQty,
        decimal? entryUnitCost)
    {
        var qty = Scale(moveQty, 4);
        if (direction == DirectionIn)
        {
            var unitCost = Scale(entryUnitCost ?? currentAvgCost, 4);
            decimal nextAvg;
            if (currentQty <= 0m)
            {
                nextAvg = unitCost;
            }
            else
            {
                var totalValue = (currentQty * currentAvgCost) + (qty * unitCost);
                nextAvg = Scale(totalValue / (currentQty + qty), 4);
            }
            return (Scale(currentQty + qty, 4), nextAvg, unitCost);
        }
        else
        {
            var unitCost = Scale(currentAvgCost, 4);
            return (Scale(currentQty - qty, 4), currentAvgCost, unitCost);
        }
    }

    public static async Task<StockMovedResult?[]> MoveLinesAsync(
        DbWriteTx tx,
        Guid warehouseId,
        string direction,
        StockMoveSource source,
        IReadOnlyList<StockLine> lines,
        bool allowNegative,
        CancellationToken ct)
    {
        var moved = new StockMovedResult?[lines.Count];
        if (lines.Count == 0) return moved;

        var products = await LoadProductsAsync(tx, lines.Select(l => l.ProductId), ct);

        var orderedIndices = Enumerable.Range(0, lines.Count)
            .OrderBy(i => lines[i].ProductId)
            .ToArray();

        var stockedIds = new List<Guid>(lines.Count);
        foreach (var i in orderedIndices)
        {
            var line = lines[i];
            if (!products.TryGetValue(line.ProductId, out var product))
                throw ProblemException.Invalid($"items[{i}].productId", "Produto não encontrado.");
            if (!product.IsStocked)
                continue;
            if (line.Quantity <= 0m)
                throw ProblemException.Invalid($"items[{i}].quantity", "A quantidade deve ser maior que zero.");
            stockedIds.Add(product.Id);
        }

        if (stockedIds.Count == 0)
            return moved;

        if (direction == DirectionOut && !allowNegative)
            allowNegative = await IsNegativeStockAllowedAsync(tx, ct);

        var balances = await LockBalancesAsync(tx, stockedIds, warehouseId, ct);
        var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var entriesForAvgCost = new Dictionary<Guid, decimal>();

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        foreach (var i in orderedIndices)
        {
            var line = lines[i];
            var product = products[line.ProductId];
            if (!product.IsStocked) continue;

            var balance = balances[product.Id];
            var qty = Scale(line.Quantity, 4);

            if (direction == DirectionOut && !allowNegative && balance.Available < qty)
            {
                shortages[$"items[{i}]"] =
                [
                    $"{product.Sku}: disponível {FormatTrimmed(balance.Available)}, necessário {FormatTrimmed(qty)}."
                ];
                continue;
            }

            var (nextQty, nextAvg, unitCost) = ComputeMovement(balance.Quantity, balance.AverageCost, direction, qty, line.UnitCost);
            balance.Quantity = nextQty;
            balance.AverageCost = nextAvg;

            var movementId = Guid.CreateVersion7();
            var notes = string.IsNullOrWhiteSpace(line.Notes) ? null : line.Notes.Trim();

            var insCmd = new NpgsqlBatchCommand("""
                insert into stock_movement (tenant_id, id, created_at, created_by, product_id, warehouse_id, direction, reason,
                    quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
                    notes, occurred_at)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, clock_timestamp())
                """);
            insCmd.Parameters.AddWithValue(tx.TenantId);
            insCmd.Parameters.AddWithValue(movementId);
            insCmd.Parameters.AddWithValue(tx.Now);
            insCmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            insCmd.Parameters.AddWithValue(product.Id);
            insCmd.Parameters.AddWithValue(warehouseId);
            insCmd.Parameters.AddWithValue(direction);
            insCmd.Parameters.AddWithValue(source.Reason);
            insCmd.Parameters.AddWithValue(qty);
            insCmd.Parameters.AddWithValue(unitCost);
            insCmd.Parameters.AddWithValue(Scale(qty * unitCost, 2));
            insCmd.Parameters.AddWithValue(balance.Quantity);
            insCmd.Parameters.AddWithValue(balance.AverageCost);
            insCmd.Parameters.AddWithValue((object?)source.SourceType ?? DBNull.Value);
            insCmd.Parameters.AddWithValue(source.SourceId.HasValue ? (object)source.SourceId.Value : DBNull.Value);
            insCmd.Parameters.AddWithValue(source.ReversalOf.HasValue ? (object)source.ReversalOf.Value : DBNull.Value);
            insCmd.Parameters.AddWithValue((object?)notes ?? DBNull.Value);
            batch.BatchCommands.Add(insCmd);

            moved[i] = new StockMovedResult(movementId, unitCost);
            if (direction == DirectionIn)
                entriesForAvgCost[product.Id] = balance.AverageCost;
        }

        if (shortages.Count > 0)
            throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais itens não têm saldo disponível.", shortages);

        foreach (var productId in stockedIds.Distinct())
        {
            var bal = balances[productId];
            var upd = new NpgsqlBatchCommand("""
                update stock_balance
                set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3
                where tenant_id = $4 and id = $5
                """);
            upd.Parameters.AddWithValue(bal.Quantity);
            upd.Parameters.AddWithValue(bal.AverageCost);
            upd.Parameters.AddWithValue(tx.Now);
            upd.Parameters.AddWithValue(tx.TenantId);
            upd.Parameters.AddWithValue(bal.Id);
            batch.BatchCommands.Add(upd);
        }

        await batch.ExecuteNonQueryAsync(ct);

        if (entriesForAvgCost.Count > 0)
            await RecomputeProductAverageCostsAsync(tx, entriesForAvgCost, ct);

        return moved;
    }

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
        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        foreach (var bal in balances)
        {
            var cmd = new NpgsqlBatchCommand("update stock_balance set reserved_quantity = $1, updated_at = $2 where tenant_id = $3 and id = $4");
            cmd.Parameters.AddWithValue(bal.Reserved);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(bal.Id);
            batch.BatchCommands.Add(cmd);
        }
        await batch.ExecuteNonQueryAsync(ct);
    }

    private static async Task RecomputeProductAverageCostsAsync(DbWriteTx tx, Dictionary<Guid, decimal> fallbacks, CancellationToken ct)
    {
        var ids = fallbacks.Keys.OrderBy(id => id).ToArray();
        var averages = new Dictionary<Guid, decimal>(fallbacks);

        // Lock products in deterministic id order
        await using (var lockCmd = tx.CreateCommand("select id from product where tenant_id = $1 and id = any($2) order by id for update"))
        {
            lockCmd.Parameters.AddWithValue(tx.TenantId);
            lockCmd.Parameters.AddWithValue(ids);
            await using var lr = await lockCmd.ExecuteReaderAsync(ct);
            while (await lr.ReadAsync(ct)) { }
        }

        await using (var sumCmd = tx.CreateCommand("""
            select product_id, sum(quantity * average_cost), sum(quantity)
            from stock_balance
            where tenant_id = $1 and product_id = any($2) and quantity > 0
            group by product_id
            """))
        {
            sumCmd.Parameters.AddWithValue(tx.TenantId);
            sumCmd.Parameters.AddWithValue(ids);
            await using var r = await sumCmd.ExecuteReaderAsync(ct);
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

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        foreach (var (pid, avg) in averages)
        {
            var upd = new NpgsqlBatchCommand("update product set average_cost = $1, updated_at = $2, updated_by = $3 where tenant_id = $4 and id = $5");
            upd.Parameters.AddWithValue(avg);
            upd.Parameters.AddWithValue(tx.Now);
            upd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            upd.Parameters.AddWithValue(tx.TenantId);
            upd.Parameters.AddWithValue(pid);
            batch.BatchCommands.Add(upd);
        }
        await batch.ExecuteNonQueryAsync(ct);
    }

    private static string FormatTrimmed(decimal value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}
