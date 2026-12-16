using System.Globalization;
using Decisao.Api.Common;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Finance;

namespace Decisao.Api.Features.Stock;

/// <summary>What a line of MoveLines does to the lots: the movement and its lots; Index is the line in the errors</summary>
public sealed record LotWork(int Index, StockProduct Product, Guid Movement, IReadOnlyList<LotQty> Lots);

/// <summary>The lots of the stock (04 §6.3)</summary>
public sealed partial class StockService
{
    /// <summary>
    /// Reads, checks and normalizes the lots of the items of a document (each kept as jsonb):
    /// 422 for lots of a product without tracking, of a serial that is not one unit, or that do
    /// not add to the quantity of the item. Lots may still be missing while the document is a
    /// draft: required says whether they must be there now. skip leaves an item unchecked (but normalized).
    /// </summary>
    public async Task CheckItemLots<T>(IReadOnlyList<T> items, Func<T, Guid> product, Func<T, decimal> quantity,
        Func<T, string> lots, Action<T, string> set, bool required, string child = "items", Func<T, bool>? skip = null)
    {
        var products = await Products(items.Select(product));
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var path = $"{child}[{i}].lots";
            var read = Lots.Of(Lots.Inputs(lots(item)), path);
            set(item, Lots.Json(read));
            if (skip?.Invoke(item) == true || !products.TryGetValue(product(item), out var p))
            {
                continue;
            }
            Lots.Check(p, quantity(item), read, required, path);
        }
    }

    /// <summary>
    /// Moves the lots of the lines made by MoveLines: the lots created on their first entry (the
    /// dates of an entry fill the ones the lot does not have yet), their balances in the warehouse
    /// created and locked in lot order, an exit checked against the balance of each lot, a serial
    /// number that enters checked against being in stock somewhere already, and the lots of each
    /// movement kept
    /// </summary>
    private async Task MoveLots(Guid warehouse, string direction, List<LotWork> work, bool allowNegative)
    {
        if (work.Count == 0)
        {
            return;
        }
        var sql = db.Sql;
        var products = work.Select(w => w.Product.Id).Distinct().ToArray();
        var codes = work.SelectMany(w => w.Lots.Select(l => l.Code)).Distinct().ToArray();
        var found = (await sql.List<StockLot>($"t.product_id = any({products}) and t.code = any({codes})"))
            .ToDictionary(l => (l.ProductId, l.Code));
        var stored = found.Values.ToDictionary(l => l.Id, l => sql.Copy(l));
        var created = new List<StockLot>();
        var now = Clock.Now();
        foreach (var w in work)
        {
            for (var i = 0; i < w.Lots.Count; i++)
            {
                var l = w.Lots[i];
                var path = $"items[{w.Index}].lots[{i}]";
                if (!found.TryGetValue((w.Product.Id, l.Code), out var lot))
                {
                    // Created by an entry (or by an exit that may go below zero)
                    if (direction == Out && !allowNegative)
                    {
                        throw Problem.Invalid(path + ".code", $"{w.Product.Sku}: {Lots.One(w.Product.Tracking)} {l.Code} não existe.").ToException();
                    }
                    lot = new StockLot
                    {
                        Id = Ids.New(), ProductId = w.Product.Id, Kind = w.Product.Tracking, Code = l.Code, ExpirationDate = l.Expiration,
                        ManufacturingDate = l.Manufacturing, CreatedAt = now, CreatedBy = db.Tenant.ActorId, UpdatedAt = now,
                    };
                    found[(w.Product.Id, l.Code)] = lot;
                    created.Add(lot);
                    continue;
                }
                if (direction != In || (l.Expiration is null && l.Manufacturing is null))
                {
                    continue;
                }
                if (l.Expiration is { } given && lot.ExpirationDate is { } kept && kept != given)
                {
                    throw Problem.Invalid(path + ".expirationDate", $"O lote {l.Code} já tem a validade {kept.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)}.").ToException();
                }
                lot.ExpirationDate ??= l.Expiration;
                lot.ManufacturingDate ??= l.Manufacturing;
                lot.UpdatedAt = now;
            }
        }
        await sql.InsertMany(created);
        await sql.UpdateMany(stored.Values.Select(s => found[(s.ProductId, s.Code)]).Where(l => !Infrastructure.Persistence.Table<StockLot>.Map.Same(l, stored[l.Id])).ToList());
        var balances = await LockLotBalances(warehouse, work.SelectMany(w => w.Lots.Select(l => found[(w.Product.Id, l.Code)])));
        // A serial number that enters is nowhere else: the sum of its balances, those of the other
        // warehouses too (this one is locked above)
        var inStock = new HashSet<Guid>();
        if (direction == In)
        {
            var serials = work.Where(w => w.Product.Tracking == Tracking.Serial)
                .SelectMany(w => w.Lots.Select(l => found[(w.Product.Id, l.Code)].Id)).Distinct().ToList();
            if (serials.Count > 0)
            {
                inStock = (await sql.Rows($"""
                    select lot_id from stock_lot_balance where tenant_id = {sql.TenantId} and lot_id = any({serials.ToArray()})
                    group by lot_id having sum(quantity) > 0
                    """, r => r.GetGuid(0))).ToHashSet();
            }
        }
        var shortages = new Dictionary<string, List<string>>();
        var moved = new List<StockMovementLot>();
        foreach (var w in work)
        {
            for (var i = 0; i < w.Lots.Count; i++)
            {
                var l = w.Lots[i];
                var lot = found[(w.Product.Id, l.Code)];
                var balance = balances[lot.Id];
                var path = $"items[{w.Index}].lots[{i}]";
                if (direction == In)
                {
                    if (w.Product.Tracking == Tracking.Serial && (inStock.Contains(lot.Id) || balance.Quantity > 0))
                    {
                        throw Problem.Invalid(path + ".code", $"{w.Product.Sku}: o número de série {l.Code} já está no estoque.").ToException();
                    }
                    balance.Quantity += l.Quantity;
                }
                else
                {
                    if (!allowNegative && balance.Quantity < l.Quantity)
                    {
                        shortages[path] = [$"{w.Product.Sku}, {Lots.One(w.Product.Tracking)} {l.Code}: disponível "
                            + $"{Ledger.Plain(balance.Quantity)}, necessário {Ledger.Plain(l.Quantity)}."];
                        continue;
                    }
                    balance.Quantity -= l.Quantity;
                }
                balance.UpdatedAt = now;
                moved.Add(new StockMovementLot { Id = Ids.New(), MovementId = w.Movement, LotId = lot.Id, Quantity = l.Quantity });
            }
        }
        if (shortages.Count > 0)
        {
            throw Insufficient(shortages);
        }
        await sql.UpdateMany(balances.Values.ToList());
        await sql.InsertMany(moved);
    }

    /// <summary>The balances of the lots in the warehouse, by lot: created when missing, then locked in lot order</summary>
    private async Task<Dictionary<Guid, StockLotBalance>> LockLotBalances(Guid warehouse, IEnumerable<StockLot> lots)
    {
        var tenant = db.CurrentTenantId;
        var distinct = lots.DistinctBy(l => l.Id).OrderBy(l => l.Id.ToString(), StringComparer.Ordinal).ToList();
        var ids = distinct.Select(l => l.Id).ToArray();
        var products = distinct.Select(l => l.ProductId).ToArray();
        var fresh = distinct.Select(_ => Ids.New()).ToArray();
        await db.Sql.Execute($"""
            insert into stock_lot_balance (tenant_id, id, lot_id, product_id, warehouse_id, quantity, updated_at)
            select {tenant}, n.id, n.lot_id, n.product_id, {warehouse}, 0, now()
            from unnest({fresh}, {ids}, {products}) with ordinality as n(id, lot_id, product_id, position)
            order by n.position
            on conflict (tenant_id, lot_id, warehouse_id) do nothing
            """);
        var rows = await db.Sql.List<StockLotBalance>(db.Sql.From<StockLotBalance>($"t.warehouse_id = {warehouse} and t.lot_id = any({ids})")
            .Push(" order by t.lot_id for update"));
        return rows.ToDictionary(b => b.LotId);
    }

    /// <summary>The lots each of these movements moved, by movement (to undo them with the same lots)</summary>
    public async Task<Dictionary<Guid, List<LotQty>>> MovementLots(IReadOnlyCollection<Guid> movements)
    {
        if (movements.Count == 0)
        {
            return [];
        }
        var rows = await db.Sql.Rows($"""
            select ml.movement_id, l.code, ml.quantity from stock_movement_lot ml
            join stock_lot l on l.tenant_id = ml.tenant_id and l.id = ml.lot_id
            where ml.tenant_id = {db.CurrentTenantId} and ml.movement_id = any({movements.ToArray()})
            order by ml.movement_id, l.code
            """, r => (MovementId: r.GetGuid(0), Code: r.GetString(1), Quantity: r.GetDecimal(2)));
        return rows.GroupBy(r => r.MovementId).ToDictionary(g => g.Key, g => g.Select(r => new LotQty(r.Code, r.Quantity)).ToList());
    }
}
