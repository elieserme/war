using Npgsql;

namespace Decisao.Api.Deployment;

internal static class HealthRoutes
{
    internal static void MapHealthRoutes(this WebApplication app)
    {
        var health = app.MapGroup("/health").AllowAnonymous();
        health.MapGet("/live", () => Results.Ok());
        health.MapGet("/ready", Ready);
    }

    // Readiness also requires schema access, even on an empty database.
    private static async Task<IResult> Ready(NpgsqlDataSource source, CancellationToken ct)
    {
        try
        {
            await using var cmd = source.CreateCommand("SELECT 1 FROM organization.store LIMIT 0");
            await cmd.ExecuteNonQueryAsync(ct);
            return Results.Ok();
        }
        catch (NpgsqlException)
        {
            return Results.StatusCode(503);
        }
    }
}
