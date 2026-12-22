using System.Diagnostics;
using Decisao.Infrastructure;

namespace Decisao.Api;

internal static class RequestMetrics
{
    internal static async Task Measure(HttpContext context, RequestDelegate next)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = "error";
        try
        {
            await next(context);
            outcome = (context.Response.StatusCode / 100) switch
            {
                2 => "2xx", 3 => "3xx", 4 => "4xx", 5 => "5xx", _ => "other"
            };
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            outcome = "cancelled";
            throw;
        }
        finally { OperationMetrics.Record("http", outcome, started); }
    }
}
