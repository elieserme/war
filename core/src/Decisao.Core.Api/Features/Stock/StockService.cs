using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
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

public sealed record LotQty(
    string Code,
    decimal Quantity,
    DateOnly? Expiration = null,
    DateOnly? Manufacturing = null);

public sealed record StockLine(
    Guid ProductId,
    decimal Quantity,
    decimal? UnitCost = null,
    string? Notes = null,
    IReadOnlyList<LotQty>? Lots = null);

public sealed record StockMoveSource(
    string Reason,
    string? SourceType = null,
    Guid? SourceId = null,
    Guid? ReversalOf = null,
    bool LotsOptional = false);

public sealed record StockMovedResult(Guid MovementId, decimal UnitCost, decimal BalanceAfter = 0m);

/// <summary>
/// Port of api/internal/stock/service.go: the single atomic ledger for all stock changes,
/// deterministic balance locking, weighted average cost recalculation, and reservations.
/// </summary>
public static class StockService
{
    public const string DirectionIn = "in";
    public const string DirectionOut = "out";
    private const int MaxLots = 500;

    public static List<LotQty> LotsOf(string? json, string path)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(json); }
        catch { throw ProblemException.Invalid(path, "Informe uma lista de lotes ou séries."); }
        return LotsOf(parsed, path);
    }

    public static List<LotQty> LotsOf(JsonNode? node, string path)
    {
        if (node is null) return [];
        if (node is not JsonArray arr)
            throw ProblemException.Invalid(path, "Informe uma lista de lotes ou séries.");
        if (arr.Count > MaxLots)
            throw ProblemException.Invalid(path, $"No máximo {MaxLots} lotes ou séries por item.");

        var lots = new List<LotQty>(arr.Count);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < arr.Count; i++)
        {
            var at = $"{path}[{i}]";
            if (arr[i] is not JsonObject obj)
                throw ProblemException.Invalid(at + ".code", "Informe o lote ou o número de série.");

            var code = (obj["code"] as JsonValue)?.TryGetValue<string>(out var rawCode) == true ? rawCode?.Trim() ?? string.Empty : string.Empty;
            if (code.Length == 0)
                throw ProblemException.Invalid(at + ".code", "Informe o lote ou o número de série.");
            if (code.Length > 60)
                throw ProblemException.Invalid(at + ".code", "O lote ou a série tem no máximo 60 caracteres.");

            var quantity = 1m;
            if (obj.TryGetPropertyValue("quantity", out var qNode) && qNode is not null)
            {
                decimal qDec;
                if (qNode is JsonValue qv && qv.TryGetValue<decimal>(out qDec)) { }
                else if (qNode is JsonValue qsv && qsv.TryGetValue<string>(out var qs) &&
                         decimal.TryParse(qs.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out qDec)) { }
                else
                    throw ProblemException.Invalid(at + ".quantity", "A quantidade deve ser maior que zero.");

                if (qDec <= 0m)
                    throw ProblemException.Invalid(at + ".quantity", "A quantidade deve ser maior que zero.");
                quantity = Scale(qDec, 4);
            }

            var exp = ParseLotDate(obj, "expirationDate", at + ".expirationDate");
            var man = ParseLotDate(obj, "manufacturingDate", at + ".manufacturingDate");
            if (exp.HasValue && man.HasValue && exp.Value < man.Value)
                throw ProblemException.Invalid(at + ".expirationDate", "A validade deve ser depois da fabricação.");

            if (index.TryGetValue(code, out var existingIdx))
            {
                var cur = lots[existingIdx];
                lots[existingIdx] = cur with
                {
                    Quantity = Scale(cur.Quantity + quantity, 4),
                    Expiration = cur.Expiration ?? exp,
                    Manufacturing = cur.Manufacturing ?? man
                };
            }
            else
            {
                index[code] = lots.Count;
                lots.Add(new LotQty(code, quantity, exp, man));
            }
        }
        return lots;
    }

    private static DateOnly? ParseLotDate(JsonObject obj, string key, string path)
    {
        if (!obj.TryGetPropertyValue(key, out var node) || node is null) return null;
        if (node is not JsonValue jv || !jv.TryGetValue<string>(out var text))
            throw ProblemException.Invalid(path, "Informe uma data (aaaa-mm-dd).");
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return null;
        if (!DateOnly.TryParseExact(trimmed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid(path, "Informe uma data (aaaa-mm-dd).");
        return d;
    }

    public static string LotsJson(IReadOnlyList<LotQty> lots)
    {
        var arr = new JsonArray();
        foreach (var l in lots)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["code"] = l.Code,
                ["quantity"] = Scale(l.Quantity, 4).ToString("F4", CultureInfo.InvariantCulture),
                ["expirationDate"] = l.Expiration?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["manufacturingDate"] = l.Manufacturing?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
        }
        return arr.ToJsonString();
    }

    private static string LotNoun(string tracking, bool plural) => (tracking, plural) switch
    {
        ("serial", true) => "os números de série",
        ("serial", false) => "o número de série",
        (_, true) => "os lotes",
        _ => "o lote"
    };

    private static string NounOf(string tracking) => tracking == "serial" ? "a série" : "o lote";

    public static void CheckLots(ProductStockInfo product, decimal quantity, IReadOnlyList<LotQty> lots, bool required, string path)
    {
        if (!product.IsTracked)
        {
            if (lots.Count > 0)
                throw ProblemException.Invalid(path, $"{product.Sku} não é rastreado por lote ou série.");
            return;
        }
        if (lots.Count == 0)
        {
            if (required)
                throw ProblemException.Invalid(path, $"{product.Sku} é rastreado: informe {LotNoun(product.Tracking, true)}.");
            return;
        }
        if (product.Tracking == "serial")
        {
            for (var i = 0; i < lots.Count; i++)
            {
                if (lots[i].Quantity != 1m)
                    throw ProblemException.Invalid($"{path}[{i}].quantity", "Cada número de série é uma unidade.");
            }
        }
        var sum = lots.Sum(l => l.Quantity);
        if (Scale(sum, 4) != Scale(quantity, 4))
            throw ProblemException.Invalid(path, $"{product.Sku}: {LotNoun(product.Tracking, true)} somam {FormatTrimmed(sum)}, a quantidade do item é {FormatTrimmed(Scale(quantity, 4))}.");
    }

    public static async Task CheckItemLotsAsync(DbWriteTx tx, CrudRecord record, int childIndex, bool required, CancellationToken ct)
    {
        var child = record.Spec.Children[childIndex];
        var rows = record.Children[childIndex];
        var ids = rows.Select(r => r.Get(child, "productId") as Guid?).Where(g => g.HasValue).Select(g => g!.Value).ToArray();
        var products = await LoadProductsAsync(tx, ids, ct);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var path = $"{child.JsonName}[{i}].lots";
            var lots = LotsOf(row.Get(child, "lots") as string, path);
            row.Set(child, "lots", LotsJson(lots));

            if (row.Get(child, "productId") is not Guid pid || !products.TryGetValue(pid, out var product))
                continue;
            var qty = (decimal)(row.Get(child, "quantity") ?? 0m);
            CheckLots(product, qty, lots, required, path);
        }
    }

    public static List<LotQty> ItemLots(ChildSpec child, ChildRow row) =>
        LotsOf(row.Get(child, "lots") as string, "lots");

    public static async Task<Dictionary<Guid, List<LotQty>>> LoadMovementLotsAsync(DbWriteTx tx, Guid[] movementIds, CancellationToken ct)
    {
        var map = new Dictionary<Guid, List<LotQty>>();
        if (movementIds.Length == 0) return map;
        await using var cmd = tx.CreateCommand("""
            select ml.movement_id, l.code, ml.quantity
            from stock_movement_lot ml
            join stock_lot l on l.company_uuid = ml.company_uuid and l.id = ml.lot_id
            where ml.tenant_id = public.core_tenant($1) and ml.company_uuid = public.core_company($1) and ml.movement_id = any($2)
            order by ml.movement_id, l.code
            """);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(movementIds);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var mid = r.GetGuid(0);
            if (!map.TryGetValue(mid, out var list)) map[mid] = list = [];
            list.Add(new LotQty(r.GetString(1), r.GetDecimal(2)));
        }
        return map;
    }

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
            from active_product
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)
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

        await using var cmd = tx.CreateCommand("select active from active_warehouse where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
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
            insert into stock_balance (company_uuid, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            select public.core_company($1), n.id, n.product_id, n.warehouse_id, 0, 0, 0, now()
            from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, product_id, warehouse_id, position)
            order by n.position
            on conflict (company_uuid, product_id, warehouse_id) do nothing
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
            where b.tenant_id = public.core_tenant($1) and b.company_uuid = public.core_company($1)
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
            CheckLots(product, line.Quantity, line.Lots ?? [], required: !source.LotsOptional, $"items[{i}].lots");
            stockedIds.Add(product.Id);
        }

        if (stockedIds.Count == 0)
            return moved;

        if (direction == DirectionOut && !allowNegative)
            allowNegative = await IsNegativeStockAllowedAsync(tx, ct);

        var balances = await LockBalancesAsync(tx, stockedIds, warehouseId, ct);
        var shortages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (direction == DirectionOut) await ReservedLots.CheckAsync(tx, warehouseId, lines, false, ct);
        var entriesForAvgCost = new Dictionary<Guid, decimal>();
        var lotWorks = new List<(int Index, ProductStockInfo Product, Guid MovementId, IReadOnlyList<LotQty> Lots)>();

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
            // A supplier return removes the original receipt cost, not today's moving average.
            if (direction == DirectionOut && source.SourceType == "purchase_return")
            {
                unitCost = line.UnitCost!.Value;
                var residual = balance.Quantity * balance.AverageCost - qty * unitCost;
                nextAvg = nextQty == 0 ? 0 : Scale(residual / nextQty, 4);
                if (nextAvg < 0)
                    throw ProblemException.Conflict("negative_valuation", "A devolução deixaria o estoque com custo negativo.");
            }
            balance.Quantity = nextQty;
            balance.AverageCost = nextAvg;

            var movementId = Guid.CreateVersion7();
            var notes = string.IsNullOrWhiteSpace(line.Notes) ? null : line.Notes.Trim();

            var insCmd = new NpgsqlBatchCommand("""
                insert into stock_movement (company_uuid, id, created_at, created_by, product_id, warehouse_id, direction, reason,
                    quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of,
                    notes, occurred_at)
                values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, clock_timestamp())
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

            moved[i] = new StockMovedResult(movementId, unitCost, balance.Quantity);
            if (product.IsTracked && line.Lots is { Count: > 0 })
                lotWorks.Add((i, product, movementId, line.Lots));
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
                where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5
                """);
            upd.Parameters.AddWithValue(bal.Quantity);
            upd.Parameters.AddWithValue(bal.AverageCost);
            upd.Parameters.AddWithValue(tx.Now);
            upd.Parameters.AddWithValue(tx.TenantId);
            upd.Parameters.AddWithValue(bal.Id);
            batch.BatchCommands.Add(upd);
        }

        await batch.ExecuteNonQueryAsync(ct);

        if (lotWorks.Count > 0)
            await MoveLotsAsync(tx, warehouseId, direction, lotWorks, allowNegative, ct);

        if (entriesForAvgCost.Count > 0)
            await RecomputeProductAverageCostsAsync(tx, entriesForAvgCost, ct);

        return moved;
    }

    private sealed class LotRow
    {
        public Guid Id { get; init; }
        public Guid ProductId { get; init; }
        public string Kind { get; init; } = string.Empty;
        public string Code { get; init; } = string.Empty;
        public DateOnly? Expiration { get; set; }
    }

    private sealed class LotBalanceRow
    {
        public Guid Id { get; init; }
        public decimal Quantity { get; set; }
    }

    private static async Task MoveLotsAsync(
        DbWriteTx tx,
        Guid warehouseId,
        string direction,
        List<(int Index, ProductStockInfo Product, Guid MovementId, IReadOnlyList<LotQty> Lots)> work,
        bool allowNegative,
        CancellationToken ct)
    {
        var reqProducts = new List<Guid>();
        var reqCodes = new List<string>();
        foreach (var w in work)
        {
            foreach (var l in w.Lots)
            {
                reqProducts.Add(w.Product.Id);
                reqCodes.Add(l.Code);
            }
        }

        var found = new Dictionary<(Guid ProductId, string Code), LotRow>();
        await using (var findCmd = tx.CreateCommand("""
            select l.id, l.product_id, l.kind, l.code, l.expiration_date
            from stock_lot l
            join unnest($2::uuid[], $3::text[]) as k(product_id, code)
              on l.product_id = k.product_id and l.code = k.code
            where l.tenant_id = public.core_tenant($1) and l.company_uuid = public.core_company($1)
            """))
        {
            findCmd.Parameters.AddWithValue(tx.TenantId);
            findCmd.Parameters.AddWithValue(reqProducts.ToArray());
            findCmd.Parameters.AddWithValue(reqCodes.ToArray());
            await using var r = await findCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var row = new LotRow
                {
                    Id = r.GetGuid(0),
                    ProductId = r.GetGuid(1),
                    Kind = r.GetString(2),
                    Code = r.GetString(3),
                    Expiration = r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4)
                };
                found[(row.ProductId, row.Code)] = row;
            }
        }

        await using (var upsertBatch = new NpgsqlBatch(tx.Connection, tx.Transaction))
        {
            foreach (var w in work)
            {
                for (var i = 0; i < w.Lots.Count; i++)
                {
                    var l = w.Lots[i];
                    var key = (w.Product.Id, l.Code);
                    var path = $"items[{w.Index}].lots[{i}]";
                    if (!found.TryGetValue(key, out var lot))
                    {
                        if (direction == DirectionOut && !allowNegative)
                            throw ProblemException.Invalid(path + ".code", $"{w.Product.Sku}: {NounOf(w.Product.Tracking)} {l.Code} não existe.");

                        lot = new LotRow
                        {
                            Id = Guid.CreateVersion7(),
                            ProductId = w.Product.Id,
                            Kind = w.Product.Tracking,
                            Code = l.Code,
                            Expiration = l.Expiration
                        };
                        found[key] = lot;

                        var ins = new NpgsqlBatchCommand("""
                            insert into stock_lot (company_uuid, id, product_id, kind, code, expiration_date, manufacturing_date, created_at, created_by, updated_at)
                            values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $8)
                            """);
                        ins.Parameters.AddWithValue(tx.TenantId);
                        ins.Parameters.AddWithValue(lot.Id);
                        ins.Parameters.AddWithValue(lot.ProductId);
                        ins.Parameters.AddWithValue(lot.Kind);
                        ins.Parameters.AddWithValue(lot.Code);
                        ins.Parameters.AddWithValue(l.Expiration.HasValue ? (object)l.Expiration.Value : DBNull.Value);
                        ins.Parameters.AddWithValue(l.Manufacturing.HasValue ? (object)l.Manufacturing.Value : DBNull.Value);
                        ins.Parameters.AddWithValue(tx.Now);
                        ins.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                        upsertBatch.BatchCommands.Add(ins);
                        continue;
                    }

                    if (direction != DirectionIn || (!l.Expiration.HasValue && !l.Manufacturing.HasValue))
                        continue;

                    if (l.Expiration.HasValue && lot.Expiration.HasValue && lot.Expiration.Value != l.Expiration.Value)
                        throw ProblemException.Invalid(path + ".expirationDate", $"O lote {l.Code} já tem a validade {lot.Expiration.Value:dd/MM/yyyy}.");

                    if (l.Expiration.HasValue && !lot.Expiration.HasValue)
                        lot.Expiration = l.Expiration;

                    var upd = new NpgsqlBatchCommand("""
                        update stock_lot
                        set expiration_date = coalesce(expiration_date, $3),
                            manufacturing_date = coalesce(manufacturing_date, $4),
                            updated_at = $5
                        where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
                        """);
                    upd.Parameters.AddWithValue(tx.TenantId);
                    upd.Parameters.AddWithValue(lot.Id);
                    upd.Parameters.AddWithValue(l.Expiration.HasValue ? (object)l.Expiration.Value : DBNull.Value);
                    upd.Parameters.AddWithValue(l.Manufacturing.HasValue ? (object)l.Manufacturing.Value : DBNull.Value);
                    upd.Parameters.AddWithValue(tx.Now);
                    upsertBatch.BatchCommands.Add(upd);
                }
            }
            if (upsertBatch.BatchCommands.Count > 0)
                await upsertBatch.ExecuteNonQueryAsync(ct);
        }

        // Insert missing stock_lot_balance rows & lock in sorted lot_id order
        var lotIds = work.SelectMany(w => w.Lots.Select(l => found[(w.Product.Id, l.Code)].Id)).Distinct().OrderBy(id => id).ToArray();
        var productByLot = found.Values.ToDictionary(l => l.Id, l => l.ProductId);

        await using (var insBal = tx.CreateCommand("""
            insert into stock_lot_balance (company_uuid, id, lot_id, product_id, warehouse_id, quantity, updated_at)
            select public.core_company($1), n.id, n.lot_id, n.product_id, $5, 0, $6
            from unnest($2::uuid[], $3::uuid[], $4::uuid[]) with ordinality as n(id, lot_id, product_id, pos)
            order by n.pos
            on conflict (company_uuid, lot_id, warehouse_id) do nothing
            """))
        {
            insBal.Parameters.AddWithValue(tx.TenantId);
            insBal.Parameters.AddWithValue(lotIds.Select(_ => Guid.CreateVersion7()).ToArray());
            insBal.Parameters.AddWithValue(lotIds);
            insBal.Parameters.AddWithValue(lotIds.Select(id => productByLot[id]).ToArray());
            insBal.Parameters.AddWithValue(warehouseId);
            insBal.Parameters.AddWithValue(tx.Now);
            await insBal.ExecuteNonQueryAsync(ct);
        }

        var lotBalances = new Dictionary<Guid, LotBalanceRow>(lotIds.Length);
        await using (var lockBal = tx.CreateCommand("""
            select id, lot_id, quantity
            from stock_lot_balance
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and warehouse_id = $2 and lot_id = any($3)
            order by lot_id
            for update
            """))
        {
            lockBal.Parameters.AddWithValue(tx.TenantId);
            lockBal.Parameters.AddWithValue(warehouseId);
            lockBal.Parameters.AddWithValue(lotIds);
            await using var r = await lockBal.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                lotBalances[r.GetGuid(1)] = new LotBalanceRow { Id = r.GetGuid(0), Quantity = r.GetDecimal(2) };
        }

        // Serial numbers entering must not already be in stock in any warehouse
        var inStockSerials = new HashSet<Guid>();
        if (direction == DirectionIn)
        {
            var serialIds = work
                .Where(w => w.Product.Tracking == "serial")
                .SelectMany(w => w.Lots.Select(l => found[(w.Product.Id, l.Code)].Id))
                .Distinct()
                .ToArray();
            if (serialIds.Length > 0)
            {
                await using var serCmd = tx.CreateCommand("""
                    select lot_id
                    from stock_lot_balance
                    where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and lot_id = any($2)
                    group by lot_id
                    having sum(quantity) > 0
                    """);
                serCmd.Parameters.AddWithValue(tx.TenantId);
                serCmd.Parameters.AddWithValue(serialIds);
                await using var r = await serCmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) inStockSerials.Add(r.GetGuid(0));
            }
        }

        var lotShortages = new Dictionary<string, string[]>(StringComparer.Ordinal);
        await using var moveBatch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        foreach (var w in work)
        {
            for (var i = 0; i < w.Lots.Count; i++)
            {
                var l = w.Lots[i];
                var lot = found[(w.Product.Id, l.Code)];
                var bal = lotBalances[lot.Id];
                var path = $"items[{w.Index}].lots[{i}]";

                if (direction == DirectionIn)
                {
                    if (w.Product.Tracking == "serial" && (inStockSerials.Contains(lot.Id) || bal.Quantity > 0m))
                        throw ProblemException.Invalid(path + ".code", $"{w.Product.Sku}: o número de série {l.Code} já está no estoque.");
                    bal.Quantity = Scale(bal.Quantity + l.Quantity, 4);
                }
                else
                {
                    if (!allowNegative && bal.Quantity < l.Quantity)
                    {
                        lotShortages[path] = [$"{w.Product.Sku}, {NounOf(w.Product.Tracking)} {l.Code}: disponível {FormatTrimmed(bal.Quantity)}, necessário {FormatTrimmed(l.Quantity)}."];
                        continue;
                    }
                    bal.Quantity = Scale(bal.Quantity - l.Quantity, 4);
                }

                var insMl = new NpgsqlBatchCommand("""
                    insert into stock_movement_lot (company_uuid, id, movement_id, lot_id, quantity)
                    values (public.core_company($1), $2, $3, $4, $5)
                    """);
                insMl.Parameters.AddWithValue(tx.TenantId);
                insMl.Parameters.AddWithValue(Guid.CreateVersion7());
                insMl.Parameters.AddWithValue(w.MovementId);
                insMl.Parameters.AddWithValue(lot.Id);
                insMl.Parameters.AddWithValue(l.Quantity);
                moveBatch.BatchCommands.Add(insMl);
            }
        }

        if (lotShortages.Count > 0)
            throw new ProblemException(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais lotes não têm saldo disponível.", lotShortages);

        foreach (var bal in lotBalances.Values)
        {
            var updBal = new NpgsqlBatchCommand("update stock_lot_balance set quantity = $3, updated_at = $4 where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2");
            updBal.Parameters.AddWithValue(tx.TenantId);
            updBal.Parameters.AddWithValue(bal.Id);
            updBal.Parameters.AddWithValue(bal.Quantity);
            updBal.Parameters.AddWithValue(tx.Now);
            moveBatch.BatchCommands.Add(updBal);
        }

        await moveBatch.ExecuteNonQueryAsync(ct);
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
            var cmd = new NpgsqlBatchCommand("update stock_balance set reserved_quantity = $1, updated_at = $2 where tenant_id = public.core_tenant($3) and company_uuid = public.core_company($3) and id = $4");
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
        await using (var lockCmd = tx.CreateCommand("select id from active_product where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2) order by id for no key update"))
        {
            lockCmd.Parameters.AddWithValue(tx.TenantId);
            lockCmd.Parameters.AddWithValue(ids);
            await using var lr = await lockCmd.ExecuteReaderAsync(ct);
            while (await lr.ReadAsync(ct)) { }
        }

        await using (var sumCmd = tx.CreateCommand("""
            select product_id, sum(quantity * average_cost), sum(quantity)
            from stock_balance
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and product_id = any($2) and quantity > 0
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

        var changedIds = new List<Guid>(averages.Count);
        await using (var batch = new NpgsqlBatch(tx.Connection, tx.Transaction))
        {
            foreach (var (pid, avg) in averages)
            {
                var upd = new NpgsqlBatchCommand("""
                    update active_product
                    set average_cost = $1, updated_at = $2, updated_by = $3
                    where tenant_id = public.core_tenant($4) and company_uuid = public.core_company($4) and id = $5 and average_cost is distinct from $1
                    returning id
                    """);
                upd.Parameters.AddWithValue(avg);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                upd.Parameters.AddWithValue(tx.TenantId);
                upd.Parameters.AddWithValue(pid);
                batch.BatchCommands.Add(upd);
            }
            await using var reader = await batch.ExecuteReaderAsync(ct);
            do
            {
                while (await reader.ReadAsync(ct))
                    changedIds.Add(reader.GetGuid(0));
            }
            while (await reader.NextResultAsync(ct));
        }

        foreach (var pid in changedIds)
        {
            var rec = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, tx.TenantId, Decisao.Core.Api.Features.Registers.ProductsEndpoints.ProductSpec, pid, false, ct);
            if (rec is not null)
                await tx.AuditAsync("Product", pid, AuditRevType.Update, GenericCrudEngine.BuildSnapshotJson(rec), ct);
        }
    }

    private static string FormatTrimmed(decimal value) =>
        value.ToString("0.####", CultureInfo.InvariantCulture);
}
