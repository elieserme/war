using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Stock;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Registers;

/// <summary>The image of a record (PUT/DELETE /{r}/{id}/image, 02 §9): {companyId}/{folder}/{id}/{uuid}.{ext}</summary>
public static class ImageEndpoints
{
    // file null removes the image
    public static async Task Replace<T>(ApiEndpoint endpoint, string folder, Guid id, IFormFile? file,
        Func<T, string?> get, Action<T, string?> set) where T : TenantModel
    {
        var db = endpoint.Db;
        if (!await db.Set<T>().AnyAsync(e => e.Id == id))
        {
            throw Problem.NotFound();
        }
        var images = endpoint.Http.RequestServices.GetRequiredService<Images>();
        var bytes = file is null ? null : await images.ReadFile(file);
        await images.Replace($"{endpoint.Current.CompanyId}/{folder}/{id}", bytes, key => endpoint.InTransaction(async () =>
        {
            var entity = await db.Set<T>().FirstOrDefaultAsync(e => e.Id == id) ?? throw Problem.NotFound();
            var previous = get(entity);
            set(entity, key);
            return previous;
        }));
        db.ChangeTracker.Clear();
    }
}

public sealed class StoreResource : Resource<Store>
{
    protected override string Permission => "stores";

    // A branch may have its own CNPJ; when given, it must be valid (numeric or alphanumeric)
    protected override Task Validate(Store entity, Store? existing)
    {
        if (entity.Cnpj is not null && !Documents.IsValidCnpj(entity.Cnpj))
        {
            throw Problem.Validation("cnpj", "CNPJ inválido.");
        }
        return Task.CompletedTask;
    }

    // A new or restored store gets its default warehouse (04 §4) when it has none
    protected override async Task AfterCreate(Store entity)
    {
        if (await Db.Set<Warehouse>().AnyAsync(w => w.StoreId == entity.Id))
        {
            return;
        }
        Db.Add(new Warehouse
        {
            StoreId = entity.Id,
            Code = await NextWarehouseCode(),
            Name = "Principal",
            IsDefault = true,
        });
    }

    // The warehouses go with the store, when they never had stock (the FKs keep the others: 409)
    protected override async Task BeforeDelete(Store existing)
    {
        Db.RemoveRange(await Db.Set<Warehouse>().Where(w => w.StoreId == existing.Id).ToListAsync());
    }

    // D01, D02, ...: the first code no warehouse uses
    private async Task<string> NextWarehouseCode()
    {
        var used = (await Db.Set<Warehouse>().Select(w => w.Code).ToListAsync()).ToHashSet();
        used.UnionWith(Db.ChangeTracker.Entries<Warehouse>().Select(w => w.Entity.Code));
        for (var n = 1; ; n++)
        {
            var code = $"D{n:00}";
            if (!used.Contains(code))
            {
                return code;
            }
        }
    }
}

public sealed class UnitResource : Resource<Unit>
{
    protected override string Permission => "units";

    protected override IReadOnlyList<string> SearchFields => ["Code", "Description"];
}

public sealed class BrandResource : Resource<Brand>
{
    protected override string Permission => "brands";
}

public sealed class ColorResource : Resource<Color>
{
    protected override string Permission => "colors";
}

public sealed class ProductCategoryResource : Resource<ProductCategory>
{
    // 03 §5: at most 3 levels
    public const int MaxDepth = 3;

    protected override string Permission => "categories";

