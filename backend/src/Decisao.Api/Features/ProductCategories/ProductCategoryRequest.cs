using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.ProductCategories;

/// <summary>A category of products, in a tree of at most 3 levels (03 §5)</summary>
[BodyName("entity")]
public sealed class ProductCategoryRequest : IHasId
{
    private readonly string? slug;

    public Guid? Id { get; init; }
    public Guid? ParentId { get; init; }
    public string? Name { get; init; }

    /// <summary>From the name when not given: 'Peças e Acessórios' -> 'pecas-e-acessorios'</summary>
    public string? Slug { get => slug; init => slug = string.IsNullOrWhiteSpace(value) ? null : value; }

    public string? Description { get; init; }
    public int SortOrder { get; init; }
    public bool Active { get; init; } = true;
}
