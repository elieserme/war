using System.Data;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.AspNetCore.Http.Features;

namespace Decisao.Core.Api.Features.Sync;

public static class SyncEvents
{
    public static TimeSpan Gather { get; set; } = TimeSpan.FromSeconds(1);
    public static TimeSpan Ping { get; set; } = TimeSpan.FromSeconds(25);
}

public static partial class SyncEndpoints
{
    private static DateTime? ReadJwtExpiry(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.Length <= 7) return null;
        var token = header[7..].Trim();
        var parts = token.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            if (JsonNode.Parse(json) is JsonObject obj &&
                obj.TryGetPropertyValue("exp", out var expNode) &&
                expNode is JsonValue jv && jv.TryGetValue<long>(out var expSec))
            {
                return DateTimeOffset.FromUnixTimeSeconds(expSec).UtcDateTime;
            }
        }
        catch
        {
            // ignore malformed token payload (already verified by JwtService)
        }
        return null;
    }

    private static async Task StreamEventsAsync(HttpContext ctx, DbSession db, Changes changes, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
        await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await CheckDeviceQueryAsync(conn, null, caller, ctx.Request.Query, token);
            return 0;
        }, ct);

        var readable = SyncFeed.Entities.Where(e => caller.Can(e.Permission)).Select(e => e.Name).ToList();
        using var subscription = changes.Subscribe(caller.CompanyId);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct, changes.Done);

        if (ReadJwtExpiry(ctx.Request) is { } expires && expires > DateTime.MinValue)
        {
            var left = expires - DateTime.UtcNow;
            end.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }

        var response = ctx.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        try
        {
            await response.WriteAsync("retry: 5000\n: ok\n\n", end.Token);
            await response.Body.FlushAsync(end.Token);

            // Events only wake the client. The cursor feed supplies the actual rows, so duplicate hints can merge.
            var pending = new SortedSet<string>(StringComparer.Ordinal);
            var ready = subscription.Ready(end.Token);
            var ping = Task.Delay(SyncEvents.Ping, end.Token);
            Task? gather = null;

            while (!end.IsCancellationRequested)
            {
                var first = await Task.WhenAny(gather is null ? [ready, ping] : [ready, ping, gather]);
                if (end.IsCancellationRequested) break;

                if (first == ready)
                {
                    foreach (var entity in subscription.Take())
                    {
                        foreach (var name in readable)
                        {
                            if (entity == SyncedTables.All || entity == name)
                                pending.Add(name);
                        }
                    }
                    if (pending.Count > 0)
                        gather ??= Task.Delay(SyncEvents.Gather, end.Token);
                    ready = subscription.Ready(end.Token);
                }
                else if (first == gather)
                {
                    gather = null;
                    var arr = new JsonArray();
                    foreach (var e in pending) arr.Add((JsonNode?)JsonValue.Create(e));
                    pending.Clear();
                    var data = new JsonObject { ["entities"] = arr }.ToJsonString();
                    await response.WriteAsync($"event: change\ndata: {data}\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
                else
                {
                    ping = Task.Delay(SyncEvents.Ping, end.Token);
                    await response.WriteAsync(": ping\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