    protected override IReadOnlyList<string> SearchFields => ["Name", "Slug"];

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<ProductCategoryResource>("GET", "/tree", r => r.Tree()).Produces<List<Node<ProductCategory>>>();
        group.On<ProductCategoryResource>("PUT", "/{id}/image", r => r.UpdateImage()).AcceptsFile()
            .Produces<ProductCategory>().ProducesNotFound();
        group.On<ProductCategoryResource>("DELETE", "/{id}/image", r => r.RemoveImage())
            .Produces(StatusCodes.Status204NoContent).ProducesNotFound();
    }

    // Every category, as a tree ordered by sortOrder and name
    private async Task<IResult> Tree()
    {
        await RequireAction(".read");
        var all = await Records.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync();
        return Core.Http.Json(Core.Tree.Of(await Presented(all), c => c.Id, c => c.ParentId));
    }

    private async Task<IResult> UpdateImage()
    {
        var id = PathId();
        await RequireAction(".update");
        await ImageEndpoints.Replace<ProductCategory>(this, "categories", id, await FileField(), c => c.ImagePath,
            (c, key) => c.ImagePath = key);
        return Core.Http.Json(await Answer(id));
    }

    private async Task<IResult> RemoveImage()
    {
        var id = PathId();
        await RequireAction(".update");
        await ImageEndpoints.Replace<ProductCategory>(this, "categories", id, null, c => c.ImagePath, (c, key) => c.ImagePath = key);
        return Core.Http.NoContent();
    }

    protected override async Task Validate(ProductCategory entity, ProductCategory? existing)
    {
        if (string.IsNullOrWhiteSpace(entity.Slug))
        {
            entity.Slug = ProductCategory.SlugOf(entity.Name);
        }
        // The image is changed only by its own endpoints
        entity.ImagePath = existing is null ? entity.ImagePath : existing.ImagePath;
        if (entity.ParentId is not { } parentId)
        {
            return;
        }
        if (!await Records.AnyAsync(c => c.Id == parentId))
        {
            throw Problem.Validation("parentId", "Categoria pai não encontrada.");
        }
        // The levels below the category count too when it moves
        var below = entity.Id == Guid.Empty ? 0 : await Height(entity.Id) - 1;
        await Core.Tree.CheckNoCycle(entity.Id, parentId,
            async id => (await Records.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id))?.ParentId, MaxDepth - below);
    }

    // Levels of the subtree of a category (1 = no children)
    private async Task<int> Height(Guid id)
    {
        var children = await Records.Where(c => c.ParentId == id).Select(c => c.Id).ToListAsync();
        var max = 0;
        foreach (var child in children)
        {
            max = Math.Max(max, await Height(child));
        }
        return 1 + max;
    }
}

public static class Categories
{
    // The category and every category below it (filters "categoryId includes subcategories")
    public static async Task<List<Guid>> WithSubcategories(AppDb db, Guid id)
    {
        var ids = new List<Guid> { id };
        for (var i = 0; i < ids.Count; i++)
        {
            var parent = ids[i];
            ids.AddRange(await db.Set<ProductCategory>().Where(c => c.ParentId == parent).Select(c => c.Id).ToListAsync());
        }
        return ids;
    }
}

public sealed class PaymentMethodResource : Resource<PaymentMethod>
{
    protected override string Permission => "payment_methods";

    protected override IReadOnlyList<string> SearchFields => ["Name"];

    protected override async Task Validate(PaymentMethod entity, PaymentMethod? existing)
    {
        if (entity.FinancialAccountId is { } account && !await Db.Set<FinancialAccount>().AnyAsync(a => a.Id == account))
        {
            throw Problem.Validation("financialAccountId", "Conta financeira não encontrada.");
        }
    }
}

public sealed class PaymentTermResource : Resource<PaymentTerm>
{
    protected override string Permission => "payment_terms";

    protected override IReadOnlyList<string> SearchFields => ["Name"];

    // Percents add to exactly 100 and days go up (04 §8)
    protected override Task Validate(PaymentTerm entity, PaymentTerm? existing)
    {
        var total = entity.Installments.Sum(i => i.Percent ?? 0);
        if (total != 100)
        {
            throw Problem.Validation("installments", $"A soma dos percentuais deve ser 100 (hoje {Plain(total)}).");
        }
        for (var i = 1; i < entity.Installments.Count; i++)
        {
            if (entity.Installments[i].Days <= entity.Installments[i - 1].Days)
            {
                throw Problem.Validation($"installments[{i}].days", "Os prazos devem ser crescentes.");
            }
        }
        return Task.CompletedTask;
    }

