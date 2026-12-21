using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record QuoteInput(Guid StoreId, Guid PackageId, decimal Quantity, Guid? PriceListId, string? Barcode);

internal sealed partial class CatalogService
{
    /// <summary>Validates pricing constraints before persisting a price.</summary>
    private async Task PriceRules(Price p, Price? old)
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

    /// <summary>Rounds to cents using midpoint-to-even and formats the wire value.</summary>
    private static string Money(decimal value) => decimal.Round(value, 2, MidpointRounding.ToEven)
        .ToString("F2", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Calculates the applicable price for the requested sales context.</summary>
    internal async Task<IResult> Quote(QuoteInput input)
    {
        Require("products.read");
        return Results.Ok(CatalogWire.Render(await SaleSnapshot(input), false));
    }

    /// <summary>Captures the product and package values needed to reproduce a sale.</summary>
    private async Task<LineSnapshot> SaleSnapshot(QuoteInput input)
    {
        if (!await stores.AnyAsync(s => s.Id == input.StoreId, Ct)) throw Missing();
        Number(input.Quantity, "quantity", 4);
        if (input.Quantity <= 0) throw Invalid("quantity");
        var pack = await Find<Package>(input.PackageId);
        var variant = await Find<Variant>(pack.VariantId);
        var product = await Find<Product>(variant.ProductId);
        if (!pack.Sale || !variant.Active || !product.Active) throw Problem(409, "inactive");
        var unit = await Find<Unit>(pack.UnitId);
        var baseUnit = await Find<Unit>(product.UnitId);
        var units = pack.Factor * input.Quantity;
        Number(units, "baseQuantity", 4);
        if (decimal.Round(input.Quantity, unit.Decimals) != input.Quantity ||
            decimal.Round(units, product.AllowFraction ? baseUnit.Decimals : 0) != units) throw Invalid("quantity");
        var now = DateTime.UtcNow;
        Price? rule = null;
        if (input.PriceListId is Guid listId)
        {
            if (!(await Find<PriceList>(listId)).Active) throw Invalid("priceListId");
            rule = await Rows<Price>().Where(x => x.PriceListId == listId && x.PackageId == pack.Id &&
                (x.StoreId == null || x.StoreId == input.StoreId) && x.MinQuantity <= input.Quantity &&
                (x.StartsAt == null || x.StartsAt <= now) && (x.EndsAt == null || x.EndsAt > now))
                .OrderByDescending(x => x.StoreId != null).ThenByDescending(x => x.MinQuantity)
                .FirstOrDefaultAsync(Ct);
        }
        var amount = rule?.Amount ?? variant.SalePrice * pack.Factor * (1 - (rule?.DiscountPercent ?? 0m) / 100m);
        if (variant.IsDefault && pack.IsBase && product.PromoPrice is decimal promo && promo < amount &&
            !(product.PromoStartsAt > now) && !(product.PromoEndsAt <= now))
        {
            amount = promo;
            rule = null;
        }
        amount = decimal.Round(amount, 2, MidpointRounding.ToEven);
        Number(amount, "unitPrice");
        var barcode = await Rows<Barcode>().Where(x => x.PackageId == pack.Id &&
            (input.Barcode == null || x.Code == input.Barcode)).OrderByDescending(x => x.Primary).ThenBy(x => x.Id)
            .Select(x => x.Code).FirstOrDefaultAsync(Ct);
        if (input.Barcode != null && barcode == null) throw Invalid("barcode");
        var snapshot = new LineSnapshot(product.Id, variant.Id, pack.Id, input.StoreId,
            product.Name, variant.Sku, barcode, unit.Code, pack.Factor, input.Quantity,
            units, amount, decimal.Round(amount * input.Quantity, 2), rule?.Id, now);
        return snapshot;
    }
}
