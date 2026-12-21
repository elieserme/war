using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Billing;

internal static partial class PaymentNotification
{
    internal sealed record ReconciliationResult(int Checked, int Confirmed, int Unavailable);
    private sealed record Payer(Guid Tenant, Guid Company);

    /// <summary>Registers background reconciliation for pending payment notices.</summary>
    private static void RegisterReconciliation(WebApplicationBuilder builder, IConfiguration config)
    {
        if (!config.GetValue<bool>("Reconciliation:Enabled")) return;
        var tenant = config.GetValue<Guid>("Reconciliation:TenantId");
        var company = config.GetValue<Guid>("Reconciliation:CompanyId");
        if (tenant == Guid.Empty || company == Guid.Empty)
            throw new InvalidOperationException("Missing sandbox reconciliation payer.");
        builder.Services.AddSingleton(new Payer(tenant, company));
        builder.Services.AddHostedService<ReconciliationWorker>();
    }

    /// <summary>Revisits deferred refund notices independently of the incoming provider request.</summary>
    private sealed class ReconciliationWorker(IServiceScopeFactory scopes, ILogger<ReconciliationWorker> log)
        : BackgroundService
    {
        /// <summary>Runs reconciliation passes until shutdown.</summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var offset = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var result = await Reconcile(scope.ServiceProvider, offset, stoppingToken);
                    // Confirmed rows leave the pending set. Advance only past unresolved rows.
                    offset = result.Checked == BatchSize ? offset + result.Checked - result.Confirmed : 0;
                    log.LogInformation("Sandbox payments checked {Checked}, confirmed {Confirmed}, unavailable {Unavailable}",
                        result.Checked, result.Confirmed, result.Unavailable);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    log.LogError("Sandbox reconciliation failed ({Kind}). Retrying next pass.", ex.GetType().Name);
                }
            }
        }
    }

    private const int BatchSize = 25;

    /// <summary>Rechecks unresolved notices against their original payments.</summary>
    internal static async Task<ReconciliationResult> Reconcile(IServiceProvider services, int offset, CancellationToken ct)
    {
        var payer = services.GetRequiredService<Payer>();
        var options = services.GetRequiredService<Options>();
        var session = services.GetRequiredService<CompanySession>();
        var clients = services.GetRequiredService<IHttpClientFactory>();
        var billing = new TenantBilling(session, services.GetRequiredService<TimeProvider>());
        var scope = new CompanyScope(payer.Tenant, payer.Company, options.Actor, Ids.New());
        // Read only unresolved payments in this payer. Close the transaction before any HTTP request.
        var targets = await session.RunAsync(scope, (db, token) => TenantBilling.PendingNotices(db)
            .Where(n => !db.Set<ApprovedPayment>().Any(p => p.InvoiceId == n.InvoiceId))
            .Select(n => new { n.InvoiceId, n.PaymentId }).Distinct()
            .OrderBy(n => n.InvoiceId).ThenBy(n => n.PaymentId)
            .Skip(offset).Take(BatchSize).ToListAsync(token), ct);
        var confirmed = 0;
        var unavailable = 0;
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var (payment, error) = await Lookup(target.PaymentId, options, clients, ct);
            if (error == 503) unavailable++;
            if (payment is not { Status: "approved" } || Verify(payment) is not { Refunded: 0 } verified ||
                verified.Tenant != payer.Tenant || verified.Company != payer.Company || verified.Invoice != target.InvoiceId)
                continue;
            try
            {
                await billing.ApplyApprovedAsync(scope with { CorrelationId = Ids.New() }, target.InvoiceId,
                    "sandbox-recheck:" + target.PaymentId, target.PaymentId, payment.Amount, ct);
                confirmed++;
            }
            catch (PaymentConflict) { /* The existing notice stays available for review. */ }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "23505" })
            {
                // A conflicting provider identifier must never be moved between payers.
            }
        }
        return new(targets.Count, confirmed, unavailable);
    }
}
