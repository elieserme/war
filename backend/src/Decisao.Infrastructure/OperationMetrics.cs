using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Decisao.Infrastructure;

/// <summary>Process-wide instruments. Only bounded operation names and outcomes belong in tags.</summary>
internal static class OperationMetrics
{
    private static readonly Meter Meter = new("Decisao.Backend");
    private static readonly Counter<long> Operations = Meter.CreateCounter<long>("decisao.operations", "{operation}");
    private static readonly Histogram<double> Duration = Meter.CreateHistogram<double>("decisao.operation.duration", "s");
    private static readonly Counter<long> Failures = Meter.CreateCounter<long>("decisao.failures", "{failure}");

    internal static void Record(string operation, string outcome, long started)
    {
        var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        TagList tags = new() { { "operation", operation }, { "outcome", outcome } };
        Operations.Add(1, tags);
        Duration.Record(seconds, tags);
        if (outcome is "error" or "5xx") Failures.Add(1, tags);
    }

    internal enum QueueResult { Idle, Processed, Deferred, Suppressed }

    internal static async Task<bool> Poll(string queue, Func<Task<QueueResult>> execute, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            var result = await execute();
            outcome = result switch
            {
                QueueResult.Idle => "idle",
                QueueResult.Deferred => "deferred",
                QueueResult.Suppressed => "suppressed",
                _ => "processed"
            };
            return result != QueueResult.Idle;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally { Record(queue, outcome, started); }
    }
}
