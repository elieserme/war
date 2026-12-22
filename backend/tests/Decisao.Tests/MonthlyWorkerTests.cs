using Decisao.Api.Billing;
using Decisao.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace Decisao.Tests;

public sealed class MonthlyWorkerTests
{
    /// <summary>Checks immediate processing and cancellation during the polling delay.</summary>
    [Fact]
    public async Task MonthlyWorkerRunsImmediatelyAndStopsDuringWait()
    {
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        using var worker = new MonthlyWorker(_ => {
            Interlocked.Increment(ref runs);
            first.TrySetResult();
            return Task.FromResult(0);
        }, NullLogger<MonthlyWorker>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(timeout.Token);
        try { await first.Task.WaitAsync(timeout.Token); }
        finally { await worker.StopAsync(timeout.Token); }
        Assert.Equal(1, runs);
    }

    /// <summary>Checks that successful payers are skipped when retrying partial work.</summary>
    [Fact]
    public async Task MonthlyWorkerRetriesOnlyUnfinishedPayers()
    {
        var pending = Enumerable.Range(0, 3).Select(_ =>
            new CompanyScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid())).ToList();
        var broken = pending[1];
        var attempts = new List<CompanyScope>();
        var worker = new MonthlyWorker(ct => MonthlyBilling.RunScopes(pending.ToArray(), (scope, _) =>
        {
            attempts.Add(scope);
            if (scope == broken && attempts.Count == 2) throw new NpgsqlException("simulated");
            pending.Remove(scope);
            return Task.FromResult(1);
        }, ct), NullLogger<MonthlyWorker>.Instance);
        await worker.Tick(default);
        Assert.Equal(3, attempts.Count);
        Assert.Equal(broken, Assert.Single(pending));
        await worker.Tick(default);
        Assert.Empty(pending);
        Assert.Equal(broken, attempts[3]);
        await worker.Tick(default);
        Assert.Equal(4, attempts.Count);
    }

    /// <summary>Ensures cancellation prevents starting work for the next payer.</summary>
    [Fact]
    public async Task MonthlyWorkerStopsBeforeStartingAnotherPayer()
    {
        using var stop = new CancellationTokenSource();
        var scope = new CompanyScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var processed = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MonthlyBilling.RunScopes([scope, scope], (_, _) => {
                processed++;
                stop.Cancel();
                return Task.FromResult(1);
            }, stop.Token));
        Assert.Equal(1, processed);
    }

    /// <summary>Checks that the command reports incomplete billing work.</summary>
    [Fact]
    public async Task MonthlyCommandReportsPartialFailure()
    {
        var scope = new CompanyScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var error = await Assert.ThrowsAsync<MonthlyBatchException>(() =>
            MonthlyBilling.RunScopes([scope], (_, _) => throw new TimeoutException(), default));
        Assert.Equal(1, error.Failed);
        Assert.Equal(0, error.Issued);
    }
}
