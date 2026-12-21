namespace Decisao.Api.Features.ProductCategories;

public sealed record ProductCategoryResponse(Guid Id, Guid? ParentId, string Name, string Slug, string? Description,
    int SortOrder, bool Active, string? ImageUrl, string? ImageThumbUrl);

/// <summary>A category as the history keeps it (with the key of its image)</summary>
public sealed record ProductCategorySnapshot(Guid Id, Guid? ParentId, string Name, string Slug, string? Description,
    string? ImagePath, int SortOrder, bool Active);

/// <summary>A category of the tree with the ones below it</summary>
public sealed record CategoryNode(ProductCategoryResponse Data, IReadOnlyList<CategoryNode> Children);
