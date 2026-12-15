using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Products;

public sealed class ListProducts : ListEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class ExportProducts : ExportEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class CountProducts : CountEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class ProductTrash : TrashEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class GetProduct : GetEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class CreateProduct : CreateEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class PutProduct : PutEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class DeleteProduct : DeleteEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class ProductRevisions : RevisionsEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;
public sealed class RestoreProduct : RestoreEndpoint<ProductResource, Product, ProductRequest, ProductResponse>;

/// <summary>GET /v1/products/lookup?code=: the product of a barcode or SKU (POS and scanner)</summary>
public sealed class LookupProduct(AppDbContext db) : EndpointWithoutRequest<ProductResponse>
{
    private static readonly ProductResource Resource = new();

    public override void Configure()
    {
        Get("/v1/products/lookup");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Action("read"));
        var code = (QueryParams.Of(HttpContext.Request).Get("code") ?? "").Trim();
        if (code.Length == 0)
        {
            throw Problem.Invalid("code", "Informe o código de barras ou o SKU.").ToException();
        }
        var sku = code.ToUpperInvariant();
        var product = await db.Products.AsNoTracking().Where(p => p.Barcode == code || p.Sku == sku)
            .OrderBy(p => p.Barcode == null).ThenBy(p => p.Barcode).FirstOrDefaultAsync(ct)
            ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(Resource.Present(product, caller), ct);
    }
}

/// <summary>POST /v1/products/bulk-price: the sale price of the given products, or of a category and its subcategories</summary>
public sealed class BulkPrice(AppDbContext db, Writes writes, Authenticator authenticator, AuditTrail trail)
    : Endpoint<BulkPriceRequest, BulkPriceResponse>
{
    private static readonly ProductResource Resource = new();

    public override void Configure()
    {
        Post("/v1/products/bulk-price");
    }

    public override async Task HandleAsync(BulkPriceRequest request, CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Require(Resource.Action("update"));
        var byIds = request.ProductIds is { Count: > 0 };
        if (byIds == (request.CategoryId is not null))
        {
            throw Problem.Invalid("productIds", "Informe productIds ou categoryId.").ToException();
        }
        var percent = request.Mode == "percent";
        var value = request.Value!.Value;
        int updated;
        await using (var write = await writes.Begin(caller.Company(), caller.UserId, ct))
        {
            IQueryable<Product> query = db.Products;
            if (byIds)
            {
                var ids = request.ProductIds!;
                query = query.Where(p => ids.Contains(p.Id));
            }
            else
            {
                var tree = await ProductCategoryResource.Subtree(db, request.CategoryId!.Value);
                query = query.Where(p => p.CategoryId != null && tree.Contains(p.CategoryId.Value));
            }
            var list = await query.OrderBy(p => p.Sku).ToListAsync(ct);
            foreach (var product in list)
            {
                var next = percent ? product.SalePrice * (1 + value / 100) : product.SalePrice + value;
                if (next < 0)
                {
                    throw Problem.Invalid("value", $"O preço de {product.Sku} ficaria negativo.").ToException();
                }
                // Half away from zero
                next = Math.Round(next, 2, MidpointRounding.AwayFromZero);
                if (next != product.SalePrice)
                {
                    product.SalePrice = next;
                    trail.Record(Resource.Entity, product.Id, RevType.Update, ProductResource.Snap(product));
                }
            }
            updated = list.Count;
            await write.Commit(ct);
        }
        await Send.OkAsync(new BulkPriceResponse(updated), ct);
    }
}
