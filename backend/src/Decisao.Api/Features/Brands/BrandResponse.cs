namespace Decisao.Api.Features.Brands;

public sealed record BrandModelResponse(Guid Id, string Name);

public sealed record BrandResponse(Guid Id, string Name, IReadOnlyList<BrandModelResponse> Models);
