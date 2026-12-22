using Decisao.Domain.Inventory;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class InventoryService
{
    /// <summary>Projects lot identification, expiry and quantity information.</summary>
    internal static object BatchView(Batch b) => new { b.LotId, b.Code, b.BatchCode, quantity = Qty(b.Quantity), b.ExpirationDate, b.ManufacturingDate };

    /// <summary>Assigns stock effects to lots or serials for the requested operation.</summary>
    internal async Task<Batch[]> Allocate(Position p, decimal delta, Batch[] input, string action, string reason)
    {
        var kind = p.Product.Tracking;
        if (kind == "none")
        {
            if (input.Length > 0) throw Invalid("lots");
            return [];
        }
        var serial = kind == "serial";
        var incoming = action == "move" && delta > 0;
        var release = action == "release";
        var amount = Math.Abs(delta);
        var today = Today;
        var warehouse = p.Warehouse.Id;
        var variant = p.Variant.Id;
        var automatic = input.Length == 0 && !incoming && !serial && !release;
        if (automatic)
        {
            var picks = new List<Batch>();
            var left = amount;
            var candidates = await (from b in Stock<LotBalance>()
                                    join l in Stock<Lot>() on b.LotId equals l.Id
                                    where b.WarehouseId == warehouse && l.VariantId == variant &&
                                        (l.ExpirationDate == null || l.ExpirationDate >= today)
                                    // Consume dated lots first. Creation time and ID make the allocation stable when expiry dates tie.
                                    orderby l.ExpirationDate == null, l.ExpirationDate, l.CreatedAt, l.Id
                                    select new { b, l }).ToListAsync(Ct);
            foreach (var entry in candidates)
            {
                var take = Math.Min(left, entry.b.Quantity - entry.b.Reserved);
                if (take <= 0) continue;
                picks.Add(new Batch(entry.l.Code, take));
                left -= take;
                if (left == 0) break;
            }
            if (left > 0) throw Conflict("insufficient_lot_stock");
            input = picks.ToArray();
        }
        if (input.Length == 0 || input.Length > 1000 || input.Any(x => x == null)) throw Invalid("lots");
        // FEFO already tracked the selected rows. For explicit picks fetch all codes and
        // balances together, including other warehouses when checking serial uniqueness.
        var codes = input.Select(x => x.Code?.Trim().ToUpperInvariant()).ToHashSet();
        if (!automatic)
        {
            var requested = codes.ToArray();
            await Stock<Lot>().Where(x => x.VariantId == variant && requested.Contains(x.Code)).LoadAsync(Ct);
        }
        var lots = db.Set<Lot>().Local.Where(x => x.VariantId == variant && codes.Contains(x.Code))
            .ToDictionary(x => x.Code);
        var ids = lots.Values.Select(x => x.Id).ToHashSet();
        if (!automatic && ids.Count > 0)
        {
            var keys = ids.ToArray();
            await Stock<LotBalance>().Where(x => keys.Contains(x.LotId) &&
                (incoming && serial || x.WarehouseId == warehouse)).LoadAsync(Ct);
        }
        var tracked = db.Set<LotBalance>().Local.Where(x => ids.Contains(x.LotId)).ToArray();
        var balances = tracked.Where(x => x.WarehouseId == warehouse).ToDictionary(x => x.LotId);
        var occupied = tracked.Where(x => x.Quantity > 0).Select(x => x.LotId).ToHashSet();
        var result = new List<Batch>();
        var used = new HashSet<string>();
        foreach (var pick in input)
        {
            var code = Text(pick.Code, "lots.code", 100).ToUpperInvariant();
            var batchCode = pick.BatchCode == null ? null : Text(pick.BatchCode,"lots.batchCode",100).ToUpperInvariant();
            if (!serial && batchCode != null) throw Invalid("lots.batchCode");
            if (!used.Add(code) || serial && pick.Quantity != 1 || pick.ExpirationDate < pick.ManufacturingDate)
                throw Invalid("lots");
            CheckQuantity(p, pick.Quantity);
            var lot = lots.GetValueOrDefault(code);
            if (lot == null)
            {
                if (!incoming) throw Conflict("lot_not_found");
                lot = Record(new Lot { VariantId = variant, Code = code, Kind = kind, BatchCode = batchCode,
                    ExpirationDate = pick.ExpirationDate, ManufacturingDate = pick.ManufacturingDate });
            }
            else if (incoming && serial && reason is not ("transfer_in" or "reversal"))
                throw Conflict("duplicate_serial");
            if (batchCode != null && batchCode != lot.BatchCode || pick.LotId != null && pick.LotId != lot.Id ||
                pick.ExpirationDate != null && pick.ExpirationDate != lot.ExpirationDate ||
                pick.ManufacturingDate != null && pick.ManufacturingDate != lot.ManufacturingDate)
                throw Conflict("lot_mismatch");
            if (!release && lot.ExpirationDate < today && reason is not ("loss" or "reversal" or "transfer_in"))
                throw Conflict("expired_lot");
            if (incoming && serial && occupied.Contains(lot.Id)) throw Conflict("duplicate_serial");
            var balance = balances.GetValueOrDefault(lot.Id)
                ?? Record(new LotBalance { WarehouseId = warehouse, LotId = lot.Id });
            if (release) balance.Reserved -= pick.Quantity;
            else if (action == "hold") balance.Reserved += pick.Quantity;
            else balance.Quantity += incoming ? pick.Quantity : -pick.Quantity;
            if (balance.Quantity < balance.Reserved || balance.Reserved < 0) throw Conflict("insufficient_lot_stock");
            result.Add(new Batch(code, pick.Quantity, lot.ExpirationDate, lot.ManufacturingDate, lot.Id, lot.BatchCode));
        }
        if (result.Sum(x => x.Quantity) != amount) throw Invalid("lots.quantity");
        return result.ToArray();
    }

    /// <summary>Lists tracked stock within the caller's warehouse scope.</summary>
    internal async Task<IResult> Lots(Guid? id = null, bool trace = false)
    {
        Require("stock.read");
        var warehouse = Filter("warehouseId");
        var store = Filter("storeId");
        var product = Filter("productId");
        var batch = Query("batchCode")?.Trim().ToUpperInvariant();
        var code = Query("code")?.ToUpperInvariant();
        DateOnly? cutoff = null;
        if (Query("expiresBefore") is string raw)
        {
            if (!DateOnly.TryParseExact(raw,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None,out var limit)) throw Invalid("expiresBefore");
            cutoff = limit;
        }
        var inStock = Query("inStock") == "true";
        var today = Today;
        var horizon = today.AddDays(30);
        var query = from b in Stock<LotBalance>()
                    join l in Stock<Lot>() on b.LotId equals l.Id
                    join w in Sites() on b.WarehouseId equals w.Id
                    join s in stores on w.StoreId equals s.Id
                    join v in Rows<Variant>() on l.VariantId equals v.Id
                    join p in Rows<Product>() on v.ProductId equals p.Id
                    where (id == null || l.Id == id) && (warehouse == null || w.Id == warehouse) &&
                        (store == null || w.StoreId == store) && (product == null || p.Id == product) &&
                        (cutoff == null || l.ExpirationDate <= cutoff) && (!inStock || b.Quantity > 0) &&
                        (batch == null || l.BatchCode == batch) && (code == null || l.Code == code)
                    orderby l.Code, l.Id
                    select new { l, b, w, s, v, p };
        if (id == null)
        {
            var page = await QueryPageAsync(query.Select(x => new { x.l.Code, x.l.Id }).Distinct()
                .OrderBy(x => x.Code).ThenBy(x => x.Id));
            var ids = page.Select(x => x.Id).ToArray();
            query = query.Where(x => ids.Contains(x.l.Id));
        }
        var rows = await query.AsNoTracking().ToListAsync(Ct);
        var list = rows.GroupBy(x => x.l.Id).Select(g =>
        {
            var x = g.First();
            return new { x.l.Id, productId = x.p.Id, x.l.VariantId, x.v.Sku, x.p.Name, x.l.Kind, x.l.Code, x.l.BatchCode,
                x.l.ExpirationDate, x.l.ManufacturingDate, expired = x.l.ExpirationDate < today,
                expiringSoon = x.l.ExpirationDate >= today && x.l.ExpirationDate <= horizon && g.Any(y => y.b.Quantity > 0), x.l.CreatedAt,
                quantity = Qty(g.Sum(y => y.b.Quantity)), x.p.Location,
                balances = g.Select(y => new { y.b.WarehouseId, warehouseCode = y.w.Code, warehouseName = y.w.Name,
                    y.w.StoreId, storeName = y.s.Name, quantity = Qty(y.b.Quantity) }) };
        }).ToArray();
        if (id == null) return Results.Ok(list);
        var lot = list.SingleOrDefault() ?? throw Missing();
        if (!trace) return Results.Ok(lot);
        var filter = Serialize(new[] { new { LotId = lot.Id } });
        var history = await VisibleMovements().AsNoTracking().Where(x => x.VariantId == lot.VariantId &&
            EF.Functions.JsonContains(x.Lots, filter))
            .OrderByDescending(x => x.OccurredAt).ToListAsync(Ct);
        var events = from m in history
                     from part in Parse<Batch>(m.Lots) where part.LotId == id
                     select new { movementId = m.Id, m.OccurredAt, direction = m.Delta > 0 ? "in" : "out", m.Reason,
                         quantity = Qty(part.Quantity), m.WarehouseId, m.WarehouseCode, m.StoreId, m.SourceType,
                         m.SourceId, m.ReversalOf, m.Notes, m.CreatedBy };
        return Results.Ok(new { lot, events });
    }
}
