namespace Decisao.Api.Billing;

/// <summary>Carries both failed payer and successful issuance counts so partial progress remains observable.</summary>
internal sealed class MonthlyBatchException(int failed, int issued)
    : Exception($"Monthly billing failed for {failed} payer(s), issued {issued} invoice(s).")
{
    internal int Failed => failed;
    internal int Issued => issued;
}

/// <summary>Invokes the billing delegate on startup and waits one minute between passes.</summary>
internal sealed class MonthlyWorker(Func<CancellationToken, Task<int>> run, ILogger<MonthlyWorker> log)
    : BackgroundService
{
    /// <summary>Schedules recurring billing passes until the host requests shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Tick(stoppingToken);
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

    /// <summary>Processes one pass over the currently eligible billing scopes.</summary>
    internal async Task Tick(CancellationToken ct)
    {
        try
        {
            var count = await run(ct);
            log.LogInformation("Monthly billing completed. Invoices issued {Count}", count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (MonthlyBatchException batch)
        {
            log.LogError("Monthly billing incomplete. Failed payers {Failed}, issued {Issued}. Retrying next pass.",
                batch.Failed, batch.Issued);
        }
        catch (Exception ex)
        {
            log.LogError("Monthly billing unavailable ({Kind}). Retrying next pass.", ex.GetType().Name);
        }
    }
}
