using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Health;

/// <summary>GET /health and /health/ready: select 1 in the database; 503 DOWN when it fails</summary>
public sealed class ReadyEndpoint(AppDbContext db) : EndpointWithoutRequest<HealthResponse>
{
    public override void Configure()
    {
        Get("/health", "/health/ready");
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var status = "UP";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await db.Database.ExecuteSqlRawAsync("select 1", timeout.Token);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            status = "DOWN";
        }
        var body = new HealthResponse(status, [new HealthCheck("Database connections health check", status)]);
        await Send.ResponseAsync(body, status == "UP" ? 200 : 503, ct);
    }
}
