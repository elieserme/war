using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Brands;

public sealed class BrandModelRequest : IChildRequest
{
    private readonly string? name;

    public Guid? Id { get; init; }

    public string? Name { get => name; init => name = value?.ToUpperInvariant(); }
}

[BodyName("entity")]
public sealed class BrandRequest : IHasId
{
    private readonly string? name;

    public Guid? Id { get; init; }

    public string? Name { get => name; init => name = value?.ToUpperInvariant(); }

    /// <summary>The models of the brand (replaced as sent)</summary>
    public List<BrandModelRequest>? Models { get; init; }
}
