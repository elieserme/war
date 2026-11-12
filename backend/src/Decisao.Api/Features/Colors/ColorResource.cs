using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Colors;

/// <summary>The colors of the products (03 §5)</summary>
public sealed class ColorResource : CrudResource<Color, ColorRequest, ColorResponse>
{
    public override string Route => "/v1/colors";
    public override string Entity => "Color";
    public override string Permission => "colors";

    protected override IEnumerable<ResourceField<Color>> ListFields =>
    [
        ResourceField<Color>.Of("name", e => e.Name),
        ResourceField<Color>.Of("rgb", e => e.Rgb),
    ];

    public override ColorResponse ToResponse(Color e) => new(e.Id, e.Name, e.Rgb);

    public override void Apply(ColorRequest r, Color e, CrudContext context)
    {
        e.Name = r.Name!;
        e.Rgb = r.Rgb;
    }
}
