using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Decisao.Core.Api.Infrastructure.Http;

public static class Compression
{
    public static readonly string[] Encodings = ["zstd", "br", "gzip"];

    public static string? Choose(StringValues acceptEncoding, IReadOnlyList<string> encodings)
    {
        if (!StringWithQualityHeaderValue.TryParseList(acceptEncoding, out var accepted))
            return null;

        string? best = null;
        var bestQuality = 0.0;
        foreach (var encoding in encodings)
        {
            double? quality = null;
            foreach (var value in accepted)
            {
                if (value.Value.Equals(encoding, StringComparison.OrdinalIgnoreCase))
                {
                    quality = value.Quality ?? 1.0;
                    break;
                }
                if (value.Value == "*")
                    quality ??= value.Quality ?? 1.0;
            }
            if (quality > bestQuality)
            {
                best = encoding;
                bestQuality = quality.Value;
            }
        }
        return best;
    }
}

public sealed class ZstdCompressionProvider : ICompressionProvider
{
    public const int Level = 1;
    public string EncodingName => "zstd";
    public bool SupportsFlush => true;
    public Stream CreateStream(Stream outputStream) => new ZstdSharp.CompressionStream(outputStream, Level, leaveOpen: true);
}

/// <summary>
/// Built-in Zstd + Brotli + Gzip response compression and Prometheus /metrics listener (METRICS_ADDR).
/// Zero reflection, 100% Native AOT compatible.
/// </summary>
public static class CoreCompressionAndMetrics
{
    public static IServiceCollection AddCoreCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<ZstdCompressionProvider>();
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                ["application/problem+json", "text/csv", "image/svg+xml"]);
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }
}

public sealed class CoreMetrics
{
    private static readonly double[] DurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10];

    private sealed class Series
    {
        public readonly long[] Statuses = new long[6];
        public readonly long[] Buckets = new long[DurationBuckets.Length + 1];
        public long SumTicks;
    }

    public static readonly CoreMetrics Process = new();

    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly ConcurrentDictionary<(string Method, string Route), Series> _routes = new();
    private long _inFlight;

    public void Observe(string method, string? route, int status, TimeSpan took)
    {
        var series = _routes.GetOrAdd((method, string.IsNullOrEmpty(route) ? "unmatched" : route), _ => new Series());
        var kind = status / 100;
        Interlocked.Increment(ref series.Statuses[kind is < 1 or > 5 ? 0 : kind]);
        var seconds = took.TotalSeconds;
        var bucket = 0;
        while (bucket < DurationBuckets.Length && seconds > DurationBuckets[bucket])
            bucket++;
        Interlocked.Increment(ref series.Buckets[bucket]);
        Interlocked.Add(ref series.SumTicks, took.Ticks);
    }

    public string FormatPrometheus()
    {
        var w = new StringBuilder(4096);
        static string Label(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
        static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

        var keys = _routes.Keys.OrderBy(k => k.Route, StringComparer.Ordinal).ThenBy(k => k.Method, StringComparer.Ordinal).ToList();
        w.Append("# HELP http_requests_total Requests answered, by route pattern and status class.\n");
        w.Append("# TYPE http_requests_total counter\n");
        foreach (var k in keys)
        {
            var s = _routes[k];
            for (var kind = 0; kind < s.Statuses.Length; kind++)
            {
                var n = Interlocked.Read(ref s.Statuses[kind]);
                if (n <= 0) continue;
                var status = kind > 0 ? kind + "xx" : "other";
                w.Append($"http_requests_total{{method=\"{Label(k.Method)}\",route=\"{Label(k.Route)}\",status=\"{status}\"}} {n}\n");
            }
        }

        w.Append("# HELP http_request_duration_seconds Time to answer a request.\n");
        w.Append("# TYPE http_request_duration_seconds histogram\n");
        foreach (var k in keys)
        {
            var s = _routes[k];
            var labels = $"method=\"{Label(k.Method)}\",route=\"{Label(k.Route)}\"";
            long count = 0;
            for (var i = 0; i < DurationBuckets.Length; i++)
            {
                count += Interlocked.Read(ref s.Buckets[i]);
                w.Append($"http_request_duration_seconds_bucket{{{labels},le=\"{Num(DurationBuckets[i])}\"}} {count}\n");
            }
            count += Interlocked.Read(ref s.Buckets[^1]);
            w.Append($"http_request_duration_seconds_bucket{{{labels},le=\"+Inf\"}} {count}\n");
            w.Append($"http_request_duration_seconds_sum{{{labels}}} {Num(TimeSpan.FromTicks(Interlocked.Read(ref s.SumTicks)).TotalSeconds)}\n");
            w.Append($"http_request_duration_seconds_count{{{labels}}} {count}\n");
        }

        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        w.Append($"# TYPE http_requests_in_flight gauge\nhttp_requests_in_flight {Interlocked.Read(ref _inFlight)}\n");
        w.Append($"# TYPE dotnet_threadpool_threads gauge\ndotnet_threadpool_threads {ThreadPool.ThreadCount}\n");
        w.Append($"# TYPE dotnet_gc_heap_size_bytes gauge\ndotnet_gc_heap_size_bytes {GC.GetTotalMemory(false)}\n");
        w.Append($"# TYPE process_working_set_bytes gauge\nprocess_working_set_bytes {proc.WorkingSet64}\n");
        w.Append($"# TYPE process_start_time_seconds gauge\nprocess_start_time_seconds {_started.ToUnixTimeSeconds()}\n");
        return w.ToString();
    }

    public static IApplicationBuilder Use(IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var start = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref Process._inFlight);
        try
        {
            await next(context);
        }
        finally
        {
            Interlocked.Decrement(ref Process._inFlight);
            var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
            Process.Observe(context.Request.Method, route, context.Response.StatusCode, Stopwatch.GetElapsedTime(start));
        }
    });

    public static async Task ServeAsync(string addr, IHostApplicationLifetime lifetime, ILogger log)
    {
        if (string.IsNullOrWhiteSpace(addr))
            return;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://" + (addr.StartsWith(':') ? "0.0.0.0" + addr : addr));
        var metricsApp = builder.Build();
        metricsApp.MapGet("/metrics", context =>
            Results.Text(Process.FormatPrometheus(), "text/plain; version=0.0.4; charset=utf-8").ExecuteAsync(context));
        await metricsApp.StartAsync();
        log.LogInformation("Metrics listening on {Addr}", addr);
        lifetime.ApplicationStopping.Register(() => metricsApp.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult());
    }
}
