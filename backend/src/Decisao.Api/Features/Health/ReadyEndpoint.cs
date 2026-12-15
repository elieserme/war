using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Health;

/// <summary>The checks of /health and /health/ready</summary>
public static class Checks
{
    public const string DatabaseName = "Database connections health check";
    public const string StorageName = "Storage health check";

    /// <summary>select 1 in the database, in at most 5 seconds</summary>
    public static async Task<string> Database(AppDbContext db, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await db.Database.ExecuteSqlRawAsync("select 1", timeout.Token);
            return "UP";
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return "DOWN";
        }
    }
}

/// <summary>
/// Whether the bucket answers, asked at most every 30 seconds (in at most 3), for /health
/// </summary>
public sealed class StorageHealth(IObjectStorage storage, ILogger<StorageHealth> log)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private DateTime at = DateTime.MinValue;
    private bool up = true;

    public async Task<string> Status()
    {
        await gate.WaitAsync();
        try
        {
            if (DateTime.UtcNow - at >= TimeSpan.FromSeconds(30))
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await storage.Ping(timeout.Token);
                    up = true;
                }
                catch (Exception e)
                {
                    up = false;
                    log.LogWarning("storage health check: {Error}", e.Message);
                }
                at = DateTime.UtcNow;
            }
            return up ? "UP" : "DOWN";
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>
/// GET /health/ready: select 1 in the database; 503 DOWN when it fails. It decides whether the
/// replica gets requests, so the storage is not asked here: most routes work without it.
/// </summary>
public sealed class ReadyEndpoint(AppDbContext db) : EndpointWithoutRequest<HealthResponse>
{
    public override void Configure()
    {
        Get("/health/ready");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var status = await Checks.Database(db, ct);
        await Send.ResponseAsync(new HealthResponse(status, [new HealthCheck(Checks.DatabaseName, status)]),
            status == "UP" ? 200 : 503, ct);
    }
}

/// <summary>
/// GET /health: the database and the storage (the bucket answering); 503 DOWN when one fails.
/// A storage outage is shown here, for monitoring, without taking the replica out of the rotation.
/// </summary>
public sealed class HealthEndpoint(AppDbContext db, StorageHealth storage) : EndpointWithoutRequest<HealthResponse>
{
    public override void Configure()
    {
        Get("/health");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var (database, files) = (await Checks.Database(db, ct), await storage.Status());
        var status = database == "UP" && files == "UP" ? "UP" : "DOWN";
        await Send.ResponseAsync(new HealthResponse(status,
            [new HealthCheck(Checks.DatabaseName, database), new HealthCheck(Checks.StorageName, files)]),
            status == "UP" ? 200 : 503, ct);
    }
}
