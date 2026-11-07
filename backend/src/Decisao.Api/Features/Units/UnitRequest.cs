using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Units;

[BodyName("entity")]
public sealed class UnitRequest : IHasId
{
    private readonly string? code;

    public Guid? Id { get; init; }

    /// <summary>'UN', 'KG': kept in upper case</summary>
    public string? Code { get => code; init => code = value?.Trim().ToUpperInvariant(); }

    public string? Description { get; init; }

    /// <summary>Decimal places of the quantities in this unit</summary>
    public short Decimals { get; init; }
}
