using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Products;

/// <summary>Products and services of the catalog (03 §5), with their main image and a gallery</summary>
public sealed class ProductResource : CrudResource<Product, ProductRequest, ProductResponse>
{
    public const string ViewCost = "products.view_cost";

    public override string Route => "/v1/products";
    public override string Entity => "Product";
    public override string Permission => "products";
    public override IReadOnlyList<string> Search => ["name", "sku", "barcode"];

    /// <summary>categoryId includes the subcategories; lowStock compares the stock (of the warehouses of storeId) to minStock</summary>
    public override IReadOnlyCollection<string> Extra => ["categoryId", "lowStock", "storeId"];

    protected override IEnumerable<ResourceField<Product>> ListFields =>
    [
        ResourceField<Product>.Of("kind", e => e.Kind),
        ResourceField<Product>.Of("sku", e => e.Sku),
        ResourceField<Product>.Of("barcode", e => e.Barcode),
        ResourceField<Product>.Of("name", e => e.Name),
        ResourceField<Product>.Of("description", e => e.Description),
        ResourceField<Product>.Of("brandId", e => e.BrandId),
        ResourceField<Product>.Of("unitId", e => e.UnitId),
        ResourceField<Product>.Of("costPrice", e => e.CostPrice).Needs(ViewCost),
        ResourceField<Product>.Of("averageCost", e => e.AverageCost).Needs(ViewCost),
        ResourceField<Product>.Of("salePrice", e => e.SalePrice),
        ResourceField<Product>.Of("promoPrice", e => e.PromoPrice),
        ResourceField<Product>.Of("promoStartsAt", e => e.PromoStartsAt),
        ResourceField<Product>.Of("promoEndsAt", e => e.PromoEndsAt),
        ResourceField<Product>.Of("markupPercent", e => e.MarkupPercent),
        ResourceField<Product>.Of("controlsStock", e => e.ControlsStock),
        ResourceField<Product>.Of("minStock", e => e.MinStock),
        ResourceField<Product>.Of("maxStock", e => e.MaxStock),
        ResourceField<Product>.Of("weightKg", e => e.WeightKg),
        ResourceField<Product>.Of("widthCm", e => e.WidthCm),
        ResourceField<Product>.Of("heightCm", e => e.HeightCm),
        ResourceField<Product>.Of("depthCm", e => e.DepthCm),
        ResourceField<Product>.Of("location", e => e.Location),
        ResourceField<Product>.Of("ncm", e => e.Ncm),
        ResourceField<Product>.Of("cest", e => e.Cest),
        ResourceField<Product>.Of("cfopDefault", e => e.CfopDefault),
        ResourceField<Product>.Of("origin", e => e.Origin),
        ResourceField<Product>.Of("cstCsosn", e => e.CstCsosn),
        ResourceField<Product>.Of("serviceCode", e => e.ServiceCode),
        ResourceField<Product>.Of("warrantyDays", e => e.WarrantyDays),
        ResourceField<Product>.Of("allowFraction", e => e.AllowFraction),
        ResourceField<Product>.Of("active", e => e.Active),
    ];

    public static ProductSnapshot Snap(Product e) => new(e.Id, e.Kind, e.Sku, e.Barcode, e.Name, e.Description, e.CategoryId,
        e.BrandId, e.UnitId, e.ImagePath, e.CostPrice, e.AverageCost, e.SalePrice, e.PromoPrice, e.PromoStartsAt, e.PromoEndsAt,
        e.MarkupPercent, e.ControlsStock, e.Tracking, e.MinStock, e.MaxStock, e.WeightKg, e.WidthCm, e.HeightCm, e.DepthCm, e.Location, e.Ncm,
        e.Cest, e.CfopDefault, e.Origin, e.CstCsosn, e.ServiceCode, e.WarrantyDays, e.AllowFraction, e.Tags, e.Active);

