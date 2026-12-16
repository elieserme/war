using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.Products;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Stock;

/// <summary>A product and quantity; UnitCost only for entries (null = the current average cost); Lots of a tracked product, adding to the quantity</summary>
public sealed record StockLine(Guid Product, decimal? Quantity, decimal? UnitCost = null, string? Notes = null,
    IReadOnlyList<LotQty>? Lots = null);

/// <summary>What made the movements</summary>
public sealed record StockSource(string Reason, string? SourceType, Guid? SourceId, Guid? ReversalOf = null)
{
    /// <summary>
    /// The lines of tracked products may come without lots (a sale made offline, the return of
    /// what left before the product was tracked): they move the product only
    /// </summary>
    public bool LotsOptional { get; init; }

    public static StockSource Of(string reason, string sourceType, Guid id) => new(reason, sourceType, id);
}

/// <summary>A movement made: its id and the cost it took</summary>
public sealed record Moved(Guid Id, decimal UnitCost);

/// <summary>What the stock needs of a product</summary>
public sealed record StockProduct(Guid Id, string Sku, string Kind, bool ControlsStock, decimal CostPrice, string Tracking = "none")
{
    public bool Stocked => ControlsStock && Kind != "service";

    /// <summary>Moves its stock by lot or serial number (04 §6.3)</summary>
    public bool Tracked => Stocked && Tracking is Stock.Tracking.Lot or Stock.Tracking.Serial;
}

/// <summary>
/// The only way the stock changes (04 §11.2): each line becomes a stock_movement and updates
/// the balance of the product in the warehouse, locked until the commit, so concurrent
/// documents never oversell. Entries recompute the weighted average cost; exits take the
/// current one and keep it. Products that do not control stock (services) make no movement.
/// </summary>
public sealed partial class StockService(AppDbContext db, AuditTrail trail)
{
    public const string In = "in";
    public const string Out = "out";

    /// <summary>
    /// The company's allowNegativeStock (02 §11, 04 §11.2): an exit larger than the available
    /// quantity goes through, leaving the balance negative
    /// </summary>
    public async Task<bool> NegativeAllowed() => (await Companies.CompanySettings.Load(db)).AllowNegativeStock;

    public static decimal Scale(decimal value, int places) => Math.Round(value, places, MidpointRounding.AwayFromZero);

    public async Task<StockProduct?> Product(Guid id) => (await Products([id])).GetValueOrDefault(id);

    /// <summary>422 on field unless the warehouse exists and is active</summary>
    public async Task RequireWarehouse(Guid? id, string field)
    {
        var active = id is null ? null : (await db.Sql.Rows($"select active from warehouse where tenant_id = {db.CurrentTenantId} and id = {id}",
            r => (bool?)r.GetBoolean(0))).FirstOrDefault();
        if (active is null)
        {
            throw Problem.Invalid(field, "Depósito não encontrado.").ToException();
        }
        if (active == false)
        {
            throw Problem.Invalid(field, "O depósito está inativo.").ToException();
        }
    }

    /// <summary>The balance row, created when missing and locked until the commit</summary>
    public async Task<StockBalance> LockBalance(Guid product, Guid warehouse)
    {
        var tenant = db.CurrentTenantId;
        await db.Sql.Execute($"""
            insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            values ({tenant}, {Ids.New()}, {product}, {warehouse}, 0, 0, 0, now())
            on conflict (tenant_id, product_id, warehouse_id) do nothing
            """);
        return (await db.Sql.List<StockBalance>(db.Sql.From<StockBalance>($"t.product_id = {product} and t.warehouse_id = {warehouse}")
            .Push(" for update")))[0];
    }

    public static decimal Available(StockBalance b) => b.Quantity - b.ReservedQuantity;

    /// <summary>The 409 of the lines without stock</summary>
    public static ProblemException Insufficient(IDictionary<string, List<string>> shortages) =>
        new Problem(409, "insufficient_stock", "Estoque insuficiente", "Um ou mais itens não têm saldo disponível.",
            new SortedDictionary<string, List<string>>(shortages, StringComparer.Ordinal)).ToException();

    private static string Shortage(StockProduct product, StockBalance balance, decimal quantity) =>
        $"{product.Sku}: disponível {Ledger.Plain(Available(balance))}, necessário {Ledger.Plain(quantity)}.";

    /// <summary>Locks are taken in product order, so two documents never wait for each other</summary>
    private static IEnumerable<int> ProductOrder(IReadOnlyList<StockLine> lines) =>
        Enumerable.Range(0, lines.Count).OrderBy(i => lines[i].Product.ToString(), StringComparer.Ordinal);

