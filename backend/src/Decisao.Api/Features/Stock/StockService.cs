using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;
using Decisao.Api.Features.Products;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Stock;

/// <summary>A product and quantity; UnitCost only for entries (null = the current average cost)</summary>
public sealed record StockLine(Guid Product, decimal? Quantity, decimal? UnitCost = null, string? Notes = null);

/// <summary>What made the movements</summary>
public sealed record StockSource(string Reason, string? SourceType, Guid? SourceId, Guid? ReversalOf = null)
{
    public static StockSource Of(string reason, string sourceType, Guid id) => new(reason, sourceType, id);
}

/// <summary>A movement made: its id and the cost it took</summary>
public sealed record Moved(Guid Id, decimal UnitCost);

/// <summary>What the stock needs of a product</summary>
public sealed record StockProduct(Guid Id, string Sku, string Kind, bool ControlsStock, decimal CostPrice)
{
    public bool Stocked => ControlsStock && Kind != "service";
}

/// <summary>
/// The only way the stock changes (04 §11.2): each line becomes a stock_movement and updates
/// the balance of the product in the warehouse, locked until the commit, so concurrent
/// documents never oversell. Entries recompute the weighted average cost; exits take the
/// current one and keep it. Products that do not control stock (services) make no movement.
/// </summary>
public sealed class StockService(AppDbContext db, AuditTrail trail)
{
    public const string In = "in";
    public const string Out = "out";

    /// <summary>Until the company settings exist (02 §11), negative stock is never allowed</summary>
    public const bool AllowNegativeStock = false;

    public static decimal Scale(decimal value, int places) => Math.Round(value, places, MidpointRounding.AwayFromZero);

    public Task<StockProduct?> Product(Guid id) => db.Products.Where(p => p.Id == id)
        .Select(p => new StockProduct(p.Id, p.Sku, p.Kind, p.ControlsStock, p.CostPrice)).FirstOrDefaultAsync();

    /// <summary>422 on field unless the warehouse exists and is active</summary>
    public async Task RequireWarehouse(Guid? id, string field)
    {
        var active = id is null ? null : await db.Warehouses.Where(w => w.Id == id).Select(w => (bool?)w.Active).FirstOrDefaultAsync();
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
        await db.Database.ExecuteSqlAsync($"""
            insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
            values ({tenant}, {Ids.New()}, {product}, {warehouse}, 0, 0, 0, now())
            on conflict (tenant_id, product_id, warehouse_id) do nothing
            """);
        return await db.StockBalances.FromSql($"""
            select * from stock_balance where tenant_id = {tenant} and product_id = {product} and warehouse_id = {warehouse} for update
            """).FirstAsync();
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
    public async Task<Moved?[]> MoveLines(Guid warehouse, string direction, StockSource source, IReadOnlyList<StockLine> lines,
        bool allowNegative, int first = 0)
    {
        var moved = new Moved?[lines.Count];
        var shortages = new Dictionary<string, List<string>>();
        foreach (var i in ProductOrder(lines))
        {
            var line = lines[i];
            var product = await Product(line.Product)
                ?? throw Problem.Invalid($"items[{first + i}].productId", "Produto não encontrado.").ToException();
            if (!product.Stocked)
            {
                continue;
            }
            if (line.Quantity is not > 0)
            {
                throw Problem.Invalid($"items[{first + i}].quantity", "A quantidade deve ser maior que zero.").ToException();
            }
            var quantity = line.Quantity.Value;
            var balance = await LockBalance(product.Id, warehouse);
            if (direction == Out && !(allowNegative || AllowNegativeStock) && Available(balance) < quantity)
            {
                shortages[$"items[{first + i}]"] = [Shortage(product, balance, quantity)];
                continue;
            }
            moved[i] = await Apply(product, balance, direction, source, line, quantity);
        }
        if (shortages.Count > 0)
        {
            throw Insufficient(shortages);
        }
        return moved;
    }

    private async Task<Moved> Apply(StockProduct product, StockBalance balance, string direction, StockSource source,
        StockLine line, decimal quantity)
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
        db.StockMovements.Add(movement);
        await db.SaveChangesAsync();
        if (direction == In)
        {
            await UpdateAverageCost(product.Id, balance.AverageCost);
        }
        return new Moved(movement.Id, unitCost);
    }

    /// <summary>product.averageCost: the average of the warehouses with stock, weighted by quantity; through the record, so the product keeps its history</summary>
    private async Task UpdateAverageCost(Guid productId, decimal fallback)
    {
        var sums = await db.StockBalances.Where(b => b.ProductId == productId && b.Quantity > 0)
            .GroupBy(b => 1).Select(g => new { Value = g.Sum(b => b.Quantity * b.AverageCost), Quantity = g.Sum(b => b.Quantity) })
            .FirstOrDefaultAsync();
        var average = sums is { Quantity: not 0 } ? Scale(sums.Value / sums.Quantity, 4) : fallback;
        await Infrastructure.Persistence.Locks.Row(db, "product", productId);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == productId);
        if (product is null)
        {
            return;
        }
        var before = Crud.Json(ProductResource.Snap(product));
        product.AverageCost = average;
        var snapshot = ProductResource.Snap(product);
        if (Crud.Json(snapshot) != before)
        {
            trail.Record("Product", product.Id, RevType.Update, snapshot);
        }
        await db.SaveChangesAsync();
    }

    /// <summary>Reserves the lines for a confirmed sale (04 §11.3): the available quantity must cover them (409 as MoveLines)</summary>
    public async Task Reserve(Guid warehouse, IReadOnlyList<StockLine> lines)
    {
        var shortages = new Dictionary<string, List<string>>();
        foreach (var i in ProductOrder(lines))
        {
            var product = await Product(lines[i].Product);
            if (product is not { Stocked: true })
            {
                continue;
            }
            var balance = await LockBalance(product.Id, warehouse);
            var quantity = lines[i].Quantity ?? 0;
            if (!AllowNegativeStock && Available(balance) < quantity)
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
        await db.SaveChangesAsync();
    }

    /// <summary>Undoes Reserve (the sale was completed, changed or cancelled)</summary>
    public async Task Release(Guid warehouse, IReadOnlyList<StockLine> lines)
    {
        foreach (var i in ProductOrder(lines))
        {
            var product = await Product(lines[i].Product);
            if (product is not { Stocked: true })
            {
                continue;
            }
            var balance = await LockBalance(product.Id, warehouse);
            balance.ReservedQuantity = Math.Max(balance.ReservedQuantity - (lines[i].Quantity ?? 0), 0);
            balance.UpdatedAt = Clock.Now();
        }
        await db.SaveChangesAsync();
    }
}