    private static ProductResponse View(ProductSnapshot s, bool cost) => new(s.Id, s.Kind, s.Sku, s.Barcode, s.Name,
        s.Description, s.CategoryId, s.BrandId, s.UnitId, cost ? s.CostPrice : null, cost ? s.AverageCost : null, s.SalePrice,
        s.PromoPrice, s.PromoStartsAt, s.PromoEndsAt, s.MarkupPercent, s.ControlsStock, s.Tracking, s.MinStock, s.MaxStock, s.WeightKg,
        s.WidthCm, s.HeightCm, s.DepthCm, s.Location, s.Ncm, s.Cest, s.CfopDefault, s.Origin, s.CstCsosn, s.ServiceCode,
        s.WarrantyDays, s.AllowFraction, s.Tags, s.Active, ImageUrls.Current?.Url(s.ImagePath), ImageUrls.Current?.ThumbnailUrl(s.ImagePath));

    public override ProductResponse ToResponse(Product e) => View(Snap(e), true);

    public override ProductResponse Present(Product e, Caller caller) => View(Snap(e), caller.Can(ViewCost));

    public override object Snapshot(Product e) => Snap(e);

    public override object FromHistory(JsonNode data) => View(data.Deserialize(JsonConventions.Info<ProductSnapshot>())!, true);

    public override object PresentHistory(JsonNode data, Caller caller) =>
        View(data.Deserialize(JsonConventions.Info<ProductSnapshot>())!, caller.Can(ViewCost));

    public override ProductRequest FromSnapshot(JsonNode data)
    {
        var request = data.Deserialize(JsonConventions.Info<ProductRequest>())!;
        request.RestoredImagePath = (string?)data["imagePath"];
        return request;
    }

    public override void Apply(ProductRequest r, Product e, CrudContext context)
    {
        if (r.RestoredImagePath is { } image)
        {
            e.ImagePath = image;
        }
        e.Kind = r.Kind!;
        e.Sku = r.Sku!;
        e.Barcode = r.Barcode;
        e.Name = r.Name!;
        e.Description = r.Description;
        e.CategoryId = r.CategoryId;
        e.BrandId = r.BrandId;
        e.UnitId = r.UnitId!.Value;
        // The cost only with products.view_cost; the average cost and the image by their own routes
        if (r.CostPrice is { } cost && context.Caller.Can(ViewCost))
        {
            e.CostPrice = cost;
        }
        e.SalePrice = r.SalePrice;
        e.PromoPrice = r.PromoPrice;
        e.PromoStartsAt = r.PromoStartsAt;
        e.PromoEndsAt = r.PromoEndsAt;
        e.MarkupPercent = r.MarkupPercent;
        e.ControlsStock = r.Kind != "service" && r.ControlsStock;
        // A service is never tracked
        e.Tracking = r.Kind == "service" ? Stock.Tracking.None : r.Tracking ?? Stock.Tracking.None;
        e.MinStock = r.MinStock;
        e.MaxStock = r.MaxStock;
        e.WeightKg = r.WeightKg;
        e.WidthCm = r.WidthCm;
        e.HeightCm = r.HeightCm;
        e.DepthCm = r.DepthCm;
        e.Location = r.Location;
        e.Ncm = r.Ncm;
        e.Cest = r.Cest;
        e.CfopDefault = r.CfopDefault;
        e.Origin = r.Origin;
        e.CstCsosn = r.CstCsosn;
        e.ServiceCode = r.ServiceCode;
        e.WarrantyDays = r.WarrantyDays;
        e.AllowFraction = r.AllowFraction;
        e.Tags = r.Tags ?? [];
        e.Active = r.Active;
    }

