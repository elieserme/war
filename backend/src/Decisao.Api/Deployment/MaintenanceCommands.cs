using Decisao.Api.Billing;
using Decisao.Infrastructure;
using Npgsql;

namespace Decisao.Api.Deployment;

internal static class MaintenanceCommands
{
    internal static async Task<bool> TryRun(string[] args)
    {
        // Maintenance commands exit before the web host starts. Keep database setup out of normal API startup.
        if (args is ["migrate"])
        {
            await DatabaseSetup.Run();
            return true;
        }
        if (args is ["healthcheck"])
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var response = await client.GetAsync("http://127.0.0.1:8080/health/ready");
            Environment.ExitCode = response.IsSuccessStatusCode ? 0 : 1;
            return true;
        }
        // The scheduler and the one-shot command share billing logic but have different host lifetimes.
        if (args is ["billing-monthly-worker"] or ["billing-monthly"])
        {
            var billing = Host.CreateApplicationBuilder();
            var actor = billing.Configuration.GetValue<Guid>("Billing:Monthly:ActorId");
            if (actor == Guid.Empty) throw new InvalidOperationException("Missing monthly billing actor.");
            billing.Services.AddPersistence(billing.Configuration.GetConnectionString("App"));
            billing.Services.AddHostedService(sp => new MonthlyWorker(
                ct => MonthlyBilling.Run(sp.GetRequiredService<NpgsqlDataSource>(), actor, ct),
                sp.GetRequiredService<ILogger<MonthlyWorker>>()));
            using var host = billing.Build();
            if (args[0] == "billing-monthly-worker") await host.RunAsync();
            else await MonthlyBilling.Run(host.Services.GetRequiredService<NpgsqlDataSource>(), actor);
            return true;
        }
        return false;
    }
}
