using System.Globalization;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    /// <summary>Reads the first query-string value without supplying a default.</summary>
    private string? Query(string key) => http.Request.Query[key].FirstOrDefault();
    /// <summary>Parses an optional UUID filter and rejects malformed values instead of widening the query.</summary>
    private Guid? Filter(string key) => Query(key) is not string raw ? null :
        Guid.TryParse(raw, out var id) ? id : throw Problem(400, "bad_request");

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
    private async Task<IQueryable<Product>> Products()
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
        if (Query("salePrice:gte") is string min)
        {
            if (!decimal.TryParse(min, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)) throw Invalid("salePrice");
            rows = rows.Where(x => x.SalePrice >= value);
        }
        if (Query("salePrice:lt") is string max)
        {
            if (!decimal.TryParse(max, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)) throw Invalid("salePrice");
            rows = rows.Where(x => x.SalePrice < value);
        }
        if (!Costs && http.Request.Query.Any(p => new[] { "costPrice", "averageCost", "markupPercent" }
            .Any(k => p.Key.StartsWith(k, StringComparison.OrdinalIgnoreCase) ||
                p.Key == "sort" && p.Value.ToString().Contains(k, StringComparison.OrdinalIgnoreCase))))
            throw Problem(403, "forbidden");
        return rows;
    }

    /// <summary>Returns a page of visible catalog data.</summary>
    internal async Task<IResult> List<T>(string permission) where T : CatalogRow
    {
        Require(permission + ".read");
        IQueryable<T> query = Visible<T>().AsNoTracking();
        if (typeof(T) == typeof(Product)) query = (IQueryable<T>)await Products();
        if ((typeof(T) == typeof(PaymentMethod) || typeof(T) == typeof(ContractTemplate)) && Query("kind") is string methodKind)
            query = query.Where(x => EF.Property<string>(x, "Kind") == methodKind);
        if (typeof(T) == typeof(Partner))
        {
            var partners = Rows<Partner>();
            if (Query("q") is string q)
            {
                var key = q.ToUpperInvariant();
                partners = partners.Where(x => x.Name.ToUpper().Contains(key) ||
                    x.Document != null && x.Document.Contains(key) || x.TradeName != null && x.TradeName.ToUpper().Contains(key));
            }
            if (bool.TryParse(Query("isCustomer"), out var customer)) partners = partners.Where(x => x.IsCustomer == customer);
            if (bool.TryParse(Query("isSupplier"), out var supplier)) partners = partners.Where(x => x.IsSupplier == supplier);
            query = (IQueryable<T>)partners;
        }
        foreach (var field in new[] { "ProductId", "VariantId", "PackageId", "PriceListId", "StoreId", "UnitId", "ParentId" })
        {
            var property = typeof(T).GetProperty(field);
            if (property == null || Filter(JsonName(field)) is not Guid val) continue;
            query = property.PropertyType == typeof(Guid)
                ? query.Where(x => EF.Property<Guid>(x, field) == val)
                : query.Where(x => EF.Property<Guid?>(x, field) == val);
        }
        if (Query("code") is string code && typeof(T).GetProperty("Code") != null)
            query = query.Where(x => EF.Property<string>(x, "Code") == code.ToUpperInvariant());
        if (typeof(T).GetProperty("Active") != null && bool.TryParse(Query("active"), out var active))
            query = query.Where(x => EF.Property<bool>(x, "Active") == active);
        var page = int.TryParse(Query("page"), out var n) ? Math.Clamp(n, 0, 1000000) : 0;
        var size = int.TryParse(Query("size"), out var s) ? Math.Clamp(s, 1, 1000) : 50;
        http.Response.Headers["X-Total-Count"] = (await query.CountAsync(Ct)).ToString(CultureInfo.InvariantCulture);
        var ordered = Query("sort") == "salePrice" && typeof(T) == typeof(Product)
            ? query.OrderBy(x => EF.Property<decimal>(x, "SalePrice")).ThenBy(x => x.Id)
            : typeof(T).GetProperty("Name") != null
                ? query.OrderBy(x => EF.Property<string>(x, "Name")).ThenBy(x => x.Id)
                : query.OrderBy(x => x.Id);
        var results = await ordered.Skip(page * size).Take(size).ToArrayAsync(Ct);
        var views = results.Select(x => CatalogWire.Render(x, Costs)).ToArray();
        if (typeof(T) == typeof(Product)) await ProjectCosts(views);
        return Results.Ok(views);
    }

    /// <summary>Converts a property name to its wire representation.</summary>
    private static string JsonName(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
