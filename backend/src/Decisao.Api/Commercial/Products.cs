using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Inventory;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed record GridInput(Guid[]? ColorIds, Guid[]? SizeIds);

internal sealed partial class CatalogService
{
    /// <summary>Resolves the package representing the product's inventory unit.</summary>
    private Package BasePackage(Variant v, Guid unit) =>
        Add(new Package { VariantId = v.Id, UnitId = unit, IsBase = true });

    /// <summary>Checks catalog code uniqueness before assigning it.</summary>
    private async Task CheckCode(string code)
    {
        if (!Cnpj.IsValidGtin(code) || await Rows<Variant>().AnyAsync(x => x.Sku == code, Ct)) throw Invalid("barcode");
    }

    /// <summary>Validates the variant against its parent product.</summary>
    private async Task VariantRules(Variant v, Product product)
    {
        if (product.Kind != "product" || v.ColorId == null && v.SizeId == null) throw Invalid("productId");
        v.Sku = Text(v.Sku, "sku", 60).ToUpperInvariant();
        if (await Rows<Barcode>().AnyAsync(x => x.Code == v.Sku, Ct)) throw Invalid("sku");
        await Reference<Color>(v.ColorId, "colorId");
        await Reference<Size>(v.SizeId, "sizeId");
        Number(v.SalePrice, "salePrice");
    }

    /// <summary>Checks product settings and dependencies before saving.</summary>
    private async Task ProductRules(Product p, Product? previous)
    {
        p.Name = Text(p.Name);
        p.Sku = Text(p.Sku, "sku", 60).ToUpperInvariant();
        if (p.Kind is not ("product" or "service") || previous != null && p.Kind != previous.Kind) throw Invalid("kind");
        if (previous != null && previous.UnitId != p.UnitId) throw Invalid("unitId");
        if (p.Kind == "service") { p.ControlsStock = false; p.Tracking = "none"; }
        if (previous != null && (p.Tracking != previous.Tracking || p.ControlsStock != previous.ControlsStock ||
            p.AllowFraction != previous.AllowFraction) && await Stock<StockBalance>().AnyAsync(x => x.ProductId == p.Id, Ct))
            throw Conflict("stock_history");
        if (p.Tracking is not ("none" or "lot" or "serial")) throw Invalid("tracking");
        if (p.Tracking != "none" && !p.ControlsStock) throw Invalid("tracking");
        if (p.Tracking == "serial" && p.AllowFraction) throw Invalid("allowFraction");
        await Reference<Unit>(p.UnitId, "unitId");
        await Reference<Category>(p.CategoryId, "categoryId");
        await Reference<Brand>(p.BrandId, "brandId");
        p.Tags ??= [];
        if (p.Tags.Any(string.IsNullOrWhiteSpace)) throw Invalid("tags");
        p.CostPrice = (Costs ? p.CostPrice : null) ?? previous?.CostPrice ?? 0m;
        if (!Costs) p.MarkupPercent = previous?.MarkupPercent;
        Number(p.CostPrice, "costPrice", 4);
        Number(p.SalePrice, "salePrice");
        Number(p.PromoPrice, "promoPrice");
        Number(p.MinStock, "minStock", 4);
        Number(p.MaxStock, "maxStock", 4);
        Number(p.MarkupPercent, "markupPercent", 4);
        Number(p.WeightKg, "weightKg", 4);
        Number(p.WidthCm, "widthCm");
        Number(p.HeightCm, "heightCm");
        Number(p.DepthCm, "depthCm");
        if (p.MaxStock < p.MinStock) throw Invalid("maxStock");
        if (p.PromoPrice > p.SalePrice || p.PromoStartsAt >= p.PromoEndsAt) throw Invalid("promoPrice");
        p.PromoStartsAt = p.PromoStartsAt?.ToUniversalTime();
        p.PromoEndsAt = p.PromoEndsAt?.ToUniversalTime();
        foreach (var (value, length, field) in new[] { (p.Ncm, 8, "ncm"), (p.Cest, 7, "cest"), (p.CfopDefault, 4, "cfopDefault") })
            if (value != null && (value.Length != length || !value.All(char.IsAsciiDigit))) throw Invalid(field);
        p.Barcode = string.IsNullOrWhiteSpace(p.Barcode) ? null : p.Barcode.Trim();
        if (p.Barcode == p.Sku || await Rows<Barcode>().AnyAsync(b => b.Code == p.Sku, Ct)) throw Invalid("sku");
        if (p.Barcode != null) await CheckCode(p.Barcode);

        Package package;
        if (previous == null)
        {
            var variant = Add(new Variant { ProductId = p.Id, Sku = p.Sku, IsDefault = true, SalePrice = p.SalePrice });
            package = BasePackage(variant, p.UnitId);
        }
        else
        {
            var variant = await Rows<Variant>().SingleAsync(x => x.ProductId == p.Id && x.IsDefault, Ct);
            variant.Sku = p.Sku;
            variant.SalePrice = p.SalePrice;
            package = await Rows<Package>().SingleAsync(x => x.VariantId == variant.Id && x.IsBase, Ct);
        }
        if (previous?.Barcode == p.Barcode) return;
        var primary = await db.Set<Barcode>().SingleOrDefaultAsync(b => b.TenantId == Tenant &&
            b.CompanyId == Company && b.PackageId == package.Id && b.Primary, Ct);
        if (p.Barcode == null) { if (primary != null) primary.Deleted = true; }
        else if (primary == null) Add(new Barcode { PackageId = package.Id, Code = p.Barcode, Primary = true });
        else { primary.Code = p.Barcode; primary.Deleted = false; }
    }

    /// <summary>Builds the product variant grid from the selected attributes.</summary>
    internal async Task<IResult> Grid(Guid id, GridInput input)
    {
        Require("products.update");
        await Lock();
        var product = await Find<Product>(id);
        var colors = input.ColorIds?.Distinct().Order().ToArray() ?? [];
        var sizes = input.SizeIds?.Distinct().Order().ToArray() ?? [];
        if (product.Kind != "product" || colors.Length == 0 || sizes.Length == 0 ||
            (long)colors.Length * sizes.Length > 250) throw Invalid("grid");
        if (await Rows<Color>().CountAsync(c => colors.Contains(c.Id), Ct) != colors.Length) throw Invalid("colorIds");
        if (await Rows<Size>().CountAsync(s => sizes.Contains(s.Id), Ct) != sizes.Length) throw Invalid("sizeIds");
        var existing = await Rows<Variant>().Where(v => v.ProductId == id).ToArrayAsync(Ct);
        var grid = new List<Variant>();
        foreach (var color in colors)
            foreach (var size in sizes)
            {
                var v = existing.SingleOrDefault(x => x.ColorId == color && x.SizeId == size);
                if (v == null)
                {
                    var key = Ids.New();
                    v = Add(new Variant { Id = key, ProductId = id, ColorId = color, SizeId = size,
                        Sku = $"{product.Sku[..Math.Min(26, product.Sku.Length)]}-{key:N}".ToUpperInvariant(),
                        SalePrice = product.SalePrice });
                    BasePackage(v, product.UnitId);
                }
                grid.Add(v);
            }
        return Results.Ok(grid.Select(v => CatalogWire.Render(v, Costs)));
    }
}
