namespace Decisao.Api.Features.CostCenters;

public sealed record CostCenterResponse(Guid Id, string? Code, string Name, bool Active);
