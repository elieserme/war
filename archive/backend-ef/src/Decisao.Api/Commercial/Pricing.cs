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
}
