using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Health;

public sealed record HealthCheckItem(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("status")] string Status);

public sealed record HealthResponse(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("checks")] HealthCheckItem[] Checks);

public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/health").WithTags("Health");

        group.MapGet("/live", () =>
            Results.Ok(new HealthResponse("UP", [])))
            .WithSummary("Liveness probe");

        group.MapGet("/ready", async (NpgsqlDataSource dataSource, CancellationToken ct) =>
        {
            var dbUp = await PingDatabaseAsync(dataSource, ct);
            var status = dbUp ? "UP" : "DOWN";
            var response = new HealthResponse(status, [new HealthCheckItem("Database connections health check", status)]);
            return dbUp
                ? Results.Ok(response)
                : Results.Json(response, AppJsonContext.Default.HealthResponse, statusCode: StatusCodes.Status503ServiceUnavailable);
        }).WithSummary("Readiness probe");

        group.MapGet("", async (NpgsqlDataSource dataSource, IFileStorage storage, FiscalWorkerClient fiscalWorker, CancellationToken ct) =>
        {
            var dbUp = await PingDatabaseAsync(dataSource, ct);
            var storageUp = await storage.PingAsync(ct);
            var workerUp = await fiscalWorker.PingAsync(ct);

            var dbStatus = dbUp ? "UP" : "DOWN";
            var storageStatus = storageUp ? "UP" : "DOWN";
            var workerStatus = workerUp ? "UP" : "DEGRADED";
            var overall = dbUp && storageUp ? "UP" : "DOWN";

            var response = new HealthResponse(overall, [
                new HealthCheckItem("Database connections health check", dbStatus),
                new HealthCheckItem("Storage health check", storageStatus),
                new HealthCheckItem("Local NF-e/NFC-e fiscal worker health check", workerStatus)
            ]);

            return overall == "UP"
                ? Results.Ok(response)
                : Results.Json(response, AppJsonContext.Default.HealthResponse, statusCode: StatusCodes.Status503ServiceUnavailable);
        }).WithSummary("Full health check");
    }

    private static async Task<bool> PingDatabaseAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await using var cmd = dataSource.CreateCommand("select 1");
            await cmd.ExecuteScalarAsync(timeoutCts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
