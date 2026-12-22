using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

/// <summary>Maps synced PostgreSQL tables to sync entity names and scans write SQL.</summary>
public static partial class SyncedTables
{
    public const string Channel = "decisao_sync";
    public const string All = "*";

    public static readonly IReadOnlyDictionary<string, string> Entities = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["store"] = "store",
        ["warehouse"] = "warehouse",
        ["product_category"] = "category",
        ["unit"] = "unit",
        ["brand"] = "brand",
        ["payment_method"] = "payment_method",
        ["payment_term"] = "payment_term",
        ["product"] = "product",
        ["service_order_question"] = "service_order_question",
        ["stock_balance"] = "stock_balance",
        ["partner"] = "partner",
        ["cash_session"] = "cash_session",
        ["sales_order"] = "sales_order",
        ["service_order"] = "service_order",
    };

    [GeneratedRegex("""\b(?:update|insert\s+into|delete\s+from)\s+(?:only\s+)?(?:"?public"?\.)?"?(?:active_)?([a-z_0-9]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex WrittenRegex();

    public static void Note(string sql, HashSet<string> touched)
    {
        foreach (Match m in WrittenRegex().Matches(sql))
        {
            if (Entities.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var entity))
                touched.Add(entity);
        }
    }
}

public sealed class ChangeSubscription(Action<ChangeSubscription> cancel) : IDisposable
{
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _ready = new(0, 1);

    internal void Add(IEnumerable<string> entities)
    {
        lock (_pending)
        {
            _pending.UnionWith(entities);
            if (_ready.CurrentCount == 0)
                _ready.Release();
        }
    }

    public Task Ready(CancellationToken ct) => _ready.WaitAsync(ct);

    public List<string> Take()
    {
        lock (_pending)
        {
            var taken = _pending.ToList();
            _pending.Clear();
            return taken;
        }
    }

    public void Dispose() => cancel(this);
}

/// <summary>Fan-out hub delivering PostgreSQL LISTEN/NOTIFY changes to SSE streams and Expo pushers.</summary>
public sealed class Changes
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, HashSet<ChangeSubscription>> _subscriptions = new(StringComparer.Ordinal);
    private readonly List<Action<string, IReadOnlyList<string>>> _watchers = [];
    private readonly CancellationTokenSource _done = new();
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationToken Done => _done.Token;
    public Task Listening => _listening.Task;

    internal void Heard() => _listening.TrySetResult();
    public void Close() => _done.Cancel();

    public void Watch(Action<string, IReadOnlyList<string>> watcher)
    {
        lock (_gate) _watchers.Add(watcher);
    }

    public void Unwatch(Action<string, IReadOnlyList<string>> watcher)
    {
        lock (_gate) _watchers.Remove(watcher);
    }

    public ChangeSubscription Subscribe(string tenant)
    {
        var subscription = new ChangeSubscription(s =>
        {
            lock (_gate)
            {
                if (_subscriptions.TryGetValue(tenant, out var set) && set.Remove(s) && set.Count == 0)
                    _subscriptions.Remove(tenant);
            }
        });
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(tenant, out var set))
                _subscriptions[tenant] = set = [];
            set.Add(subscription);
        }
        return subscription;
    }

    public int Open()
    {
        lock (_gate) return _subscriptions.Values.Sum(s => s.Count);
    }

    public void Deliver(string tenant, IReadOnlyList<string> entities)
    {
        lock (_gate)
        {
            if (tenant.Length == 0)
            {
                foreach (var subscription in _subscriptions.Values.SelectMany(s => s))
                    subscription.Add(entities);
                return;
            }
            foreach (var watcher in _watchers)
                watcher(tenant, entities);
            if (_subscriptions.TryGetValue(tenant, out var set))
            {
                foreach (var subscription in set)
                    subscription.Add(entities);
            }
        }
    }
}

/// <summary>Dedicated PostgreSQL LISTEN connection forwarding decisao_sync notifications to <see cref="Changes"/>.</summary>
public sealed class ChangeListener(Changes changes, AppSettings settings, ILogger<ChangeListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var registration = stoppingToken.Register(changes.Close);
        var again = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ListenAsync(again, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Sync events: listening again");
            }
            again = true;
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ListenAsync(bool again, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(settings.BuildNpgsqlConnectionString())
        {
            Pooling = false,
            KeepAlive = 30
        };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        connection.Notification += (_, e) =>
        {
            var cut = e.Payload.IndexOf('|');
            if (cut > 0)
                changes.Deliver(e.Payload[..cut], e.Payload[(cut + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries));
        };
        await using (var listen = new NpgsqlCommand("listen " + SyncedTables.Channel, connection))
            await listen.ExecuteNonQueryAsync(ct);

        if (again)
            changes.Deliver(string.Empty, [SyncedTables.All]);

        changes.Heard();
        while (true)
            await connection.WaitAsync(ct);
    }
}

/// <summary>Silent Expo push sender woken by <see cref="Changes"/> (AOT-safe, zero reflection).</summary>
public sealed class Pusher(DbSession db, Changes changes, HttpClient http, string url, string token, ILogger log)
{
    public static TimeSpan PushEvery { get; set; } = TimeSpan.FromMinutes(5);
    public static TimeSpan Gather { get; set; } = TimeSpan.FromSeconds(1);
    private const int BatchSize = 100;

    private sealed record Target(Guid Id, string Token);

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
                    wake.Release();
            }
        }

        changes.Watch(Heard);
        try
        {
            while (true)
            {
                await wake.WaitAsync(ct);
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
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        log.LogWarning(ex, "Push to the devices of {Tenant}", tenant);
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

    public async Task<int> Push(string tenant, CancellationToken ct = default)
    {
        var seconds = PushEvery.TotalSeconds;
        var targets = await db.ReadAsync(tenant, async (conn, tokenCt) =>
        {
            await using var cmd = new NpgsqlCommand("""
                update sync_device set pushed_at = now()
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and push_token is not null and revoked_at is null
                  and (pushed_at is null or pushed_at <= now() - make_interval(secs => $2))
                returning id, push_token
                """, conn);
            cmd.Parameters.AddWithValue(tenant);
            cmd.Parameters.AddWithValue(seconds);
            var list = new List<Target>();
            await using var r = await cmd.ExecuteReaderAsync(tokenCt);
            while (await r.ReadAsync(tokenCt))
                list.Add(new Target(r.GetGuid(0), r.GetString(1)));
            return list;
        }, ct);

        foreach (var batch in targets.Chunk(BatchSize))
        {
            var gone = await SendAsync(batch, ct);
            if (gone.Count == 0) continue;
            await db.ReadAsync(tenant, async (conn, tokenCt) =>
            {
                foreach (var target in gone)
                {
                    await using var clr = new NpgsqlCommand(
                        "update sync_device set push_token = null where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2 and push_token = $3", conn);
                    clr.Parameters.AddWithValue(tenant);
                    clr.Parameters.AddWithValue(target.Id);
                    clr.Parameters.AddWithValue(target.Token);
                    await clr.ExecuteNonQueryAsync(tokenCt);
                }
                return 0;
            }, ct);
        }

        return targets.Count;
    }

    private async Task<List<Target>> SendAsync(Target[] batch, CancellationToken ct)
    {
        var arr = new JsonArray();
        foreach (var t in batch)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["to"] = t.Token,
                ["data"] = new JsonObject { ["sync"] = true },
                ["_contentAvailable"] = true,
                ["priority"] = "normal"
            });
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(arr.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"expo push: {(int)resp.StatusCode}");

        var body = await resp.Content.ReadAsStringAsync(ct);
        var root = JsonNode.Parse(body) as JsonObject;
        var tickets = root?["data"] as JsonArray;
        var gone = new List<Target>();
        if (tickets is not null)
        {
            for (var i = 0; i < Math.Min(tickets.Count, batch.Length); i++)
            {
                if (tickets[i] is JsonObject tk &&
                    string.Equals(tk["status"]?.GetValue<string>(), "error", StringComparison.Ordinal) &&
                    string.Equals(tk["details"]?["error"]?.GetValue<string>(), "DeviceNotRegistered", StringComparison.Ordinal))
                {
                    gone.Add(batch[i]);
                }
            }
        }
        return gone;
    }
}

public sealed class PushService(DbSession db, Changes changes, AppSettings settings, ILogger<PushService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.ExpoPushAccessToken.Length == 0)
            return;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        await new Pusher(db, changes, http, settings.ExpoPushApiUrl, settings.ExpoPushAccessToken, log).Run(stoppingToken);
    }
}
