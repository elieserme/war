using FastEndpoints;

namespace Decisao.Api.Features.Health;

/// <summary>GET /health/live: UP without asking anything (the HEALTHCHECK of the image)</summary>
public sealed class LiveEndpoint : EndpointWithoutRequest<HealthResponse>
{
    public override void Configure()
    {
        Get("/health/live");
    }

    public override Task HandleAsync(CancellationToken ct) => Send.OkAsync(new HealthResponse("UP", []), ct);
}