    private static string Plain(decimal value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class PartnerResource : Resource<Partner>
{
    protected override string Permission => "partners";

    protected override IReadOnlyList<string> SearchFields => ["Name", "TradeName", "Document", "Email", "Phone", "Mobile"];

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<PartnerResource>("GET", "/lookup", r => r.Lookup()).WithQuery("document").Produces<Partner>()
            .ProducesNotFound();
        group.On<PartnerResource>("GET", "/{id}/summary", r => r.Summary()).Produces<SummaryView>().ProducesNotFound();
    }

    // The partner of a CPF or CNPJ, with or without punctuation
    private async Task<IResult> Lookup()
    {
        await RequireAction(".read");
        var digits = Documents.Digits(Query("document")) ?? throw Problem.Validation("document", "Informe o documento.");
        var partner = await Records.AsNoTracking().FirstOrDefaultAsync(p => p.Document == digits) ?? throw Problem.NotFound();
        return Core.Http.Json(await Presented(partner));
    }

    protected override Task Present(Partner entity)
    {
        entity.Addresses = [.. entity.Addresses.OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id)];
        entity.Contacts = [.. entity.Contacts.OrderBy(c => c.Id)];
        return Task.CompletedTask;
    }

    protected override async Task Validate(Partner entity, Partner? existing)
    {
        if (!entity.IsCustomer && !entity.IsSupplier)
        {
            throw Problem.Validation("isCustomer", "O parceiro deve ser cliente, fornecedor ou ambos.");
        }
        if (entity.Document is not null)
        {
            var individual = entity.PersonType == "individual";
            var valid = individual ? Documents.IsValidCpf(entity.Document) : Documents.IsValidCnpj(entity.Document);
            if (!valid)
            {
                throw Problem.Validation("document", individual ? "CPF inválido." : "CNPJ inválido.");
            }
        }
        if (entity.DefaultPaymentTermId is { } term && !await Db.Set<PaymentTerm>().AnyAsync(t => t.Id == term))
        {
            throw Problem.Validation("defaultPaymentTermId", "Condição de pagamento não encontrada.");
        }
        // At most one default address
        if (entity.Addresses.Count(a => a.IsDefault) > 1)
        {
            throw Problem.Validation("addresses", "Só um endereço pode ser o padrão.");
        }
    }

    public sealed record SummaryView(Guid PartnerId, decimal TotalSold, long SalesCount, DateTimeOffset? LastSaleAt,
        decimal TotalPurchased, long ReceiptsCount, decimal OpenReceivable, decimal OverdueReceivable,
        decimal OpenPayable, long OpenServiceOrders);

    /// <summary>
    /// What the company did with the partner (04 §5): completed sales, confirmed receipts,
    /// what is still to receive and pay (and how much of it is overdue), and the service
    /// orders not yet delivered
    /// </summary>
    private async Task<IResult> Summary()
    {
        var id = PathId();
        await RequireAction(".read");
        if (!await Records.AnyAsync(p => p.Id == id))
        {
            throw Problem.NotFound();
        }
        var sales = Db.Set<Sales.SalesOrder>().Where(o => o.CustomerId == id && o.Status == "completed");
        var totalSold = await sales.SumAsync(o => o.Total);
        var salesCount = await sales.LongCountAsync();
        var lastSale = await sales.MaxAsync(o => o.CompletedAt);
        var receipts = Db.Set<Purchases.PurchaseReceipt>().Where(r => r.SupplierId == id && r.Status == "confirmed");
        var totalPurchased = await receipts.SumAsync(r => r.Total);
        var receiptsCount = await receipts.LongCountAsync();
        var today = Clock.Today();
        var open = Db.Set<FinancialTitle>().Where(t => t.PartnerId == id)
            .SelectMany(t => t.Installments.Select(i => new { t.Kind, i.Status, i.DueDate, Open = i.Amount - i.PaidAmount }))
            .Where(i => i.Status == "open" || i.Status == "partial");
        var openReceivable = await open.Where(i => i.Kind == "receivable").SumAsync(i => i.Open);
        var overdue = await open.Where(i => i.Kind == "receivable" && i.DueDate < today).SumAsync(i => i.Open);
        var openPayable = await open.Where(i => i.Kind == "payable").SumAsync(i => i.Open);
        var services = await Db.Set<Decisao.Api.Service.ServiceOrder>()
            .LongCountAsync(o => o.CustomerId == id && o.Status != "delivered" && o.Status != "cancelled");
        return Core.Http.Json(new SummaryView(id, Money(totalSold), salesCount, lastSale, Money(totalPurchased), receiptsCount,
            Money(openReceivable), Money(overdue), Money(openPayable), services));
    }

    private static decimal Money(decimal? value) => Math.Round(value ?? 0m, 2, MidpointRounding.AwayFromZero) + 0.00m;
}

