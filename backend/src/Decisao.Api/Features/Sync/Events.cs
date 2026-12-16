using System.Text.Json;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Security;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Sync;
using FastEndpoints;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Decisao.Api.Features.Sync;

/// <summary>
/// GET /v1/sync/events (docs/12 §3.3): a text/event-stream that tells an offline client which
/// entities changed in its company, so it calls /v1/sync/changes at once instead of waiting.
/// The changes are gathered for a second (a sale moves the sale, the stock and the cash at
/// once), filtered by what the caller reads and sent as
/// <code>
/// event: change
/// data: {"entities":["sales_order","stock_balance"]}
/// </code>
/// with a comment (": ping") every 25 s so the proxies keep the connection. The stream ends when
/// the access token expires (the client renews it and connects again) and when the replica
/// shuts down.
/// </summary>
public sealed class SyncEvents(AppDbContext db, Authenticator authenticator, Changes changes) : EndpointWithoutRequest
{
    /// <summary>How long the changes are gathered before they are sent; the tests shorten it</summary>
    public static TimeSpan Gather { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Between the pings</summary>
    public static TimeSpan Ping { get; set; } = TimeSpan.FromSeconds(25);

    public override void Configure()
    {
        Get("/v1/sync/events");
    }

    /// <summary>When the access token of the request expires; null when it does not say</summary>
    private DateTime? Expiry()
    {
        var header = HttpContext.Request.Headers.Authorization.ToString();
        try
        {
            return header.Length > 7 ? new JsonWebToken(header[7..].Trim()).ValidTo : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException)
        {
            return null;
        }
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        var tenant = caller.Company();
        caller.Require("products.read");
        await Devices.Check(db.Sql, caller, QueryParams.Of(HttpContext.Request), ct);
        var readable = SyncFeed.Entities.Where(e => caller.Can(e.Permission)).Select(e => e.Name).ToList();
        using var subscription = changes.Subscribe(tenant);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct, changes.Done);
        if (Expiry() is { } expires && expires > DateTime.MinValue)
        {
            var left = expires - DateTime.UtcNow;
            end.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
        var response = HttpContext.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        // nginx and the like would hold the events in a buffer
        response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        try
        {
            // The client waits 5 s to connect again after a drop; the comment opens the stream
            await response.WriteAsync("retry: 5000\n: ok\n\n", end.Token);
            await response.Body.FlushAsync(end.Token);
            var pending = new SortedSet<string>(StringComparer.Ordinal);
            var ready = subscription.Ready(end.Token);
            var ping = Task.Delay(Ping, end.Token);
            Task? gather = null;
            while (!end.IsCancellationRequested)
            {
                var first = await Task.WhenAny(gather is null ? [ready, ping] : [ready, ping, gather]);
                if (end.IsCancellationRequested)
                {
                    break;
                }
                if (first == ready)
                {
                    foreach (var entity in subscription.Take())
                    {
                        pending.UnionWith(readable.Where(name => entity == SyncedTables.All || entity == name));
                    }
                    if (pending.Count > 0)
                    {
                        gather ??= Task.Delay(Gather, end.Token);
                    }
                    ready = subscription.Ready(end.Token);
                }
                else if (first == gather)
                {
                    gather = null;
                    var data = Common.Json.JsonConventions.Serialize(new ChangeEvent(pending), ChangeEvent.Json);
                    pending.Clear();
                    await response.WriteAsync($"event: change\ndata: {data}\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
                else
                {
                    ping = Task.Delay(Ping, end.Token);
                    await response.WriteAsync(": ping\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The client left, the token expired or the replica is shutting down
        }
    }
}

/// <summary>The data of an event "change" of the stream: {"entities":[...]}</summary>
public sealed record ChangeEvent([property: System.Text.Json.Serialization.JsonPropertyName("entities")] IEnumerable<string> Entities)
{
    internal static readonly JsonSerializerOptions Json = Common.Json.JsonConventions.Defaults();
}
