using Decisao.Api.Core;
using Decisao.Api.Registers;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Stock;

/// <summary>
/// The only way the stock changes (04 §11.2): each line becomes a StockMovement and updates
/// the StockBalance of the product in the warehouse, locked (SELECT ... FOR UPDATE) until
/// the commit of the caller's transaction, so concurrent documents never oversell.
///
/// Entries recompute the weighted average cost; exits take the current one and keep it.
/// Products that do not control stock (services) make no movement.
/// </summary>
public sealed class StockService(AppDb db)
{
    // Until the company settings exist (02 §11), negative stock is never allowed
    public const bool AllowNegativeStock = false;

    /// <summary>A product and quantity; unitCost only for entries (null = the current average cost)</summary>
    public sealed record Line(Guid ProductId, decimal? Quantity, decimal? UnitCost = null, string? Notes = null);

    /// <summary>The source of the movements: what made them</summary>
    public sealed record Source(string Reason, string SourceType, Guid? SourceId, Guid? ReversalOf = null)
    {
        public static Source Of(string reason, string sourceType, Guid sourceId) => new(reason, sourceType, sourceId);
    }

    public Task<Product?> ProductOf(Guid id) => db.Set<Product>().FirstOrDefaultAsync(p => p.Id == id);

    public async Task<Warehouse> RequireWarehouse(Guid? warehouseId, string field)
    {
        var warehouse = warehouseId is { } id ? await db.Set<Warehouse>().FirstOrDefaultAsync(w => w.Id == id) : null;
        if (warehouse is null)
        {
            throw Problem.Validation(field, "Depósito não encontrado.");
        }
        if (!warehouse.Active)
        {
            throw Problem.Validation(field, "O depósito está inativo.");
        }
        return warehouse;
    }

