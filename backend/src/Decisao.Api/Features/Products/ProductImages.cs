using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Storage;

namespace Decisao.Api.Features.Products;

/// <summary>An image of the gallery of a product (the main image is Product.imagePath)</summary>
public sealed record ProductImageResponse(Guid Id, Guid ProductId, string? AltText, int SortOrder, string? Url, string? ThumbUrl);

public sealed record ProductImageSnapshot(Guid Id, Guid ProductId, string? Path, string? AltText, int SortOrder);

public static class ProductImages
{
    public static ProductImageSnapshot Snapshot(ProductImage i) => new(i.Id, i.ProductId, i.Path, i.AltText, i.SortOrder);

    public static ProductImageResponse View(ProductImage i) =>
        new(i.Id, i.ProductId, i.AltText, i.SortOrder, ImageUrls.Current?.Url(i.Path), ImageUrls.Current?.ThumbnailUrl(i.Path));
}