    /// <summary>
    /// Moves the lines in or out of the warehouse. An exit larger than the available quantity is
    /// a 409 insufficient_stock listing every short line ("items[i]"), unless allowNegative
    /// (inventory). Answers the movements made in the order of the lines (null for lines without
    /// stock control); first is the index of the first line in the errors.
    /// </summary>
    /// <remarks>
    /// A fixed number of statements whatever the count of lines: the products in one read, the
    /// balances created and locked in two (in product order, as the lines were locked one by one
    /// before), the movements in one save, and the average costs of the entries in one pass.
    /// </remarks>
    public async Task<Moved?[]> MoveLines(Guid warehouse, string direction, StockSource source, IReadOnlyList<StockLine> lines,
        bool allowNegative, int first = 0)
    {
        var moved = new Moved?[lines.Count];
        var shortages = new Dictionary<string, List<string>>();
        var order = ProductOrder(lines).ToList();
        var products = await Products(lines.Select(l => l.Product));
        var stocked = new List<(int Index, StockProduct Product, decimal Quantity)>();
        foreach (var i in order)
        {
            var line = lines[i];
            var product = products.GetValueOrDefault(line.Product)
                ?? throw Problem.Invalid($"items[{first + i}].productId", "Produto não encontrado.").ToException();
            if (!product.Stocked)
            {
                continue;
            }
            if (line.Quantity is not > 0)
            {
                throw Problem.Invalid($"items[{first + i}].quantity", "A quantidade deve ser maior que zero.").ToException();
            }
            if (product.Tracked)
            {
                Lots.Check(product, line.Quantity.Value, line.Lots ?? [], !source.LotsOptional, $"items[{first + i}].lots");
            }
            stocked.Add((i, product, line.Quantity.Value));
        }
        if (stocked.Count == 0)
        {
            return moved;
        }
        if (direction == Out && !allowNegative)
        {
            allowNegative = await NegativeAllowed();
        }
        var balances = await LockBalances(stocked.Select(s => s.Product.Id), warehouse);
        var work = new List<LotWork>();
        var movements = new List<StockMovement>();
        foreach (var (i, product, quantity) in stocked)
        {
            var balance = balances[product.Id];
            if (direction == Out && !allowNegative && Available(balance) < quantity)
            {
                shortages[$"items[{first + i}]"] = [Shortage(product, balance, quantity)];
                continue;
            }
            moved[i] = Apply(product, balance, direction, source, lines[i], quantity, movements);
            if (product.Tracked && lines[i].Lots is { Count: > 0 } lots)
            {
                work.Add(new LotWork(first + i, product, moved[i]!.Id, lots));
            }
        }
        if (shortages.Count > 0)
        {
            throw Insufficient(shortages);
        }
        await db.Sql.UpdateMany(stocked.Select(s => balances[s.Product.Id]).Distinct().ToList());
        await db.Sql.InsertMany(movements);
        await MoveLots(warehouse, direction, work, allowNegative);
        if (direction == In)
        {
            await UpdateAverageCosts(stocked.Select(s => s.Product.Id).Distinct().ToDictionary(p => p, p => balances[p].AverageCost));
        }
        return moved;
    }

    /// <summary>The products of the ids, by id (one read)</summary>
    public async Task<Dictionary<Guid, StockProduct>> Products(IEnumerable<Guid> ids)
    {
        var list = ids.Distinct().ToArray();
        return (await db.Sql.Rows($"""
            select id, sku, kind, controls_stock, cost_price, tracking from product where tenant_id = {db.CurrentTenantId} and id = any({list})
            """, r => new StockProduct(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetDecimal(4), r.GetString(5))))
            .ToDictionary(p => p.Id);
    }

    /// <summary>The balance rows of the products in the warehouse, created when missing and locked (in product order) until the commit</summary>
    public async Task<Dictionary<Guid, StockBalance>> LockBalances(IEnumerable<Guid> products, Guid warehouse)
    {
        var tenant = db.CurrentTenantId;
        var ids = products.Distinct().OrderBy(p => p.ToString(), StringComparer.Ordinal).ToArray();
        var fresh = ids.Select(_ => Ids.New()).ToArray();
        await db.Sql.Execute($"""
            insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            select {tenant}, b.id, b.product_id, {warehouse}, 0, 0, 0, now()
            from unnest({fresh}, {ids}) as b(id, product_id)
            order by b.product_id
            on conflict (tenant_id, product_id, warehouse_id) do nothing
            """);
        var rows = await db.Sql.List<StockBalance>(db.Sql.From<StockBalance>($"t.warehouse_id = {warehouse} and t.product_id = any({ids})")
            .Push(" order by t.product_id for update"));
        return rows.ToDictionary(b => b.ProductId);
    }

    /// <summary>
    /// Locks the balances of the stocked products in both warehouses of a transfer, in the order
    /// of the warehouses: a transfer A to B and another B to A at once never wait for each other
    /// </summary>
    public async Task LockTransfer(Guid from, Guid to, IEnumerable<Guid> items)
    {
        var products = await Products(items);
        var stocked = products.Values.Where(p => p.Stocked).Select(p => p.Id).ToList();
        if (stocked.Count == 0)
        {
            return;
        }
        foreach (var warehouse in new[] { from, to }.Distinct().OrderBy(w => w.ToString(), StringComparer.Ordinal))
        {
            await LockBalances(stocked, warehouse);
        }
    }