    /// <summary>
    /// Moves the lines in or out of the warehouse. An exit larger than the available
    /// quantity is a 409 insufficient_stock listing every short line ("items[i]"), unless
    /// allowNegative (inventory and reversals of entries that were already used).
    /// Answers the movements made, in the order of the lines (null for lines without stock control).
    /// </summary>
    public async Task<List<StockMovement?>> Move(Guid warehouseId, string direction, Source source, IReadOnlyList<Line> lines,
        bool allowNegative)
    {
        var movements = new StockMovement?[lines.Count];
        var shortages = new Dictionary<string, List<string>>();
        // Locks are taken in product order, so two documents never wait for each other
        foreach (var i in ProductOrder(lines))
        {
            var line = lines[i];
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == line.ProductId)
                ?? throw Problem.Validation($"items[{i}].productId", "Produto não encontrado.");
            if (!product.ControlsStock || product.Kind == "service")
            {
                continue;
            }
            if (line.Quantity is not { } quantity || quantity <= 0)
            {
                throw Problem.Validation($"items[{i}].quantity", "A quantidade deve ser maior que zero.");
            }
            var balance = await LockBalance(product.Id, warehouseId);
            if (direction == StockMovement.Out && !(allowNegative || AllowNegativeStock) && balance.Available < quantity)
            {
                shortages[$"items[{i}]"] = [Shortage(product, balance, quantity)];
                continue;
            }
            movements[i] = await Apply(product, balance, direction, source, line);
        }
        if (shortages.Count > 0)
        {
            throw Insufficient(shortages);
        }
        return [.. movements];
    }

    /// <summary>
    /// Reserves the lines for a confirmed sale (04 §11.3): reserved_quantity grows, and the
    /// available quantity must cover it (409 insufficient_stock as in Move)
    /// </summary>
    public async Task Reserve(Guid warehouseId, IReadOnlyList<Line> lines)
    {
        var shortages = new Dictionary<string, List<string>>();
        foreach (var i in ProductOrder(lines))
        {
            var line = lines[i];
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == line.ProductId);
            if (product is null || !product.ControlsStock || product.Kind == "service")
            {
                continue;
            }
            var balance = await LockBalance(product.Id, warehouseId);
            var quantity = line.Quantity ?? 0;
            if (!AllowNegativeStock && balance.Available < quantity)
            {
                shortages[$"items[{i}]"] = [Shortage(product, balance, quantity)];
                continue;
            }
            balance.ReservedQuantity += quantity;
            balance.UpdatedAt = Clock.Now();
        }
        if (shortages.Count > 0)
        {
            throw Insufficient(shortages);
        }
    }

    // Undoes Reserve (the sale was completed, changed or cancelled)
    public async Task Release(Guid warehouseId, IReadOnlyList<Line> lines)
    {
        foreach (var i in ProductOrder(lines))
        {
            var line = lines[i];
            var product = await db.Set<Product>().FirstOrDefaultAsync(p => p.Id == line.ProductId);
            if (product is null || !product.ControlsStock || product.Kind == "service")
            {
                continue;
            }
            var balance = await LockBalance(product.Id, warehouseId);
            balance.ReservedQuantity = Math.Max(0, balance.ReservedQuantity - (line.Quantity ?? 0));
            balance.UpdatedAt = Clock.Now();
        }
    }

    public static Problem Insufficient(IReadOnlyDictionary<string, List<string>> shortages) =>
        new(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais itens não têm saldo disponível.", shortages);

    private static string Shortage(Product product, StockBalance balance, decimal quantity) =>
        $"{product.Sku}: disponível {Plain(balance.Available)}, necessário {Plain(quantity)}.";

    // BigDecimal.stripTrailingZeros().toPlainString()
    public static string Plain(decimal value) => (value / 1.0000000000000000000000000000m)
        .ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static List<int> ProductOrder(IReadOnlyList<Line> lines) =>
        Enumerable.Range(0, lines.Count).OrderBy(i => lines[i].ProductId).ToList();

    // The balance row, created when missing and locked until the commit
    public async Task<StockBalance> LockBalance(Guid productId, Guid warehouseId)
    {
        var tracked = db.ChangeTracker.Entries<StockBalance>()
            .FirstOrDefault(e => e.Entity.ProductId == productId && e.Entity.WarehouseId == warehouseId)?.Entity;
        await db.Database.ExecuteSqlRawAsync("""
            insert into stock_balance (id, tenant_id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            values ({0}, {1}, {2}, {3}, 0, 0, 0, now())
            on conflict (tenant_id, product_id, warehouse_id) do nothing
            """, Ids.New(), db.TenantId, productId, warehouseId);
        var balance = await db.Set<StockBalance>()
            .FromSqlRaw("select * from stock_balance where product_id = {0} and warehouse_id = {1} for update", productId, warehouseId)
            .FirstAsync();
        return tracked ?? balance;
    }

    private async Task<StockMovement> Apply(Product product, StockBalance balance, string direction, Source source, Line line)
    {
        var quantity = Math.Round(line.Quantity!.Value, 4, MidpointRounding.AwayFromZero).ToScale(4);
        decimal unitCost;
        if (direction == StockMovement.In)
        {
            unitCost = Math.Round(line.UnitCost ?? balance.AverageCost, 4, MidpointRounding.AwayFromZero).ToScale(4);
            // Weighted average; a balance at or below zero starts over from the entry cost
            balance.AverageCost = balance.Quantity <= 0
                ? unitCost
                : Math.Round((balance.Quantity * balance.AverageCost + quantity * unitCost) / (balance.Quantity + quantity), 4,
                    MidpointRounding.AwayFromZero).ToScale(4);
            balance.Quantity += quantity;
        }
        else
        {
            unitCost = balance.AverageCost;
            balance.Quantity -= quantity;
        }
        var now = Clock.Now();
        balance.LastMovementAt = now;
        balance.UpdatedAt = now;
        var movement = new StockMovement
        {
            CreatedBy = db.Tenant.Actor,
            ProductId = product.Id,
            WarehouseId = balance.WarehouseId,
            Direction = direction,
            Reason = source.Reason,
            Quantity = quantity,
            UnitCost = unitCost,
            TotalCost = Math.Round(quantity * unitCost, 2, MidpointRounding.AwayFromZero).ToScale(2),
            BalanceAfter = balance.Quantity,
            AverageCostAfter = balance.AverageCost,
            SourceType = source.SourceType,
            SourceId = source.SourceId,
            ReversalOf = source.ReversalOf,
            Notes = string.IsNullOrWhiteSpace(line.Notes) ? null : line.Notes.Trim(),
            OccurredAt = now,
            CreatedAt = now,
        };
        db.Add(movement);
        if (direction == StockMovement.In)
        {
            await db.SaveChangesAsync();
            product.AverageCost = await ConsolidatedAverageCost(product.Id, balance.AverageCost);
        }
        return movement;
    }

    // products.average_cost: the average of the warehouses with stock, weighted by quantity
    private async Task<decimal> ConsolidatedAverageCost(Guid productId, decimal fallback)
    {
        var rows = await db.Set<StockBalance>().Where(b => b.ProductId == productId && b.Quantity > 0)
            .GroupBy(b => 1).Select(g => new { Value = g.Sum(b => b.Quantity * b.AverageCost), Quantity = g.Sum(b => b.Quantity) })
            .ToListAsync();
        if (rows.Count == 0 || rows[0].Quantity == 0)
        {
            return fallback;
        }
        return Math.Round(rows[0].Value / rows[0].Quantity, 4, MidpointRounding.AwayFromZero).ToScale(4);
    }
}

