using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using FastEndpoints;

namespace Decisao.Api.Features.ProductCategories;

/// <summary>PUT /v1/product-categories/{id}/image (multipart, field file): the category with its image</summary>
public sealed class PutProductCategoryImage : EndpointWithoutRequest<ProductCategoryResponse>
{
    private static readonly ProductCategoryResource Resource = new();

    public override void Configure()
    {
        Put("/v1/product-categories/{recordId}/image");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Common.Security.Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        await Send.OkAsync(await this.Replace(Resource, "product_category", "categories", c => c.ImagePath, (c, k) => c.ImagePath = k,
            upload.File, ct), ct);
    }
}

/// <summary>DELETE /v1/product-categories/{id}/image (204)</summary>
public sealed class DeleteProductCategoryImage : EndpointWithoutRequest
{
    private static readonly ProductCategoryResource Resource = new();

    public override void Configure()
    {
        Delete("/v1/product-categories/{recordId}/image");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Replace(Resource, "product_category", "categories", c => c.ImagePath, (c, k) => c.ImagePath = k, null, ct);
        await Send.NoContentAsync(ct);
    }
}
