using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record QuoteInput(Guid StoreId, Guid PackageId, decimal Quantity, Guid? PriceListId, string? Barcode);

internal sealed partial class CatalogService
{
    /// <summary>Validates pricing constraints before persisting a price.</summary>
    internal async Task PriceRules(Price p, Price? old)
    {
        if (p.StoreId is Guid store)
        {
            if (!await stores.AnyAsync(s => s.Id == store, Ct)) throw Invalid("storeId");
        }
        else if (!allStores) throw Problem(403, "forbidden");
        if (old != null && (old.StoreId != p.StoreId || old.PackageId != p.PackageId || old.PriceListId != p.PriceListId))
            throw Invalid("price");
        await Reference<PriceList>(p.PriceListId, "priceListId");
        await Reference<Package>(p.PackageId, "packageId");
        Number(p.Amount, "amount");
        Number(p.DiscountPercent, "discountPercent", 4);
        Number(p.MinQuantity, "minQuantity", 4);
        if (p.MinQuantity == 0) throw Invalid("minQuantity");
        if ((p.Amount == null) == (p.DiscountPercent == null) || p.DiscountPercent > 100) throw Invalid("amount");
        p.StartsAt = p.StartsAt?.ToUniversalTime();
        p.EndsAt = p.EndsAt?.ToUniversalTime();
        if (p.StartsAt >= p.EndsAt) throw Invalid("endsAt");
        if (await Rows<Price>().AnyAsync(x => x.Id != p.Id && x.PriceListId == p.PriceListId &&
            x.PackageId == p.PackageId && x.StoreId == p.StoreId && x.MinQuantity == p.MinQuantity &&
            (p.EndsAt == null || x.StartsAt == null || x.StartsAt < p.EndsAt) &&
            (p.StartsAt == null || x.EndsAt == null || p.StartsAt < x.EndsAt), Ct))
            throw Problem(409, "overlapping_price");
    }

    /// <summary>Resolves the product and packaging for a sales lookup.</summary>
    internal async Task<IResult> Lookup(string? code)
    {
        Require("products.read");
        var key = Text(code, "code", 60).ToUpperInvariant();
        var bar = await Rows<Barcode>().SingleOrDefaultAsync(x => x.Code == key, Ct);
        var packageId = bar?.PackageId;
        var match = await (from package in Rows<Package>()
                           join variant in Rows<Variant>() on package.VariantId equals variant.Id
                           join product in Rows<Product>() on variant.ProductId equals product.Id
                           where variant.Active && product.Active && package.Sale &&
                               (packageId == null ? variant.Sku == key && package.IsBase : package.Id == packageId)
                           select new { product, variant, package }).SingleOrDefaultAsync(Ct) ?? throw Missing();
        Number(decimal.Round(match.variant.SalePrice * match.package.Factor, 2), "salePrice");
        var result = CatalogWire.Render(match.product, Costs);
        await ProjectCosts([result], match.variant.Id);
        result["variantId"] = match.variant.Id;
        result["packageId"] = match.package.Id;
        result["sku"] = match.variant.Sku;
        result["factor"] = CatalogWire.Render(match.package, false)["factor"]!.DeepClone();
        result["salePrice"] = Money(match.variant.SalePrice * match.package.Factor);
        result["unitId"] = match.package.UnitId;
        if (bar != null || !match.variant.IsDefault) result["barcode"] = bar?.Code;
        if (!match.variant.IsDefault || !match.package.IsBase)
            result["promoPrice"] = result["promoStartsAt"] = result["promoEndsAt"] = null;
        return Results.Ok(result);
    }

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
