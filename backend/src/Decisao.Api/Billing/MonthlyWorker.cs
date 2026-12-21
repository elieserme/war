namespace Decisao.Api.Billing;

internal sealed class MonthlyBatchException(int failed, int issued)
    : Exception($"Monthly billing failed for {failed} payer(s), issued {issued} invoice(s).")
{
    internal int Failed => failed;
    internal int Issued => issued;
}

internal sealed class MonthlyWorker(Func<CancellationToken, Task<int>> run, ILogger<MonthlyWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Tick(stoppingToken);
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }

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