public static class Decimals
{
    /// <summary>The value with exactly the given decimal places, as BigDecimal.setScale writes it</summary>
    public static decimal ToScale(this decimal value, int places) =>
        Math.Round(value, places, MidpointRounding.AwayFromZero) + Zero(places);

    // 0 with the given scale: 0.00, 0.0000
    public static decimal Zero(int places) => new(0, 0, 0, false, (byte)places);
}

/// <summary>
/// Reads of the stock: balances and movements with their product and warehouse, filtered
/// and paginated (04 §6). Costs are left null for whoever cannot see them.
/// </summary>
public sealed class StockQueries(AppDb db)
{
    public sealed record BalanceView(Guid ProductId, string? Sku, string? Name, Guid WarehouseId, string? WarehouseCode,
        string? WarehouseName, Guid? StoreId, decimal Quantity, decimal Reserved, decimal Available, decimal? AverageCost,
        decimal MinStock, DateTimeOffset? LastMovementAt);

    public sealed record MovementView(Guid Id, Guid ProductId, string? Sku, string? Name, Guid WarehouseId,
        string? WarehouseCode, string Direction, string Reason, decimal Quantity, decimal? UnitCost, decimal? TotalCost,
        decimal BalanceAfter, decimal? AverageCostAfter, string? SourceType, Guid? SourceId, Guid? ReversalOf, string? Notes,
        DateTimeOffset OccurredAt, Guid? CreatedBy);

    public sealed record Page<T>(List<T> Items, long Total);

    public sealed record BalanceFilter(Guid? WarehouseId, Guid? StoreId, Guid? ProductId, List<Guid>? CategoryIds, string? Q,
        bool BelowMin, bool NonZero);

    public sealed record MovementFilter(Guid? ProductId, Guid? WarehouseId, string? Reason, string? Direction,
        string? SourceType, Guid? SourceId, DateOnly? DateFrom, DateOnly? DateTo);

    // Classes with setters, not positional records, so EF can filter and sort by their members
    private sealed class BalanceRow
    {
        public required StockBalance B { get; init; }
        public string? Sku { get; init; }
        public string? Name { get; init; }
        public string? Barcode { get; init; }
        public Guid? CategoryId { get; init; }
        public decimal MinStock { get; init; }
        public string? WarehouseCode { get; init; }
        public string? WarehouseName { get; init; }
        public Guid? StoreId { get; init; }
    }

    private IQueryable<BalanceRow> BalanceRows() =>
        from b in db.Set<StockBalance>()
        join p in db.Set<Product>() on b.ProductId equals p.Id
        join w in db.Set<Warehouse>() on b.WarehouseId equals w.Id
        select new BalanceRow
        {
            B = b,
            Sku = p.Sku,
            Name = p.Name,
            Barcode = p.Barcode,
            CategoryId = p.CategoryId,
            MinStock = p.MinStock,
            WarehouseCode = w.Code,
            WarehouseName = w.Name,
            StoreId = w.StoreId,
        };

