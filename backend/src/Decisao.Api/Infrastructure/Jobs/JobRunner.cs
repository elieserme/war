using Decisao.Api.Common.Mail;
using Decisao.Api.Features.SalesOrders;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>
/// The background jobs of every replica (JOBS_ENABLED): the e-mail outbox every 10 s; the
/// cleanup of expired tokens and the expiry of quotes every hour. Advisory locks keep a job
/// to one replica at a time. Each run has a scope (a context) of its own.
/// </summary>
public sealed class JobRunner(IServiceScopeFactory scopes, ILogger<JobRunner> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        Every(TimeSpan.FromSeconds(10), "E-mail outbox", (services, ct) =>
            MailSender.SendPending(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<IMailer>(), log, ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Cleanup", (services, ct) => Cleanup.Run(services.GetRequiredService<AppDbContext>(), ct), stoppingToken),
        Every(TimeSpan.FromHours(1), "Quote expiry", (services, ct) =>
            QuoteExpiry.Run(services.GetRequiredService<AppDbContext>(), ct), stoppingToken));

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
