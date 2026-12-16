using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Decisao.Api.Common.Settings;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Sync;

/// <summary>
/// The silent push to the phones (docs/13 §3.4): when something of a company changes, its devices
/// with a push token get a push with no text, which wakes the background sync of the app (13 §7)
/// even with the app closed. The changes come from <see cref="Changes"/> (the same as the event
/// streams), gathered for a second; a device gets at most one push every 5 minutes (the systems
/// drop the excess anyway). Every replica hears every change: the update that stamps pushed_at
/// is the one place that decides, so only one replica pushes a device. By the push service of
/// Expo (EXPO_PUSH_ACCESS_TOKEN; without it, off); a token Expo says is no longer registered is
/// cleared.
/// </summary>
public sealed class Pusher(IServiceScopeFactory scopes, Changes changes, HttpClient http, string url, string token, ILogger log)
{
    /// <summary>The least time between two pushes to a device; the tests shorten it</summary>
    public static TimeSpan PushEvery { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How long the changes are gathered before the push</summary>
    public static TimeSpan Gather { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The messages per call to Expo (its limit is 100)</summary>
    private const int Batch = 100;

    private sealed record Target(Guid Id, string Token);

    // What JsonContent and ReadFromJsonAsync use by default, over the metadata of ApiJsonContext
    private static readonly System.Text.Json.JsonSerializerOptions Web =
        Common.Json.JsonConventions.Defaults(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

    public sealed record Message([property: JsonPropertyName("to")] string To, [property: JsonPropertyName("data")] Dictionary<string, bool> Data,
        [property: JsonPropertyName("_contentAvailable")] bool ContentAvailable, [property: JsonPropertyName("priority")] string Priority);

    public sealed class Ticket
    {
        [JsonPropertyName("status")]
        public string? Status { get; init; }

        [JsonPropertyName("details")]
        public TicketDetails? Details { get; init; }
    }

    public sealed class TicketDetails
    {
        [JsonPropertyName("error")]
        public string? Error { get; init; }
    }

    public sealed class Answer
    {
        [JsonPropertyName("data")]
        public List<Ticket>? Data { get; init; }
    }

    /// <summary>Hears the changes and pushes until the token is cancelled</summary>
    public async Task Run(CancellationToken ct)
    {
        var pending = new HashSet<string>(StringComparer.Ordinal);
        using var wake = new SemaphoreSlim(0, 1);
        void Heard(string tenant, IReadOnlyList<string> entities)
        {
            lock (pending)
            {
                pending.Add(tenant);
                if (wake.CurrentCount == 0)
                {
                    wake.Release();
                }
            }
        }
        changes.Watch(Heard);
        try
        {
            while (true)
            {
                await wake.WaitAsync(ct);
                // A sale moves the sale, the stock and the cash at once
                await Task.Delay(Gather, ct);
                List<string> tenants;
                lock (pending)
                {
                    tenants = pending.ToList();
                    pending.Clear();
                }
                foreach (var tenant in tenants)
                {
                    try
                    {
                        await Push(tenant, ct);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        log.LogWarning(e, "Push to the devices of {Tenant}", tenant);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            changes.Unwatch(Heard);
        }
    }

    /// <summary>Sends a push to the devices of the company not pushed in the last PushEvery: how many</summary>
    public async Task<int> Push(string tenant, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var seconds = PushEvery.TotalSeconds;
        var targets = await db.Database.SqlQuery<Target>($"""
            update sync_device set pushed_at = now() where tenant_id = {tenant} and push_token is not null and revoked_at is null
                and (pushed_at is null or pushed_at <= now() - make_interval(secs => {seconds}))
            returning id as "Id", push_token as "Token"
            """).ToListAsync(ct);
        foreach (var batch in targets.Chunk(Batch))
        {
            foreach (var gone in await Send(batch, ct))
            {
                // Expo no longer knows the token (the app was removed, the token changed)
                await db.Database.ExecuteSqlAsync(
                    $"update sync_device set push_token = null where tenant_id = {tenant} and id = {gone.Id} and push_token = {gone.Token}", ct);
            }
        }
        return targets.Count;
    }

    /// <summary>Posts the messages; the devices whose token Expo no longer knows</summary>
    private async Task<List<Target>> Send(Target[] batch, CancellationToken ct)
    {
        // No title nor body: a data message, which wakes the app without showing anything
        var messages = batch.Select(t => new Message(t.Token, new Dictionary<string, bool> { ["sync"] = true }, true, "normal")).ToList();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(messages, Common.Json.JsonConventions.Info<List<Message>>(Web)) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"expo push: {(int)response.StatusCode}");
        }
        var answer = await response.Content.ReadFromJsonAsync(Common.Json.JsonConventions.Info<Answer>(Web), ct);
        return (answer?.Data ?? []).Take(batch.Length)
            .Select((ticket, i) => ticket is { Status: "error", Details.Error: "DeviceNotRegistered" } ? batch[i] : null)
            .Where(t => t is not null).Select(t => t!).ToList();
    }
}

/// <summary>Runs the pusher with the API, when EXPO_PUSH_ACCESS_TOKEN is set</summary>
public sealed class PushService(IServiceScopeFactory scopes, Changes changes, AppSettings settings, ILogger<PushService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.ExpoPushAccessToken.Length == 0)
        {
            return;
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        await new Pusher(scopes, changes, http, settings.ExpoPushUrl, settings.ExpoPushAccessToken, log).Run(stoppingToken);
    }
}
