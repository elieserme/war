using System.Globalization;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    private decimal? SalePriceFilter(string key)
    {
        if (Query(key) is not string raw) return null;
        const NumberStyles styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        return decimal.TryParse(raw, styles, CultureInfo.InvariantCulture, out var value)
            ? value : throw Invalid("salePrice");
    }

    private sealed record CategoryNode(Category Data, CategoryNode[] Children);

    /// <summary>Organizes catalog categories by parent.</summary>
    internal async Task<IResult> CategoryTree()
    {
        Require("categories.read");
        var categories = await Rows<Category>().AsNoTracking().OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(Ct);
        var children = categories.ToLookup(c => c.ParentId);
        // Builds one category subtree from its descendants.
        CategoryNode[] Branch(Guid? id) => children[id].Select(c => new CategoryNode(c, Branch(c.Id))).ToArray();
        return Results.Ok(Branch(null));
    }

    /// <summary>Loads products with the requested catalog filters.</summary>
    internal async Task<IResult> Products()
    {
        var rows = Rows<Product>();
        if (Query("q")?.Trim() is { Length: > 0 } text)
        {
            var key = text.ToUpperInvariant();
            rows = rows.Where(x => x.Name.ToUpper().Contains(key) || x.Sku.Contains(key) ||
                x.Barcode != null && x.Barcode.Contains(key));
        }
        if (Query("kind") is string kind) rows = rows.Where(x => x.Kind == kind);
        if (Query("sku") is string sku) rows = rows.Where(x => x.Sku == sku.ToUpperInvariant());
        if (Filter("brandId") is Guid brand) rows = rows.Where(x => x.BrandId == brand);
        if (Filter("categoryId") is Guid category)
        {
            var tree = await Rows<Category>().Select(x => new { x.Id, x.ParentId }).ToArrayAsync(Ct);
            var children = tree.ToLookup(x => x.ParentId);
            var ids = new HashSet<Guid> { category };
            var queue = new Queue<Guid>(ids);
            while (queue.TryDequeue(out var parent))
                foreach (var node in children[parent]) if (ids.Add(node.Id)) queue.Enqueue(node.Id);
            rows = rows.Where(x => x.CategoryId.HasValue && ids.Contains(x.CategoryId.Value));
        }
        if (SalePriceFilter("salePrice:gte") is decimal min) rows = rows.Where(x => x.SalePrice >= min);
        if (SalePriceFilter("salePrice:lt") is decimal max) rows = rows.Where(x => x.SalePrice < max);
        if (!Costs && http.Request.Query.Any(p => new[] { "costPrice", "averageCost", "markupPercent" }
            .Any(k => p.Key.StartsWith(k, StringComparison.OrdinalIgnoreCase) ||
                p.Key == "sort" && p.Value.ToString().Contains(k, StringComparison.OrdinalIgnoreCase))))
            throw Problem(403, "forbidden");
        if (Filter("unitId") is Guid unit) rows = rows.Where(x => x.UnitId == unit);
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        var ordered = Query("sort") == "salePrice" ? rows.OrderBy(x => x.SalePrice) : rows.OrderBy(x => x.Name);
        return await CatalogPage(ordered.ThenBy(x => x.Id), projectCosts: true);
    }

    private bool? Active => bool.TryParse(Query("active"), out var active) ? active : null;
    private string? Code => Query("code")?.ToUpperInvariant();

    internal Task<IResult> List(string permission, Func<CatalogService, Task<IResult>> select)
    {
        Require(permission + ".read");
        return select(this);
    }

    private async Task<IResult> CatalogPage<T>(IOrderedQueryable<T> ordered, bool projectCosts = false) where T : CatalogRow
    {
        var results = await QueryPageAsync(ordered.AsNoTracking());
        var views = results.Select(x => CatalogWire.Render(x, Costs)).ToArray();
        if (projectCosts) await ProjectCosts(views);
        return Results.Ok(views);
    }

    internal Task<IResult> ServiceOrderQuestions()
    {
        var rows = Rows<ServiceOrderQuestion>();
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> ContractTemplates()
    {
        var rows = Rows<ContractTemplate>();
        if (Query("kind") is string kind) rows = rows.Where(x => x.Kind == kind);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> PaymentMethods()
    {
        var rows = Rows<PaymentMethod>();
        if (Query("kind") is string kind) rows = rows.Where(x => x.Kind == kind);
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> PaymentTerms()
    {
        var rows = Rows<PaymentTerm>();
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Units()
    {
        var rows = Rows<Unit>();
        if (Code is string code) rows = rows.Where(x => x.Code == code);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> Categories()
    {
        var rows = Rows<Category>();
        if (Filter("parentId") is Guid parentId) rows = rows.Where(x => x.ParentId == parentId);
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Brands()
    {
        var rows = Rows<Brand>();
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Colors()
    {
        var rows = Rows<Color>();
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Sizes()
    {
        var rows = Rows<Size>();
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Variants()
    {
        var rows = Rows<Variant>();
        if (Filter("productId") is Guid productId) rows = rows.Where(x => x.ProductId == productId);
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> Packages()
    {
        var rows = Rows<Package>();
        if (Filter("variantId") is Guid variantId) rows = rows.Where(x => x.VariantId == variantId);
        if (Filter("unitId") is Guid unitId) rows = rows.Where(x => x.UnitId == unitId);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> Barcodes()
    {
        var rows = Rows<Barcode>();
        if (Filter("packageId") is Guid packageId) rows = rows.Where(x => x.PackageId == packageId);
        if (Code is string code) rows = rows.Where(x => x.Code == code);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> PriceLists()
    {
        var rows = Rows<PriceList>();
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }

    internal Task<IResult> Prices()
    {
        var rows = VisiblePrices();
        if (Filter("packageId") is Guid packageId) rows = rows.Where(x => x.PackageId == packageId);
        if (Filter("priceListId") is Guid priceListId) rows = rows.Where(x => x.PriceListId == priceListId);
        if (Filter("storeId") is Guid storeId) rows = rows.Where(x => x.StoreId == storeId);
        return CatalogPage(rows.OrderBy(x => x.Id));
    }

    internal Task<IResult> Partners()
    {
        var rows = Rows<Partner>();
        if (Query("q") is string q)
        {
            var key = q.ToUpperInvariant();
            rows = rows.Where(x => x.Name.ToUpper().Contains(key) ||
                x.Document != null && x.Document.Contains(key) || x.TradeName != null && x.TradeName.ToUpper().Contains(key));
        }
        if (bool.TryParse(Query("isCustomer"), out var customer)) rows = rows.Where(x => x.IsCustomer == customer);
        if (bool.TryParse(Query("isSupplier"), out var supplier)) rows = rows.Where(x => x.IsSupplier == supplier);
        if (Code is string code) rows = rows.Where(x => x.Code == code);
        if (Active is bool active) rows = rows.Where(x => x.Active == active);
        return CatalogPage(rows.OrderBy(x => x.Name).ThenBy(x => x.Id));
    }
}
