namespace Decisao.Api.Features.Products;

/// <summary>POST /v1/products/bulk-price: percent is price × (1 + value/100); fixed is price + value (value may be negative)</summary>
public sealed class BulkPriceRequest
{
    public List<Guid>? ProductIds { get; init; }
    public Guid? CategoryId { get; init; }
    public string? Mode { get; init; }
    public decimal? Value { get; init; }
}

public sealed record BulkPriceResponse(int Updated);
