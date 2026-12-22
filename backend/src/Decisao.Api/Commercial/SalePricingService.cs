using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed class SalePricingService(CommercialContext context) : CommercialService(context)
{
    /// <summary>Calculates the applicable price for the requested sales context.</summary>
    internal async Task<IResult> Quote(QuoteInput input)
    {
        Require("products.read");
        var item = new SaleItem(Guid.Empty, input.Quantity, PackageId: input.PackageId);
        var price = await PreparePricing(input.StoreId, [item], input.PriceListId, input.Barcode);
        return Results.Ok(CatalogWire.Render(price(item).Snapshot, false));
    }

    internal delegate (LineSnapshot Snapshot, Product Product) PriceItem(SaleItem item);

    /// <summary>Loads one scoped catalog snapshot and validates lines in submission order.</summary>
    internal async Task<PriceItem> PreparePricing(Guid storeId, SaleItem[] items, Guid? listId, string? barcodeCode = null)
    {
        if (!await stores.AnyAsync(s => s.Id == storeId, Ct)) throw Missing();
        var now = DateTime.UtcNow;
        var implicitItems = items.Where(x => x.PackageId == null).ToArray();
        var defaults = implicitItems.Where(x => x.VariantId == null).Select(x => x.ProductId).Distinct().ToArray();
        var requested = implicitItems.Select(x => x.VariantId).OfType<Guid>().Distinct().ToArray();
        var bases = new Dictionary<(Guid, Guid?), Guid>();
        if (implicitItems.Length > 0)
        {
            var matches = await (from v in Rows<Variant>() join p in Rows<Package>() on v.Id equals p.VariantId
                where p.IsBase && ((v.IsDefault && defaults.Contains(v.ProductId)) || requested.Contains(v.Id))
                select new { v.ProductId, v.Id, v.IsDefault, PackageId = p.Id }).ToArrayAsync(Ct);
            foreach (var match in matches)
            {
                bases.Add((match.ProductId, match.Id), match.PackageId);
                if (match.IsDefault) bases.Add((match.ProductId, null), match.PackageId);
            }
        }
        Guid? PackageFor(SaleItem item) => item.PackageId ??
            (bases.TryGetValue((item.ProductId, item.VariantId), out var id) ? id : (Guid?)null);

        var ids = items.Select(PackageFor).OfType<Guid>().Distinct().ToArray();
        var packages = await LoadRows<Package>(ids);
        var variants = await LoadRows<Variant>(packages.Values.Select(x => x.VariantId));
        var products = await LoadRows<Product>(variants.Values.Select(x => x.ProductId));
        var unitRows = await LoadRows<Unit>(packages.Values.Select(x => x.UnitId).Concat(products.Values.Select(x => x.UnitId)));
        var barcodes = (await Rows<Barcode>().Where(x => ids.Contains(x.PackageId) &&
            (barcodeCode == null || x.Code == barcodeCode)).OrderByDescending(x => x.Primary).ThenBy(x => x.Id)
            .Select(x => new { x.PackageId, x.Code }).ToArrayAsync(Ct)).ToLookup(x => x.PackageId, x => x.Code);
        var list = listId == null ? null : await Rows<PriceList>().SingleOrDefaultAsync(x => x.Id == listId, Ct);
        Price[] prices = list == null ? [] : await Rows<Price>().Where(x => x.PriceListId == listId &&
            ids.Contains(x.PackageId) && (x.StoreId == null || x.StoreId == storeId) &&
            (x.StartsAt == null || x.StartsAt <= now) && (x.EndsAt == null || x.EndsAt > now))
            .OrderByDescending(x => x.StoreId != null).ThenByDescending(x => x.MinQuantity).ToArrayAsync(Ct);
        var rules = prices.ToLookup(x => x.PackageId);

        return input =>
        {
            Number(input.Quantity, "quantity", 4);
            if (input.Quantity <= 0) throw Invalid("quantity");
            var pack = packages.GetValueOrDefault(PackageFor(input) ?? throw Invalid("productId")) ?? throw Missing();
            var variant = variants.GetValueOrDefault(pack.VariantId) ?? throw Missing();
            var product = products.GetValueOrDefault(variant.ProductId) ?? throw Missing();
            if (!pack.Sale || !variant.Active || !product.Active) throw Problem(409, "inactive");
            var unit = unitRows.GetValueOrDefault(pack.UnitId) ?? throw Missing();
            var baseUnit = unitRows.GetValueOrDefault(product.UnitId) ?? throw Missing();
            var units = pack.Factor * input.Quantity;
            Number(units, "baseQuantity", 4);
            if (decimal.Round(input.Quantity, unit.Decimals) != input.Quantity ||
                decimal.Round(units, product.AllowFraction ? baseUnit.Decimals : 0) != units) throw Invalid("quantity");
            if (listId != null && !(list ?? throw Missing()).Active) throw Invalid("priceListId");
            var rule = rules[pack.Id].FirstOrDefault(x => x.MinQuantity <= input.Quantity);
            var amount = rule?.Amount ?? variant.SalePrice * pack.Factor * (1 - (rule?.DiscountPercent ?? 0m) / 100m);
            if (variant.IsDefault && pack.IsBase && product.PromoPrice is decimal promo && promo < amount &&
                !(product.PromoStartsAt > now) && !(product.PromoEndsAt <= now))
            {
                amount = promo;
                rule = null;
            }
            amount = decimal.Round(amount, 2, MidpointRounding.ToEven);
            Number(amount, "unitPrice");
            var barcode = barcodes[pack.Id].FirstOrDefault();
            if (barcodeCode != null && barcode == null) throw Invalid("barcode");
            var snapshot = new LineSnapshot(product.Id, variant.Id, pack.Id, storeId,
                product.Name, variant.Sku, barcode, unit.Code, pack.Factor, input.Quantity,
                units, amount, decimal.Round(amount * input.Quantity, 2), rule?.Id, now);
            return (snapshot, product);
        };
    }
}
