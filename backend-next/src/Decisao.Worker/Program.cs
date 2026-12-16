using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Decisao.Infrastructure;
using Npgsql;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("App"));
builder.Services.AddHostedService<StartupProbe>();
await builder.Build().RunAsync();

// Only checks storage readiness. Business queues are introduced in the next increments.
internal sealed class StartupProbe(NpgsqlDataSource source, ILogger<StartupProbe> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        await using var cmd = source.CreateCommand("SELECT 1 FROM audit.revision LIMIT 0");
        await cmd.ExecuteNonQueryAsync(ct);
        logger.LogInformation("Worker storage ready");
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
