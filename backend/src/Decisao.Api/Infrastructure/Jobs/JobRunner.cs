using Decisao.Api.Common.Mail;
using Decisao.Api.Features.SalesOrders;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>
/// The background jobs of every replica (JOBS_ENABLED): the e-mail outbox every 10 s; the
/// cleanup of expired tokens, the expiry of quotes, the invoices (docs/10 §3.4) and the retention of inactive companies
/// (TENANT_RETENTION_ENABLED) every hour. Advisory locks keep a job
/// to one replica at a time. Each run has a scope (a context) of its own.
/// </summary>
public sealed class JobRunner(IServiceScopeFactory scopes, Decisao.Api.Common.Settings.AppSettings settings, ILogger<JobRunner> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        Every(TimeSpan.FromSeconds(10), "E-mail outbox", (services, ct) =>
            MailSender.SendPending(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<IMailer>(), log, ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Cleanup", (services, ct) => Cleanup.Run(services.GetRequiredService<AppDbContext>(), ct), stoppingToken),
        // Daily, and at each start of the process: the lock keeps the replicas from running it twice
        Every(TimeSpan.FromHours(24), "Storage cleanup", (services, ct) => StorageCleanup.Run(services.GetRequiredService<AppDbContext>(),
            services.GetRequiredService<Storage.IObjectStorage>(), services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StorageCleanup)),
            Common.Clock.Now(), ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Quote expiry", (services, ct) =>
            QuoteExpiry.Run(services.GetRequiredService<AppDbContext>(), ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Billing", (services, ct) => Features.Billing.Invoices.Run(services.GetRequiredService<AppDbContext>(),
            settings, services.GetRequiredService<Common.Security.AccessCache>(), log, Common.Clock.Now(), ct), stoppingToken),
        Every(TimeSpan.FromSeconds(30), "Fiscal documents", (services, ct) =>
            Features.Fiscal.FiscalJobs.Poll(services, Common.Clock.Now(), ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Fiscal certificates", (services, ct) => Features.Fiscal.FiscalJobs.Certificates(
            services.GetRequiredService<AppDbContext>(), settings, Common.Clock.Now(), ct), stoppingToken),
        settings.TenantRetentionEnabled
            ? Every(TimeSpan.FromHours(1), "Company retention", (services, ct) =>
                services.GetRequiredService<Retention>().Run(Common.Clock.Now(), ct), stoppingToken)
            : Task.CompletedTask);

    private async Task Every(TimeSpan period, string name, Func<IServiceProvider, CancellationToken, Task> job, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(period);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await job(scope.ServiceProvider, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogWarning(e, "{Job} failed", name);
            }
        }
        while (await WaitNext(timer, ct));
    }

    private static async Task<bool> WaitNext(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
