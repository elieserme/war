using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

/// <summary>Dedicated PostgreSQL LISTEN connection forwarding decisao_sync notifications to <see cref="Changes"/>.</summary>
public sealed class ChangeListener(Changes changes, AppSettings settings, ILogger<ChangeListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var registration = stoppingToken.Register(changes.Close);
        var again = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(again, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Sync events: listening again");
            }
            again = true;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ListenAsync(bool again, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(settings.BuildNpgsqlConnectionString())
        {
            Pooling = false,
            KeepAlive = 30
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        connection.Notification += (_, e) =>
        {
            var cut = e.Payload.IndexOf('|');
            if (cut > 0)
                changes.Deliver(e.Payload[..cut], e.Payload[(cut + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries));
        };
        await connection.Sql("listen " + SyncedTables.Channel).ExecuteAsync([], ct);

        if (again)
            changes.Deliver(string.Empty, [SyncedTables.All]);

        changes.Heard();
        while (true)
            await connection.WaitAsync(ct);
    }
}
