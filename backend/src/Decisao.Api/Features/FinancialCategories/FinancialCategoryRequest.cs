using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.FinancialCategories;

/// <summary>A category of the chart of accounts</summary>
[BodyName("entity")]
public sealed class FinancialCategoryRequest : IHasId
{
    public Guid? Id { get; init; }

    /// <summary>Of the same kind; checked by the API</summary>
    public Guid? ParentId { get; init; }

    /// <summary>'1.01'</summary>
    public string? Code { get; init; }

    public string? Name { get; init; }

    /// <summary>income or expense</summary>
    public string? Kind { get; init; }

    public string? DreGroup { get; init; }
    public bool Active { get; init; } = true;
}