public sealed class ProductResource : Resource<Product>
{
    public const string ViewCost = "products.view_cost";

    protected override string Permission => "products";

    protected override IReadOnlyList<string> SearchFields => ["Name", "Sku", "Barcode"];

    // categoryId includes the subcategories; lowStock compares the stock (of storeId's warehouses) to minStock
    protected override ISet<string> ExtraParams => new HashSet<string> { "categoryId", "lowStock", "storeId" };

    protected override async Task<IQueryable<Product>> Extra(IQueryable<Product> query)
    {
        if (QueryGuid("categoryId") is { } categoryId)
        {
            var ids = await Categories.WithSubcategories(Db, categoryId);
            query = query.Where(p => p.CategoryId != null && ids.Contains(p.CategoryId.Value));
        }
        if (QueryBool("lowStock"))
        {
            var storeId = QueryGuid("storeId");
            var balances = Db.Set<StockBalance>().AsQueryable();
            if (storeId is { } store)
            {
                var warehouses = Db.Set<Warehouse>().Where(w => w.StoreId == store).Select(w => w.Id);
                balances = balances.Where(b => warehouses.Contains(b.WarehouseId));
            }
            query = query.Where(p => p.ControlsStock
                && (balances.Where(b => b.ProductId == p.Id).Sum(b => (decimal?)b.Quantity) ?? 0) < p.MinStock);
        }
        return query;
    }

    protected override void Routes(RouteGroupBuilder group)
    {
        group.On<ProductResource>("GET", "/lookup", r => r.Lookup()).WithQuery("code").Produces<Product>().ProducesNotFound();
        group.On<ProductResource>("POST", "/bulk-price", r => r.BulkPrice()).AcceptsJson<BulkPriceRequest>()
            .Produces<BulkPriceResult>();
        group.On<ProductResource>("GET", "/{id}/stock", r => r.Stock()).Produces<List<StockQueries.BalanceView>>()
            .ProducesNotFound();
        group.On<ProductResource>("GET", "/{id}/movements", r => r.Movements())
            .WithQuery("warehouseId", "reason", "dateFrom", "dateTo").ProducesPage<StockQueries.MovementView>()
            .ProducesNotFound();
        group.On<ProductResource>("PUT", "/{id}/image", r => r.UpdateImage()).AcceptsFile().Produces<Product>()
            .ProducesNotFound();
        group.On<ProductResource>("DELETE", "/{id}/image", r => r.RemoveMainImage())
            .Produces(StatusCodes.Status204NoContent).ProducesNotFound();
        group.On<ProductResource>("GET", "/{id}/images", r => r.Gallery()).Produces<List<ProductImage>>().ProducesNotFound();
        group.On<ProductResource>("POST", "/{id}/images", r => r.AddImage()).AcceptsFile()
            .Produces<ProductImage>(StatusCodes.Status201Created).ProducesNotFound();
        group.On<ProductResource>("PUT", "/{id}/images/order", r => r.OrderImages()).AcceptsJson<ImageOrder>()
            .Produces<List<ProductImage>>().ProducesNotFound();
        group.On<ProductResource>("DELETE", "/{id}/images/{imageId}", r => r.RemoveImage())
            .Produces(StatusCodes.Status204NoContent).ProducesNotFound();
    }

    protected override async Task Present(Product entity)
    {
        if (!await Can(ViewCost))
        {
            entity.CostPrice = null;
            entity.AverageCost = null;
        }
    }

    // Balance of the product in each warehouse
    private async Task<IResult> Stock()
    {
        var id = PathId();
        await Require("stock.read");
        if (!await Records.AnyAsync(p => p.Id == id))
        {
            throw Problem.NotFound();
        }
        var queries = new StockQueries(Db);
        var result = await queries.Balances(new StockQueries.BalanceFilter(null, null, id, null, null, false, false), 0,
            int.MaxValue, await Can(ViewCost));
        return Core.Http.Json(result.Items);
    }

