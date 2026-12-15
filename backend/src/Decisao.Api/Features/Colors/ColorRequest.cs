using Decisao.Api.Common.Crud;

namespace Decisao.Api.Features.Colors;

/// <summary>The body of POST and PUT /v1/colors</summary>
[Decisao.Api.Common.Http.BodyName("entity")]
public sealed class ColorRequest : IHasId
{
    private readonly string? name;

    public Guid? Id { get; init; }

    /// <summary>Kept in upper case</summary>
    public string? Name { get => name; init => name = value?.ToUpperInvariant(); }

    /// <summary>#rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it</summary>
    public string? Rgb { get; init; }
}
