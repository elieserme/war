namespace Decisao.Api.Features.Health;

public sealed record HealthCheck(string Name, string Status);

public sealed record HealthResponse(string Status, IReadOnlyList<HealthCheck> Checks);