    // Kardex: stock movements of the product, newest first
    private async Task<IResult> Movements()
    {
        var id = PathId();
        await Require("stock.read");
        var (page, size) = Pages.Of(Http.Request);
        var warehouseId = QueryGuid("warehouseId");
        var dateFrom = QueryDate("dateFrom");
        var dateTo = QueryDate("dateTo");
        if (!await Records.AnyAsync(p => p.Id == id))
        {
            throw Problem.NotFound();
        }
        var result = await new StockQueries(Db).Movements(new StockQueries.MovementFilter(id, warehouseId, Query("reason"),
            null, null, null, dateFrom, dateTo), page, size, await Can(ViewCost));
        return Pages.Response(Http, result.Items, page, size, result.Total);
    }

    // The product of a barcode or SKU (POS and scanner)
    private async Task<IResult> Lookup()
    {
        await RequireAction(".read");
        var code = Query("code");
        if (string.IsNullOrWhiteSpace(code))
        {
            throw Problem.Validation("code", "Informe o código de barras ou o SKU.");
        }
        var barcode = code.Trim();
        var sku = barcode.ToUpperInvariant();
        var product = await Records.AsNoTracking().Where(p => p.Barcode == barcode || p.Sku == sku)
            .OrderBy(p => p.Barcode == null).ThenBy(p => p.Barcode).FirstOrDefaultAsync() ?? throw Problem.NotFound();
        return Core.Http.Json(await Presented(product));
    }

    private async Task<IResult> UpdateImage()
    {
        var id = PathId();
        await RequireAction(".update");
        await ImageEndpoints.Replace<Product>(this, "products", id, await FileField(), p => p.ImagePath, (p, key) => p.ImagePath = key);
        return Core.Http.Json(await Answer(id));
    }

    private async Task<IResult> RemoveMainImage()
    {
        var id = PathId();
        await RequireAction(".update");
        await ImageEndpoints.Replace<Product>(this, "products", id, null, p => p.ImagePath, (p, key) => p.ImagePath = key);
        return Core.Http.NoContent();
    }

    // The gallery of the product, in order
    private async Task<IResult> Gallery()
    {
        var id = PathId();
        await RequireAction(".read");
        if (!await Records.AnyAsync(p => p.Id == id))
        {
            throw Problem.NotFound();
        }
        return Core.Http.Json(await GalleryOf(id));
    }

    // Add the image in the file field to the end of the gallery
    private async Task<IResult> AddImage()
    {
        var id = PathId();
        await RequireAction(".update");
        if (!await Records.AnyAsync(p => p.Id == id))
        {
            throw Problem.NotFound();
        }
        var file = await FileField();
        var altText = await FormValue("altText");
        var images = Service<Images>();
        var image = new ProductImage();
        await images.Replace($"{CompanyId}/products/{id}/gallery", await images.ReadFile(file), key => InTransaction(async () =>
        {
            image.ProductId = id;
            image.Path = key;
            image.AltText = string.IsNullOrWhiteSpace(altText) ? null : altText.Trim();
            var last = await Db.Set<ProductImage>().Where(i => i.ProductId == id).MaxAsync(i => (int?)i.SortOrder);
            image.SortOrder = last is null ? 0 : last.Value + 1;
            Db.Add(image);
            return (string?)null;
        }));
        Db.ChangeTracker.Clear();
        return Core.Http.Created(Http, image);
    }

    private async Task<IResult> RemoveImage()
    {
        var id = PathId();
        var imageId = PathId("imageId");
        await RequireAction(".update");
        await Service<Images>().Replace(null, null, _ => InTransaction(async () =>
        {
            var image = await Db.Set<ProductImage>().FirstOrDefaultAsync(i => i.Id == imageId);
            if (image is null || image.ProductId != id)
            {
                throw Problem.NotFound();
            }
            Db.Remove(image);
            return image.Path;
        }));
        return Core.Http.NoContent();
    }

    public sealed class ImageOrder
    {
        [NotNull]
        public List<Guid>? ImageIds { get; set; }
    }

    // Order the gallery by the given image ids (all of them)
    private async Task<IResult> OrderImages()
    {
        var id = PathId();
        var order = await Required<ImageOrder>("order");
        await RequireAction(".update");
        await InTransaction(async () =>
        {
            var gallery = await Db.Set<ProductImage>().Where(i => i.ProductId == id).ToListAsync();
            var current = gallery.Select(i => i.Id).ToHashSet();
            if (!current.SetEquals(order.ImageIds!) || current.Count != order.ImageIds!.Count)
            {
                throw Problem.Validation("imageIds", "Informe todas as imagens da galeria, uma vez cada.");
            }
            foreach (var image in gallery)
            {
                image.SortOrder = order.ImageIds.IndexOf(image.Id);
            }
        });
        Db.ChangeTracker.Clear();
        return Core.Http.Json(await GalleryOf(id));
    }