    private Moved Apply(StockProduct product, StockBalance balance, string direction, StockSource source, StockLine line, decimal quantity,
        List<StockMovement> movements)
    {
        quantity = Scale(quantity, 4);
        decimal unitCost;
        if (direction == In)
        {
            unitCost = Scale(line.UnitCost ?? balance.AverageCost, 4);
            // Weighted average; a balance at or below zero starts over from the entry cost
            balance.AverageCost = balance.Quantity <= 0
                ? unitCost
                : Scale((balance.Quantity * balance.AverageCost + quantity * unitCost) / (balance.Quantity + quantity), 4);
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
        var notes = line.Notes?.Trim();
        // The id and occurredAt come after the lock of the balance: documents that waited for each
        // other go into the history in the order they changed the balance
        var movement = new StockMovement
        {
            Id = Ids.New(), CreatedAt = now, CreatedBy = db.Tenant.ActorId, ProductId = product.Id, WarehouseId = balance.WarehouseId,
            Direction = direction, Reason = source.Reason, Quantity = quantity, UnitCost = unitCost,
            TotalCost = Scale(quantity * unitCost, 2), BalanceAfter = balance.Quantity, AverageCostAfter = balance.AverageCost,
            SourceType = source.SourceType, SourceId = source.SourceId, ReversalOf = source.ReversalOf,
            Notes = string.IsNullOrEmpty(notes) ? null : notes, OccurredAt = Clock.Now(),
        };
        movements.Add(movement);
        return new Moved(movement.Id, unitCost);
    }

    /// <summary>
    /// product.averageCost of each product (the fallback when no warehouse has stock): the
    /// average of the warehouses with stock, weighted by quantity; through the record, so the
    /// product keeps its history
    /// </summary>
    private async Task UpdateAverageCosts(Dictionary<Guid, decimal> fallbacks)
    {
        var ids = fallbacks.Keys.OrderBy(p => p.ToString(), StringComparer.Ordinal).ToArray();
        var sql = db.Sql;
        var sums = (await sql.Rows($"""
            select product_id, sum(quantity * average_cost), sum(quantity) from stock_balance
            where tenant_id = {sql.TenantId} and product_id = any({ids}) and quantity > 0 group by product_id
            """, r => (Product: r.GetGuid(0), Value: r.GetDecimal(1), Quantity: r.GetDecimal(2)))).ToDictionary(s => s.Product);
        var changed = new List<Product>();
        foreach (var product in await sql.List<Product>(sql.From<Product>($"t.id = any({ids})").Push(" order by t.id for update")))
        {
            var average = sums.TryGetValue(product.Id, out var s) && s.Quantity != 0 ? Scale(s.Value / s.Quantity, 4) : fallbacks[product.Id];
            var before = Crud.Json(ProductResource.Snap(product));
            product.AverageCost = average;
            var snapshot = ProductResource.Snap(product);
            if (Crud.Json(snapshot) != before)
            {
                trail.Record("Product", product.Id, RevType.Update, snapshot);
                changed.Add(product);
            }
        }
        await sql.UpdateMany(changed);
    }

    /// <summary>The stocked lines in product order with their products and locked balances (unknown products are skipped)</summary>
    private async Task<List<(int Index, StockProduct Product, StockBalance Balance)>> Locked(Guid warehouse, IReadOnlyList<StockLine> lines)
    {
        var products = await Products(lines.Select(l => l.Product));
        var stocked = ProductOrder(lines)
            .Select(i => (Index: i, Product: products.GetValueOrDefault(lines[i].Product)))
            .Where(s => s.Product is { Stocked: true }).ToList();
        if (stocked.Count == 0)
        {
            return [];
        }
        var balances = await LockBalances(stocked.Select(s => s.Product!.Id), warehouse);
        return stocked.Select(s => (s.Index, s.Product!, balances[s.Product!.Id])).ToList();
    }

    /// <summary>Reserves the lines for a confirmed sale (04 §11.3): the available quantity must cover them (409 as MoveLines)</summary>
    public async Task Reserve(Guid warehouse, IReadOnlyList<StockLine> lines)
    {
        var shortages = new Dictionary<string, List<string>>();
        var negative = await NegativeAllowed();
        var locked = await Locked(warehouse, lines);
        foreach (var (i, product, balance) in locked)
        {
            var quantity = lines[i].Quantity ?? 0;
            if (!negative && Available(balance) < quantity)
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
        await db.Sql.UpdateMany(locked.Select(l => l.Balance).Distinct().ToList());
    }

    /// <summary>Undoes Reserve (the sale was completed, changed or cancelled)</summary>
    public async Task Release(Guid warehouse, IReadOnlyList<StockLine> lines)
    {
        var locked = await Locked(warehouse, lines);
        foreach (var (i, _, balance) in locked)
        {
            balance.ReservedQuantity = Math.Max(balance.ReservedQuantity - (lines[i].Quantity ?? 0), 0);
            balance.UpdatedAt = Clock.Now();
        }
        await db.Sql.UpdateMany(locked.Select(l => l.Balance).Distinct().ToList());
    }
}
