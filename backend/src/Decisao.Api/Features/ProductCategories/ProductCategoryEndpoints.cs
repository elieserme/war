using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.ProductCategories;

public sealed class ListProductCategories : ListEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class ExportProductCategories : ExportEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class CountProductCategories : CountEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class ProductCategoryTrash : TrashEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class GetProductCategory : GetEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class CreateProductCategory : CreateEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class PutProductCategory : PutEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class DeleteProductCategory : DeleteEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class ProductCategoryRevisions : RevisionsEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;
public sealed class RestoreProductCategory : RestoreEndpoint<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>;

/// <summary>GET /v1/product-categories/tree: every category, as a tree ordered by sortOrder and name</summary>
public sealed class ProductCategoryTree(AppDbContext db) : EndpointWithoutRequest<List<CategoryNode>>
{
    private static readonly ProductCategoryResource Resource = new();

    public override void Configure()
    {
        Get("/v1/product-categories/tree");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Caller(Resource.Action("read"));
        var rows = await db.ProductCategories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name).ThenBy(c => c.Id).ToListAsync(ct);
        await Send.OkAsync(ProductCategoryResource.Tree(rows.Select(Resource.ToResponse).ToList()), ct);
    }
}
