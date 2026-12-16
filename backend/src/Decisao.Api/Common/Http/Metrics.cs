using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;

namespace Decisao.Api.Common.Http;

/// <summary>
/// The metrics of the process (02 §13) in the text format of Prometheus, served at /metrics on a
/// listener of their own (METRICS_ADDR), never on the public port: the requests by route pattern
/// and status class, their durations, the pool of the database (the instruments of Npgsql) and
/// the .NET runtime. Kept without a dependency: a few counters and one histogram.
/// </summary>
public sealed class Metrics
{
    /// <summary>The upper bounds, in seconds, of the histogram of the requests</summary>
    private static readonly double[] DurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    private sealed class Series
    {
        public readonly long[] Statuses = new long[6]; // by the first digit of the status: 1xx..5xx
        public readonly long[] Buckets = new long[DurationBuckets.Length];
        public long Count;
        public long SumTicks;
    }

    /// <summary>The metrics of this process, of every API it builds</summary>
    public static readonly Metrics Process = new();

    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private readonly ConcurrentDictionary<(string Method, string Route), Series> routes = new();
    private long inFlight;

    /// <summary>
    /// Counts a finished request; the route is the pattern (/v1/stores/{id}), never the path, so
    /// the series stay few
    /// </summary>
    public void Observe(string method, string? route, int status, TimeSpan took)
    {
        var series = routes.GetOrAdd((method, string.IsNullOrEmpty(route) ? "unmatched" : route), _ => new Series());
        var kind = status / 100;
        Interlocked.Increment(ref series.Statuses[kind is < 1 or > 5 ? 0 : kind]);
        var seconds = took.TotalSeconds;
        for (var i = 0; i < DurationBuckets.Length; i++)
        {
            if (seconds <= DurationBuckets[i])
            {
                Interlocked.Increment(ref series.Buckets[i]);
            }
        }
        Interlocked.Increment(ref series.Count);
        Interlocked.Add(ref series.SumTicks, took.Ticks);
    }

    public long CountOf(string method, string route) =>
        routes.TryGetValue((method, route), out var series) ? Interlocked.Read(ref series.Count) : 0;

