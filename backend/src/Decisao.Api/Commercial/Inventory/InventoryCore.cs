using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Inventory;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class InventoryService(CommercialContext context) : CommercialService(context)
{
    /// <summary>Tracks a new inventory row with the current scope.</summary>
    private T Record<T>(T row) where T : StockRow
    {
        row.TenantId = Tenant;
        row.CompanyId = Company;
        db.Add(row);
        return row;
    }
    /// <summary>Limits warehouses to non-archived sites in accessible stores.</summary>
    internal IQueryable<Warehouse> Sites() => db.Warehouses.Where(w => !w.Archived && stores.Any(s => s.Id == w.StoreId));
    /// <summary>Resolves the receiving warehouse within the permitted store.</summary>
    internal async Task<Warehouse> DefaultWarehouse(Guid? store)
    {
        var sites = await Sites().Where(x => x.IsDefault && x.Active && (store == null || x.StoreId == store))
            .Take(2).ToArrayAsync(Ct);
        return sites.Length == 1 ? sites[0] : throw Invalid("warehouseId");
    }

    /// <summary>Resolves a warehouse and optionally requires it to be active.</summary>
    internal async Task<Warehouse> SiteFor(Guid id, bool active = true)
    {
        var w = await Sites().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        if (active && !w.Active) throw Problem(409, "warehouse_inactive");
        return w;
    }
    /// <summary>Distinguishes an identical retry from a changed command using the same ID.</summary>
    private static string Fingerprint(Command cmd) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(cmd)));
    /// <summary>Enforces the item count bounds before processing a command.</summary>
    private static Item[] Items(Command cmd) => cmd.Items is { Length: > 0 and <= 500 } items &&
        items.All(x => x != null) ? items : throw Invalid("items");

    /// <summary>Resolves an earlier operation without repeating its stock effects.</summary>
    private async Task<StockDocument?> Replay(string kind, Command cmd)
    {
        if (cmd.Id is not Guid id) return null;
        if (!Ids.IsV7(id)) throw Invalid("id");
        var doc = await Stock<StockDocument>().SingleOrDefaultAsync(x => x.Id == id, Ct);
        if (doc == null) return null;
        // A command ID identifies one immutable request by one actor. Do not replay another operator’s result.
        if (doc.ActorId != db.Scope.ActorId || doc.Fingerprint != Fingerprint(cmd) ||
            doc.Kind != kind && !(kind == "manual" && doc.Kind == "review")) throw Conflict("operation_conflict");
        await SiteFor(doc.WarehouseId, false);
        if (doc.DestinationId.HasValue) await SiteFor(doc.DestinationId.Value, false);
        return doc;
    }
    /// <summary>Constructs the stock document that owns the movements.</summary>
    private async Task<StockDocument> NewDoc(string kind, Command input, Guid warehouse, string status)
    {
        var number = await Stock<StockDocument>().Where(x => x.Kind == kind).MaxAsync(x => (long?)x.Number, Ct) ?? 0;
        return Record(new StockDocument { Id = input.Id ?? Ids.New(), ActorId = db.Scope.ActorId, Kind = kind,
            Fingerprint = Fingerprint(input), Number = number + 1, WarehouseId = warehouse, Status = status,
            Reference = input.Reference, Notes = input.Notes });
    }

    internal sealed record Position(Product Product, Variant Variant, Warehouse Warehouse, StockBalance Balance, StockCost Cost, int Scale);
    /// <summary>Resolves the product, variant and warehouse balance together.</summary>
    internal async Task<Position> PositionFor(Warehouse w, Guid productId, Guid? variantId)
        => (await Positions(w, [(productId, variantId)]))(productId, variantId);

    internal delegate Position ResolvePosition(Guid productId, Guid? variantId);

    /// <summary>Keep a single tracked balance and cost for repeated movements in this operation.</summary>
    internal async Task<ResolvePosition> Positions(Warehouse w, IEnumerable<(Guid Product, Guid? Variant)> keys)
    {
        var requested = keys.Distinct().ToArray();
        var products = await LoadRows<Product>(requested.Select(x => x.Product));
        var fractional = products.Values.Where(x => x.AllowFraction).Select(x => x.UnitId).Distinct().ToArray();
        Dictionary<Guid, Unit> units = fractional.Length == 0 ? [] : await LoadRows<Unit>(fractional);
        var defaults = requested.Where(x => x.Variant == null).Select(x => x.Product).ToArray();
        var ids = requested.Select(x => x.Variant).OfType<Guid>().ToArray();
        var variants = await Rows<Variant>().Where(x => ids.Contains(x.Id) ||
            (x.IsDefault && defaults.Contains(x.ProductId))).ToDictionaryAsync(x => x.Id, Ct);
        var byProduct = variants.Values.Where(x => x.IsDefault).ToDictionary(x => x.ProductId);
        var variantIds = variants.Keys.ToArray();
        await Stock<StockBalance>().Where(x => x.WarehouseId == w.Id && variantIds.Contains(x.VariantId)).LoadAsync(Ct);
        await Stock<StockCost>().Where(x => x.StoreId == w.StoreId && variantIds.Contains(x.VariantId)).LoadAsync(Ct);
        // Include positions created by a previous step of this transaction, before SaveChanges.
        var balances = db.Set<StockBalance>().Local.Where(x => x.WarehouseId == w.Id).ToDictionary(x => x.VariantId);
        var costs = db.Set<StockCost>().Local.Where(x => x.StoreId == w.StoreId).ToDictionary(x => x.VariantId);
        return (productId, variantId) =>
        {
            var product = products.GetValueOrDefault(productId) ?? throw Missing();
            if (!product.ControlsStock || product.Kind != "product") throw Invalid("productId");
            var v = variantId is Guid id ? variants.GetValueOrDefault(id) : byProduct.GetValueOrDefault(productId);
            if (v == null || v.ProductId != productId) throw Invalid("variantId");
            if (!balances.TryGetValue(v.Id, out var balance))
                balances[v.Id] = balance = Record(new StockBalance
                    { VariantId = v.Id, ProductId = productId, StoreId = w.StoreId, WarehouseId = w.Id });
            if (!costs.TryGetValue(v.Id, out var cost))
                costs[v.Id] = cost = Record(new StockCost { VariantId = v.Id, StoreId = w.StoreId });
            var scale = product.AllowFraction ? (units.GetValueOrDefault(product.UnitId) ?? throw Missing()).Decimals : 0;
            return new Position(product, v, w, balance, cost, scale);
        };
    }

    /// <summary>Converts the entered quantity into inventory units.</summary>
    private async Task<decimal> Units(Position p, Item item)
    {
        var qty = item.Quantity ?? throw Invalid("quantity");
        Number(qty, "quantity", 4);
        if (item.PackageId is Guid id)
        {
            var package = await Find<Package>(id);
            if (package.VariantId != p.Variant.Id || decimal.Round(qty, (await Find<Unit>(package.UnitId)).Decimals) != qty)
                throw Invalid("packageId");
            qty *= package.Factor;
        }
        CheckQuantity(p, qty);
        return qty;
    }

    /// <summary>Checks the quantity against product precision and fraction rules.</summary>
    private static void CheckQuantity(Position p, decimal qty)
    {
        Number(qty, "quantity", 4);
        if (qty <= 0 || decimal.Round(qty, p.Scale) != qty) throw Invalid("quantity");
    }

    /// <summary>Applies the movement to the position and records its stock history.</summary>
    internal async Task<Movement> Move(Position p, decimal delta, decimal? inputCost, string reason,
        Guid source, string type, Batch[] lots, string? notes = null, Guid? reversal = null, bool internalTransfer = false)
    {
        CheckQuantity(p, Math.Abs(delta));
        await EnsureUnlocked(p, source);
        var newBalance = p.Balance.Quantity + delta;
        if (newBalance >= 100000000000000m) throw Invalid("quantity");
        if (p.Balance.Available + delta < 0) throw Conflict("insufficient_stock");
        var cost = delta > 0 || reversal.HasValue ? inputCost ?? p.Cost.Average : p.Cost.Average;
        Number(cost, "unitCost", 4);
        var applied = await Allocate(p, delta, lots, "move", reason);
        if (!internalTransfer)
        {
            var before = p.Cost.Average;
            try { p.Cost.Apply(delta, cost, reversal.HasValue && delta < 0); }
            catch (InvalidOperationException) { throw Conflict("cost_reconciliation_required"); }
            Number(p.Cost.Quantity, "quantity", 4);
            Number(p.Cost.Average, "unitCost", 4);
            if (p.Cost.Average != before)
            {
                var others = await Stock<StockBalance>().Where(x => x.VariantId == p.Variant.Id &&
                    x.StoreId == p.Warehouse.StoreId && x.WarehouseId != p.Warehouse.Id).ToListAsync(Ct);
                foreach (var other in others) db.Entry(other).Property(x => x.Quantity).IsModified = true;
            }
        }
        p.Balance.Quantity += delta;
        p.Balance.LastMovementAt = UtcNow;
        return Record(new Movement { ProductId = p.Product.Id, VariantId = p.Variant.Id, StoreId = p.Warehouse.StoreId,
            WarehouseId = p.Warehouse.Id, WarehouseCode = p.Warehouse.Code, Name = p.Product.Name,
            Sku = p.Variant.Sku, Delta = delta, UnitCost = cost, AverageCostAfter = p.Cost.Average,
            BalanceAfter = p.Balance.Quantity, SourceId = source, SourceType = type, Reason = reason,
            ReversalOf = reversal, CreatedBy = db.Scope.ActorId, Notes = notes, Lots = Serialize(applied) });
    }

    /// <summary>Projects a movement with the quantities needed to reconcile the balance.</summary>
    private object MovementView(Movement m) => new { m.Id, m.ProductId, m.VariantId, m.StoreId, m.Sku, m.Name,
        m.WarehouseId, m.WarehouseCode, direction = m.Delta > 0 ? "in" : "out", m.Reason, quantity = Qty(Math.Abs(m.Delta)),
        unitCost = Costs ? Qty(m.UnitCost) : null, totalCost = Costs ? Money(Math.Abs(m.Delta) * m.UnitCost) : null,
        balanceAfter = Qty(m.BalanceAfter), averageCostAfter = Costs ? Qty(m.AverageCostAfter) : null,
        m.SourceType, m.SourceId, m.ReversalOf, m.Notes, m.OccurredAt, m.CreatedBy,
        lots = Parse<Batch>(m.Lots).Select(BatchView) };

    /// <summary>Coordinates a manual stock adjustment with replay protection.</summary>
    internal async Task<IResult> Adjust(Command cmd)
    {
        Require("stock.adjust");
        await Lock();
        if (cmd.Offline && Items(cmd).Any(x => x.NewQuantity != null)) throw Invalid("newQuantity");
        if (cmd.Offline && cmd.Id == null) throw Invalid("id");
        var site = await SiteFor(cmd.WarehouseId);
        if (await Replay("manual", cmd) is { } old)
        {
            if (old.Kind == "review" && old.Status != "resolved") return Results.Json(DocumentView(old), statusCode: 202);
            var previous = await Stock<Movement>().Where(x => x.SourceId == old.Id).OrderBy(x => x.Id).ToListAsync(Ct);
            return Results.Ok(new { old.Id, movements = previous.Select(MovementView) });
        }
        try
        {
            await Expire(site);
            var doc = await NewDoc("manual", cmd, site.Id, "completed");
            var movements = await AdjustLines(cmd, doc, site);
            doc.CompletedAt = UtcNow;
            return Results.Json(new { doc.Id, movements = movements.Select(MovementView) }, statusCode: 201);
        }
        catch (CatalogError error) when (cmd.Offline && error.Result is IStatusCodeHttpResult { StatusCode: 409 })
        {
            // Nothing was flushed. Discard the entire attempted batch, keeping the request for reconciliation.
            db.ChangeTracker.Clear();
            var review = await NewDoc("review", cmd, site.Id, "pending");
            review.Lines = Serialize(cmd);
            return Results.Json(DocumentView(review), statusCode: 202);
        }
    }

    /// <summary>Applies adjustment lines to the selected warehouse.</summary>
    private async Task<List<Movement>> AdjustLines(Command cmd, StockDocument doc, Warehouse w)
    {
        if (cmd.Reason is not ("initial" or "adjustment" or "loss" or "internal_use")) throw Invalid("reason");
        var result = new List<Movement>();
        var items = Items(cmd);
        var position = await Positions(w, items.Select(x => (x.ProductId, x.VariantId)));
        foreach (var item in items)
        {
            var p = position(item.ProductId, item.VariantId);
            var direction = cmd.Reason switch { "initial" => "in", "adjustment" => item.Direction, _ => "out" };
            if (item.Direction != null && item.Direction != direction) throw Invalid("direction");
            decimal delta;
            if (item.NewQuantity is decimal target)
            {
                Number(target, "newQuantity", 4);
                if (item.Quantity != null || item.PackageId != null) throw Invalid("quantity");
                delta = target - p.Balance.Quantity;
                if (delta == 0) continue;
                if (direction != null && direction != (delta > 0 ? "in" : "out")) throw Invalid("direction");
            }
            else
            {
                if (direction is not ("in" or "out")) throw Invalid("direction");
                delta = (direction == "in" ? 1 : -1) * await Units(p, item);
            }
            if (item.UnitCost.HasValue && !Costs) throw Problem(403, "forbidden");
            var cost = item.UnitCost ?? (p.Cost.Quantity == 0 && p.Cost.Average == 0 ? p.Product.CostPrice : null);
            result.Add(await Move(p, delta, cost, cmd.Reason, doc.Id, "manual", item.Lots ?? [], item.Notes));
        }
        return result;
    }

    /// <summary>Compensates a posted movement without deleting the original history.</summary>
    internal async Task<IResult> Reverse(Guid id)
    {
        Require("stock.adjust");
        await Lock();
        var original = await Stock<Movement>().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
        var w = await SiteFor(original.WarehouseId);
        if (original.SourceType != "manual" || original.ReversalOf != null) throw Conflict("cannot_reverse");
        if (await Stock<Movement>().AnyAsync(x => x.ReversalOf == id, Ct)) throw Conflict("already_reversed");
        await Expire(w);
        var p = await PositionFor(w, original.ProductId, original.VariantId);
        var reverse = await Move(p, -original.Delta, original.UnitCost, "reversal", Ids.New(), "manual",
            Parse<Batch>(original.Lots), reversal: original.Id);
        return Results.Ok(MovementView(reverse));
    }
}
