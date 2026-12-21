using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using Decisao.Infrastructure;
using Npgsql;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPersistence(builder.Configuration.GetConnectionString("App"));
builder.Services.AddHostedService<StartupProbe>();
if (builder.Configuration.GetValue<bool>("Fiscal:EnableSpHomologation") ||
    builder.Configuration.GetValue<bool>("Fiscal:EnableHomologation"))
{
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<ISefazTransport, NfeTransport>();
    builder.Services.AddScoped<FiscalQueue>();
    if (builder.Configuration.GetValue<bool>("Fiscal:EnableSefinRestricted"))
    {
        builder.Services.AddSingleton<ISefinTransport,NfeTransport>();
        builder.Services.AddScoped<SefinQueue>();
    }
    builder.Services.AddHostedService<FiscalWorker>();
}
if (builder.Configuration.GetValue<bool>("ReferenceMonitor:Enabled"))
    builder.Services.AddHostedService<ReferenceWorker>();
var alerts=FiscalAlertSettings.Read(builder.Configuration);
builder.Services.AddSingleton(alerts);
if (alerts.Targets.Length>0) builder.Services.AddHostedService<FiscalAlertWorker>();
if (builder.Configuration.GetValue<bool>("Mail:Enabled"))
{
    builder.Services.AddSingleton<MailQueue>();
    builder.Services.AddHostedService<MailWorker>();
}
await builder.Build().RunAsync();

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