    private static string Label(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");

    private static string Number(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    public string Text()
    {
        var w = new StringBuilder();
        void Line(string line) => w.Append(line).Append('\n');
        var keys = routes.Keys.OrderBy(k => k.Route, StringComparer.Ordinal).ThenBy(k => k.Method, StringComparer.Ordinal).ToList();
        Line("# HELP http_requests_total Requests answered, by route pattern and status class.");
        Line("# TYPE http_requests_total counter");
        foreach (var k in keys)
        {
            var s = routes[k];
            for (var kind = 0; kind < s.Statuses.Length; kind++)
            {
                if (Interlocked.Read(ref s.Statuses[kind]) is > 0 and var n)
                {
                    var status = kind > 0 ? kind + "xx" : "other";
                    Line($"http_requests_total{{method=\"{Label(k.Method)}\",route=\"{Label(k.Route)}\",status=\"{status}\"}} {n}");
                }
            }
        }
        Line("# HELP http_request_duration_seconds Time to answer a request.");
        Line("# TYPE http_request_duration_seconds histogram");
        foreach (var k in keys)
        {
            var s = routes[k];
            var labels = $"method=\"{Label(k.Method)}\",route=\"{Label(k.Route)}\"";
            for (var i = 0; i < DurationBuckets.Length; i++)
            {
                Line($"http_request_duration_seconds_bucket{{{labels},le=\"{Number(DurationBuckets[i])}\"}} {Interlocked.Read(ref s.Buckets[i])}");
            }
            var count = Interlocked.Read(ref s.Count);
            Line($"http_request_duration_seconds_bucket{{{labels},le=\"+Inf\"}} {count}");
            Line($"http_request_duration_seconds_sum{{{labels}}} {Number(TimeSpan.FromTicks(Interlocked.Read(ref s.SumTicks)).TotalSeconds)}");
            Line($"http_request_duration_seconds_count{{{labels}}} {count}");
        }
        void Gauge(string name, string help, string value) => Line($"# HELP {name} {help}\n# TYPE {name} gauge\n{name} {value}");
        void Counter(string name, string help, string value) => Line($"# HELP {name} {help}\n# TYPE {name} counter\n{name} {value}");
        static string Int(long v) => v.ToString(CultureInfo.InvariantCulture);
        Gauge("http_requests_in_flight", "Requests being answered.", Int(Interlocked.Read(ref inFlight)));
        Pool(w);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Gauge("dotnet_threadpool_threads", "Threads of the thread pool.", Int(ThreadPool.ThreadCount));
        Gauge("dotnet_threadpool_queue_length", "Work items waiting for a thread.", Int(ThreadPool.PendingWorkItemCount));
        Gauge("dotnet_gc_heap_size_bytes", "Bytes of the managed heap in use.", Int(GC.GetTotalMemory(false)));
        Gauge("process_working_set_bytes", "Bytes of memory of the process.", Int(process.WorkingSet64));
        Counter("dotnet_gc_collections_total", "Garbage collections.", Int(GC.CollectionCount(0)));
        Gauge("process_start_time_seconds", "When the process started, in seconds since the epoch.", Int(started.ToUnixTimeSeconds()));
        return w.ToString();
    }

    // The pool of the database, as Npgsql measures it (its observable instruments of the
    // connections: in use, idle and the most the pool opens), named npgsql_…
    private static void Pool(StringBuilder w)
    {
        var values = new SortedDictionary<string, long>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "Npgsql" && instrument.IsObservable && instrument.Name.Contains("connection"))
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        void Measured<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
            where T : struct
        {
            var state_ = "";
            foreach (var tag in tags)
            {
                if (tag.Key.EndsWith("state", StringComparison.Ordinal))
                {
                    state_ = $"{{state=\"{Label(tag.Value?.ToString() ?? "")}\"}}";
                }
            }
            var name = "npgsql_" + instrument.Name.Replace('.', '_').Replace('-', '_') + state_;
            // The pools of every data source of the process, added
            values[name] = values.GetValueOrDefault(name) + Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }
        listener.SetMeasurementEventCallback<int>(Measured);
        listener.SetMeasurementEventCallback<long>(Measured);
        listener.Start();
        listener.RecordObservableInstruments();
        foreach (var family in values.GroupBy(v => v.Key.Split('{')[0], StringComparer.Ordinal))
        {
            w.Append($"# HELP {family.Key} Connections of the pool of the database (Npgsql).\n# TYPE {family.Key} gauge\n");
            foreach (var (name, value) in family)
            {
                w.Append(name).Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }
    }

    /// <summary>The middleware that observes every request, the outermost</summary>
    public static IApplicationBuilder Use(IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var start = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref Process.inFlight);
        try
        {
            await next(context);
        }
        finally
        {
            Interlocked.Decrement(ref Process.inFlight);
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            Process.Observe(context.Request.Method, route, context.Response.StatusCode, Stopwatch.GetElapsedTime(start));
        }
    });

    /// <summary>
    /// Serves /metrics on addr (METRICS_ADDR, e.g. 127.0.0.1:9090 or the internal network) until
    /// the API stops; addr empty serves nothing
    /// </summary>
    public static async Task Serve(string addr, IHostApplicationLifetime lifetime, ILogger log)
    {
        if (addr.Length == 0)
        {
            return;
        }
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://" + (addr.StartsWith(':') ? "0.0.0.0" + addr : addr));
        var metrics = builder.Build();
        // A RequestDelegate, not a lambda bound by reflection (Native AOT)
        metrics.MapGet("/metrics", context =>
            Results.Text(Process.Text(), "text/plain; version=0.0.4; charset=utf-8").ExecuteAsync(context));
        await metrics.StartAsync();
        log.LogInformation("Metrics addr={Addr}", addr);
        lifetime.ApplicationStopping.Register(() => metrics.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
    }
}
