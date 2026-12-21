using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;

namespace Decisao.Api.Features.Warehouses;

[BodyName("entity")]
public sealed class WarehouseRequest : IHasId
{
    private readonly string? code;

    public Guid? Id { get; init; }

    public Guid? StoreId { get; init; }

    /// <summary>Kept in upper case</summary>
    public string? Code { get => code; init => code = value?.Trim().ToUpperInvariant(); }

    public string? Name { get; init; }

    /// <summary>Setting a default unsets the previous one of the store</summary>
    public bool IsDefault { get; init; }

    /// <summary>Sales may take from it</summary>
    public bool AllowSale { get; init; } = true;

    public bool Active { get; init; } = true;
}