    public async Task<Page<BalanceView>> Balances(BalanceFilter filter, int page, int size, bool withCost)
    {
        var rows = BalanceRows();
        if (filter.WarehouseId is { } warehouse)
        {
            rows = rows.Where(r => r.B.WarehouseId == warehouse);
        }
        if (filter.StoreId is { } store)
        {
            rows = rows.Where(r => r.StoreId == store);
        }
        if (filter.ProductId is { } product)
        {
            rows = rows.Where(r => r.B.ProductId == product);
        }
        if (filter.CategoryIds is { } categories)
        {
            rows = rows.Where(r => r.CategoryId != null && categories.Contains(r.CategoryId.Value));
        }
        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            var q = "%" + filter.Q.Trim().ToLowerInvariant() + "%";
            rows = rows.Where(r => EF.Functions.Like(r.Name!.ToLower(), q) || EF.Functions.Like(r.Sku!.ToLower(), q)
                || EF.Functions.Like(r.Barcode!, q));
        }
        if (filter.BelowMin)
        {
            rows = rows.Where(r => r.B.Quantity < r.MinStock);
        }
        if (filter.NonZero)
        {
            rows = rows.Where(r => r.B.Quantity != 0);
        }
        var total = await rows.LongCountAsync();
        var items = await rows.OrderBy(r => r.Name).ThenBy(r => r.WarehouseCode).ThenBy(r => r.B.Id)
            .Skip(page * size).Take(size).ToListAsync();
        return new Page<BalanceView>(items.Select(r => new BalanceView(r.B.ProductId, r.Sku, r.Name, r.B.WarehouseId,
            r.WarehouseCode, r.WarehouseName, r.StoreId, r.B.Quantity, r.B.ReservedQuantity, r.B.Available,
            withCost ? r.B.AverageCost : null, r.MinStock, r.B.LastMovementAt)).ToList(), total);
    }

    private sealed class MovementRow
    {
        public required StockMovement M { get; init; }
        public string? Sku { get; init; }
        public string? Name { get; init; }
        public string? WarehouseCode { get; init; }
    }

    private IQueryable<MovementRow> MovementRows() =>
        from m in db.Set<StockMovement>()
        join p in db.Set<Product>() on m.ProductId equals p.Id
        join w in db.Set<Warehouse>() on m.WarehouseId equals w.Id
        select new MovementRow { M = m, Sku = p.Sku, Name = p.Name, WarehouseCode = w.Code };

    public async Task<Page<MovementView>> Movements(MovementFilter filter, int page, int size, bool withCost)
    {
        var rows = MovementRows();
        if (filter.ProductId is { } product)
        {
            rows = rows.Where(r => r.M.ProductId == product);
        }
        if (filter.WarehouseId is { } warehouse)
        {
            rows = rows.Where(r => r.M.WarehouseId == warehouse);
        }
        if (filter.Reason is { } reason)
        {
            rows = rows.Where(r => r.M.Reason == reason);
        }
        if (filter.Direction is { } direction)
        {
            rows = rows.Where(r => r.M.Direction == direction);
        }
        if (filter.SourceType is { } sourceType)
        {
            rows = rows.Where(r => r.M.SourceType == sourceType);
        }
        if (filter.SourceId is { } sourceId)
        {
            rows = rows.Where(r => r.M.SourceId == sourceId);
        }
        if (filter.DateFrom is { } from)
        {
            var start = StartOfDay(from);
            rows = rows.Where(r => r.M.OccurredAt >= start);
        }
        if (filter.DateTo is { } to)
        {
            var end = StartOfDay(to.AddDays(1));
            rows = rows.Where(r => r.M.OccurredAt < end);
        }
        var total = await rows.LongCountAsync();
        var items = await rows.OrderByDescending(r => r.M.OccurredAt).ThenByDescending(r => r.M.Id)
            .Skip(page * size).Take(size).ToListAsync();
        return new Page<MovementView>(items.Select(r => View(r, withCost)).ToList(), total);
    }

    // The given movements, in the given order
    public async Task<List<MovementView>> Movements(List<Guid> ids, bool withCost)
    {
        if (ids.Count == 0)
        {
            return [];
        }
        var byId = (await MovementRows().Where(r => ids.Contains(r.M.Id)).ToListAsync()).ToDictionary(r => r.M.Id);
        return ids.Select(id => View(byId[id], withCost)).ToList();
    }

    // Dates of the filters are days of the company (01 §5): São Paulo until the company has a timezone
    public static DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Clock.Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static MovementView View(MovementRow r, bool withCost) => new(r.M.Id, r.M.ProductId, r.Sku, r.Name,
        r.M.WarehouseId, r.WarehouseCode, r.M.Direction, r.M.Reason, r.M.Quantity, withCost ? r.M.UnitCost : null,
        withCost ? r.M.TotalCost : null, r.M.BalanceAfter, withCost ? r.M.AverageCostAfter : null, r.M.SourceType,
        r.M.SourceId, r.M.ReversalOf, r.M.Notes, r.M.OccurredAt, r.M.CreatedBy);
}