    public override async Task Validate(CrudContext context, Product record, Product? existing)
    {
        var db = context.Db;
        if (!string.IsNullOrEmpty(record.ServiceCode))
        {
            record.ServiceCode = (Decisao.Api.Features.Utils.ServiceCodes.Find(record.ServiceCode) ?? throw Problem.Invalid("serviceCode",
                "Código de serviço fora da lista nacional da NFS-e (6 dígitos, como 14.01.01).").ToException()).Code;
        }
        if (record.Barcode is { } barcode && !Cnpj.IsValidGtin(barcode))
        {
            throw Problem.Invalid("barcode", "Código de barras (GTIN) inválido.").ToException();
        }
        if (!await db.Sql.Exists<Domain.Entities.Unit>($"t.id = {record.UnitId}"))
        {
            throw Problem.Invalid("unitId", "Unidade não encontrada.").ToException();
        }
        if (record.CategoryId is { } category && !await db.Sql.Exists<Domain.Entities.ProductCategory>($"t.id = {category}"))
        {
            throw Problem.Invalid("categoryId", "Categoria não encontrada.").ToException();
        }
        if (record.BrandId is { } brand && !await db.Sql.Exists<Domain.Entities.Brand>($"t.id = {brand}"))
        {
            throw Problem.Invalid("brandId", "Marca não encontrada.").ToException();
        }
        if (record is { PromoStartsAt: { } starts, PromoEndsAt: { } ends } && ends <= starts)
        {
            throw Problem.Invalid("promoEndsAt", "O fim da promoção deve ser depois do início.").ToException();
        }
        if (record.MaxStock is { } max && max < record.MinStock)
        {
            throw Problem.Invalid("maxStock", "O estoque máximo deve ser maior que o mínimo.").ToException();
        }
        await CheckTracking(db, record, existing);
    }

    /// <summary>
    /// Only a product that controls stock is tracked, a serial is a whole unit, and the tracking
    /// changes only while the product has no stock and no lot with a balance: the units already
    /// there would have no lot or serial (04 §6.3)
    /// </summary>
    private static async Task CheckTracking(AppDbContext db, Product record, Product? existing)
    {
        if (record.Tracking != Stock.Tracking.None && !record.ControlsStock)
        {
            throw Problem.Invalid("tracking", "Só um produto que controla estoque é rastreado por lote ou série.").ToException();
        }
        if (record is { Tracking: Stock.Tracking.Serial, AllowFraction: true })
        {
            throw Problem.Invalid("tracking", "Um produto rastreado por série não vende fração.").ToException();
        }
        if (existing is null || existing.Tracking == record.Tracking)
        {
            return;
        }
        var id = existing.Id;
        if (await db.Sql.Exists<StockBalance>($"t.product_id = {id} and (t.quantity <> 0 or t.reserved_quantity <> 0)")
            || await db.Sql.Exists<StockLotBalance>($"t.product_id = {id} and t.quantity <> 0"))
        {
            throw Problem.Invalid("tracking", "O rastreamento só muda com o estoque do produto zerado em todos os depósitos.").ToException();
        }
    }

    /// <summary>The gallery goes with the product; its files stay for a restore (02 §9.5)</summary>
    public override async Task BeforeDelete(CrudContext context, Product product)
    {
        var images = await context.Sql.List<ProductImage>($"t.product_id = {product.Id}", "t.id");
        foreach (var image in images)
        {
            context.Trail.Record("ProductImage", image.Id, RevType.Delete, ProductImages.Snapshot(image));
        }
        await context.Sql.DeleteMany(images);
    }

    public override async Task FilterList(Sql sql, SqlText where, QueryParams parameters, Caller caller)
    {
        if (parameters.Uuid("categoryId") is { } category)
        {
            var tree = (await ProductCategoryResource.Subtree(sql.Db, category)).ToArray();
            where.And($"t.category_id = any({tree})");
        }
        if (parameters.Flag("lowStock"))
        {
            // The stock of the product (in the warehouses of the store, if one is asked) below its minimum
            where.Push(" and t.controls_stock and coalesce((select sum(b.quantity) from stock_balance b where b.tenant_id = t.tenant_id"
                + " and b.product_id = t.id");
            if (parameters.Uuid("storeId") is { } store)
            {
                where.And($"exists (select 1 from warehouse w where w.tenant_id = b.tenant_id and w.id = b.warehouse_id and w.store_id = {store})");
            }
            where.Push("), 0) < t.min_stock");
        }
    }
}
