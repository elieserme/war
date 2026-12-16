using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;

namespace Decisao.Api.Features.Products;

/// <summary>The main image of a product (Product.imagePath) and its gallery, in order</summary>
internal static class Gallery
{
    public static readonly ProductResource Resource = new();

    public const string Entity = "ProductImage";

    /// <summary>The product of the path (404 for none, or one of another company); answers its id</summary>
    public static async Task<Guid> Product(IEndpoint endpoint, Caller caller, AppDbContext db, CancellationToken ct)
    {
        var id = Ids.FromPath(endpoint.HttpContext.Request.RouteValues["recordId"] as string);
        _ = await Crud.Find(Resource, db.Sql, caller, id, ct) ?? throw Problem.NotFound().ToException();
        return id;
    }

    public static async Task<List<ProductImageResponse>> Of(AppDbContext db, Guid product, CancellationToken ct) =>
        (await db.Sql.List<ProductImage>($"t.product_id = {product}", "t.sort_order, t.id", ct)).Select(ProductImages.View).ToList();
}

/// <summary>PUT /v1/products/{id}/image (multipart, field file): the product with its image</summary>
public sealed class PutProductImage : EndpointWithoutRequest<ProductResponse>
{
    public override void Configure()
    {
        Put("/v1/products/{recordId}/image");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        await Send.OkAsync(await this.Replace(Gallery.Resource, "product", "products", p => p.ImagePath, (p, k) => p.ImagePath = k,
            upload.File, ct), ct);
    }
}

/// <summary>DELETE /v1/products/{id}/image (204)</summary>
public sealed class DeleteProductImage : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/products/{recordId}/image");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await this.Replace(Gallery.Resource, "product", "products", p => p.ImagePath, (p, k) => p.ImagePath = k, null, ct);
        await Send.NoContentAsync(ct);
    }
}

/// <summary>GET /v1/products/{id}/images: the gallery, in order</summary>
public sealed class ListProductImages(AppDbContext db) : EndpointWithoutRequest<List<ProductImageResponse>>
{
    public override void Configure()
    {
        Get("/v1/products/{recordId}/images");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("products.read");
        var product = await Gallery.Product(this, caller, db, ct);
        await Send.OkAsync(await Gallery.Of(db, product, ct), ct);
    }
}

/// <summary>POST /v1/products/{id}/images (multipart: file, altText): an image at the end of the gallery (201)</summary>
public sealed class AddProductImage(AppDbContext db, Writes writes, Images images, AuditTrail trail)
    : EndpointWithoutRequest<ProductImageResponse>
{
    public override void Configure()
    {
        Post("/v1/products/{recordId}/images");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var upload = await Upload.Read(HttpContext.Request, ct);
        var caller = await this.Caller("products.update");
        var product = await Gallery.Product(this, caller, db, ct);
        var altText = upload.Field("altText")?.Trim() is { Length: > 0 } text ? text : null;
        if (altText is { Length: > 255 })
        {
            throw Problem.Invalid("altText", "tamanho deve ser entre 0 e 255").ToException();
        }
        var image = new ProductImage { Id = Ids.New(), ProductId = product, AltText = altText };
        await images.Replace($"{caller.CompanyId}/products/{product}/gallery", upload.File, async key =>
        {
            await using var write = await writes.Begin(caller.CompanyId, caller.UserId, ct);
            await Locks.Row(db, "product", product, ct);
            var next = await db.Sql.Scalar<int>(
                $"select coalesce(max(sort_order) + 1, 0) from product_image where tenant_id = {db.CurrentTenantId} and product_id = {product}", ct);
            image.Path = key;
            image.SortOrder = next;
            await db.Sql.Insert(image, ct);
            trail.Record(Gallery.Entity, image.Id, RevType.Create, ProductImages.Snapshot(image));
            await write.Commit(ct);
            return null;
        }, ct);
        HttpContext.Response.Headers.Location = Origin.Url(HttpContext.Request).TrimEnd('/') + "/" + image.Id;
        await Send.ResponseAsync(ProductImages.View(image), 201, ct);
    }
}

[BodyName("order")]
public sealed class ImageOrderRequest
{
    public List<Guid>? ImageIds { get; init; }
}

/// <summary>PUT /v1/products/{id}/images/order: the gallery in the order of the ids given (all of them)</summary>
public sealed class OrderProductImages(AppDbContext db, Writes writes, AuditTrail trail)
    : Endpoint<ImageOrderRequest, List<ProductImageResponse>>
{
    public override void Configure()
    {
        Put("/v1/products/{recordId}/images/order");
    }

    public override async Task HandleAsync(ImageOrderRequest r, CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        var wanted = r.ImageIds ?? throw Problem.Invalid("imageIds", "não deve ser nulo").ToException();
        var caller = await this.Caller("products.update");
        var product = await Gallery.Product(this, caller, db, ct);
        await using (var write = await writes.Begin(caller.CompanyId, caller.UserId, ct))
        {
            await Locks.Row(db, "product", product, ct);
            var gallery = await db.Sql.List<ProductImage>($"t.product_id = {product}", ct: ct);
            var changed = new List<ProductImage>();
            if (!gallery.Select(i => i.Id).Order().SequenceEqual(wanted.Order()))
            {
                throw Problem.Invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada.").ToException();
            }
            foreach (var image in gallery)
            {
                var order = Math.Max(wanted.IndexOf(image.Id), 0);
                if (image.SortOrder != order)
                {
                    image.SortOrder = order;
                    trail.Record(Gallery.Entity, image.Id, RevType.Update, ProductImages.Snapshot(image));
                    changed.Add(image);
                }
            }
            await db.Sql.UpdateMany(changed, ct);
            await write.Commit(ct);
        }
        await Send.OkAsync(await Gallery.Of(db, product, ct), ct);
    }
}

/// <summary>DELETE /v1/products/{id}/images/{imageId} (204): the files go after the commit</summary>
public sealed class RemoveProductImage(AppDbContext db, Writes writes, Images images, AuditTrail trail) : EndpointWithoutRequest
{
    public override void Configure()
    {
        Delete("/v1/products/{recordId}/images/{imageId}");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller("products.update");
        var product = Ids.FromPath(HttpContext.Request.RouteValues["recordId"] as string);
        var imageId = Ids.FromPath(HttpContext.Request.RouteValues["imageId"] as string);
        await images.Replace("", null, async _ =>
        {
            await using var write = await writes.Begin(caller.CompanyId, caller.UserId, ct);
            await Locks.Row(db, "product_image", imageId, ct);
            var image = await db.Sql.First<ProductImage>($"t.id = {imageId} and t.product_id = {product}", ct: ct)
                ?? throw Problem.NotFound().ToException();
            await db.Sql.Delete(image, ct);
            trail.Record(Gallery.Entity, image.Id, RevType.Delete, ProductImages.Snapshot(image));
            await write.Commit(ct);
            return image.Path;
        }, ct);
        await Send.NoContentAsync(ct);
    }
}