    // percent: price × (1 + value/100); fixed: price + value (value may be negative)
    public sealed class BulkPriceRequest
    {
        public List<Guid>? ProductIds { get; set; }

        public Guid? CategoryId { get; set; }

        [NotNull, Pattern("percent|fixed")]
        public string? Mode { get; set; }

        [NotNull]
        public decimal? Value { get; set; }
    }

    public sealed record BulkPriceResult(int Updated);

    // Change the sale price of the given products or of a category
    private async Task<IResult> BulkPrice()
    {
        var request = await Required<BulkPriceRequest>();
        await RequireAction(".update");
        var byIds = request.ProductIds is { Count: > 0 };
        if (byIds == (request.CategoryId is not null))
        {
            throw Problem.Validation("productIds", "Informe productIds ou categoryId.");
        }
        var updated = await InTransaction(async () =>
        {
            List<Product> products;
            if (byIds)
            {
                products = await Records.Where(p => request.ProductIds!.Contains(p.Id)).ToListAsync();
            }
            else
            {
                var categories = await Categories.WithSubcategories(Db, request.CategoryId!.Value);
                products = await Records.Where(p => p.CategoryId != null && categories.Contains(p.CategoryId.Value)).ToListAsync();
            }
            foreach (var product in products)
            {
                var price = request.Mode == "percent"
                    ? product.SalePrice * (1 + request.Value!.Value / 100)
                    : product.SalePrice + request.Value!.Value;
                if (price < 0)
                {
                    throw Problem.Validation("value", $"O preço de {product.Sku} ficaria negativo.");
                }
                product.SalePrice = Math.Round(price, 2, MidpointRounding.AwayFromZero);
            }
            return products.Count;
        });
        return Core.Http.Json(new BulkPriceResult(updated));
    }

    protected override async Task Validate(Product entity, Product? existing)
    {
        if (entity.Barcode is not null && !Documents.IsValidGtin(entity.Barcode))
        {
            throw Problem.Validation("barcode", "Código de barras (GTIN) inválido.");
        }
        if (!await Db.Set<Unit>().AnyAsync(u => u.Id == entity.UnitId))
        {
            throw Problem.Validation("unitId", "Unidade não encontrada.");
        }
        if (entity.CategoryId is { } category && !await Db.Set<ProductCategory>().AnyAsync(c => c.Id == category))
        {
            throw Problem.Validation("categoryId", "Categoria não encontrada.");
        }
        if (entity.BrandId is { } brand && !await Db.Set<Brand>().AnyAsync(b => b.Id == brand))
        {
            throw Problem.Validation("brandId", "Marca não encontrada.");
        }
        if (entity.PromoStartsAt is { } starts && entity.PromoEndsAt is { } ends && ends <= starts)
        {
            throw Problem.Validation("promoEndsAt", "O fim da promoção deve ser depois do início.");
        }
        if (entity.MaxStock is { } max && max < entity.MinStock)
        {
            throw Problem.Validation("maxStock", "O estoque máximo deve ser maior que o mínimo.");
        }
        if (entity.Kind == "service")
        {
            entity.ControlsStock = false;
        }
        // Kept by the stock and by its own endpoints; the cost only with products.view_cost
        entity.AverageCost = existing is null ? 0m : existing.AverageCost;
        entity.ImagePath = existing is null ? entity.ImagePath : existing.ImagePath;
        if (!await Can(ViewCost) || entity.CostPrice is null)
        {
            entity.CostPrice = existing is null ? 0m : existing.CostPrice;
        }
    }

    // The gallery goes with the product; its files stay for a restore (02 §9.5)
    protected override async Task BeforeDelete(Product existing)
    {
        Db.RemoveRange(await Db.Set<ProductImage>().Where(i => i.ProductId == existing.Id).ToListAsync());
    }

    private Task<List<ProductImage>> GalleryOf(Guid id) => Db.Set<ProductImage>().AsNoTracking()
        .Where(i => i.ProductId == id).OrderBy(i => i.SortOrder).ThenBy(i => i.Id).ToListAsync();
}
