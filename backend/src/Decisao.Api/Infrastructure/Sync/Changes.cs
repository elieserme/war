using System.Data.Common;
using System.Text.RegularExpressions;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Decisao.Api.Infrastructure.Sync;

// The changes of the tables an offline client keeps (the desktop, docs/12 §3.3) reach the event
// streams (GET /v1/sync/events) of every replica through Postgres. Each statement of a write is
// watched (ChangeNotes): one that writes a synced table marks its entity, and before the commit
// the write sends NOTIFY decisao_sync 'tenant|entity,entity', which Postgres delivers only if
// the commit succeeds. ChangeListener, on a connection of its own, hands each notification to
// the streams of the company. A lost connection is opened again a second later, and every
// stream is told everything changed (a notification may have been missed meanwhile).

/// <summary>The entity of each synced table</summary>
public static partial class SyncedTables
{
    public const string Channel = "decisao_sync";

    /// <summary>Everything: what a stream is told when a notification may have been missed</summary>
    public const string All = "*";

    public static readonly IReadOnlyDictionary<string, string> Entities = new Dictionary<string, string>
    {
        ["store"] = "store", ["warehouse"] = "warehouse", ["product_category"] = "category", ["unit_of_measure"] = "unit",
        ["brand"] = "brand", ["payment_method"] = "payment_method", ["payment_term"] = "payment_term", ["product"] = "product",
        ["service_order_question"] = "service_order_question", ["stock_balance"] = "stock_balance", ["partner"] = "partner",
        ["cash_session"] = "cash_session", ["sales_order"] = "sales_order", ["service_order"] = "service_order",
    };

    [GeneratedRegex("""\b(?:update|insert\s+into|delete\s+from)\s+(?:only\s+)?(?:"?public"?\.)?"?([a-z_0-9]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Written();

    /// <summary>Marks the entities of the synced tables the statement writes</summary>
    public static void Note(string sql, HashSet<string> touched)
    {
        foreach (Match m in Written().Matches(sql))
        {
            if (Entities.TryGetValue(m.Groups[1].Value.ToLowerInvariant(), out var entity))
            {
                touched.Add(entity);
            }
        }
    }

    /// <summary>
    /// Tells the event streams that the entities of the company changed, when the transaction
    /// commits: what a write marked, and the writes of the jobs of the system
    /// </summary>
    public static Task Notify(AppDbContext db, string tenant, IEnumerable<string> entities, CancellationToken ct = default)
    {
        var payload = tenant + "|" + string.Join(",", entities.Order(StringComparer.Ordinal));
        return db.Database.ExecuteSqlAsync($"select pg_notify({Channel}, {payload})", ct);
    }
}

/// <summary>Marks, on the write of the context, the synced tables its statements write</summary>
public sealed class ChangeNotes : DbCommandInterceptor
{
    private static void Note(DbCommand command, CommandEventData data)
    {
        if (data.Context is AppDbContext { CurrentTenantId.Length: > 0 } db && db.Database.CurrentTransaction is not null)
        {
            SyncedTables.Note(command.CommandText, db.Tenant.Touched);
        }
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Note(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Note(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Note(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Note(command, eventData);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Note(command, eventData);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Note(command, eventData);
        return ValueTask.FromResult(result);
    }
}

/// <summary>The entities that changed in a company since the last Take</summary>
public sealed class ChangeSubscription(Action<ChangeSubscription> cancel) : IDisposable
{
    private readonly HashSet<string> pending = [];
    private readonly SemaphoreSlim ready = new(0, 1);

    internal void Add(IEnumerable<string> entities)
    {
        lock (pending)
        {
            pending.UnionWith(entities);
            if (ready.CurrentCount == 0)
            {
                ready.Release();
            }
        }
    }

    /// <summary>Completes when there is something to Take</summary>
    public Task Ready(CancellationToken ct) => ready.WaitAsync(ct);

    /// <summary>What changed since the last call (SyncedTables.All when anything may have)</summary>
    public List<string> Take()
    {
        lock (pending)
        {
            var taken = pending.ToList();
            pending.Clear();
            return taken;
        }
    }

    public void Dispose() => cancel(this);
}

/// <summary>Hands the changes of each company to the streams open on this replica</summary>
public sealed class Changes
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, HashSet<ChangeSubscription>> subscriptions = new(StringComparer.Ordinal);
    private readonly List<Action<string, IReadOnlyList<string>>> watchers = [];
    private readonly CancellationTokenSource done = new();
    private readonly TaskCompletionSource listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Cancelled when the replica shuts down: the streams end, and their clients connect again (to another replica)</summary>
    public CancellationToken Done => done.Token;

    /// <summary>Completes once this replica hears the others (the tests wait for it)</summary>
    public Task Listening => listening.Task;

    internal void Heard() => listening.TrySetResult();

    /// <summary>Ends every stream</summary>
    public void Close() => done.Cancel();

    /// <summary>
    /// Calls the function with every change of a company heard here (not the "everything" of a
    /// LISTEN opened again); it must not block
    /// </summary>
    public void Watch(Action<string, IReadOnlyList<string>> watcher)
    {
        lock (gate)
        {
            watchers.Add(watcher);
        }
    }

    public void Unwatch(Action<string, IReadOnlyList<string>> watcher)
    {
        lock (gate)
        {
            watchers.Remove(watcher);
        }
    }

    /// <summary>The changes of the company from now on, until disposed</summary>
    public ChangeSubscription Subscribe(string tenant)
    {
        var subscription = new ChangeSubscription(s =>
        {
            lock (gate)
            {
                if (subscriptions.TryGetValue(tenant, out var set) && set.Remove(s) && set.Count == 0)
                {
                    subscriptions.Remove(tenant);
                }
            }
        });
        lock (gate)
        {
            if (!subscriptions.TryGetValue(tenant, out var set))
            {
                subscriptions[tenant] = set = [];
            }
            set.Add(subscription);
        }
        return subscription;
    }

    /// <summary>The number of streams open on this replica</summary>
    public int Open()
    {
        lock (gate)
        {
            return subscriptions.Values.Sum(s => s.Count);
        }
    }

    /// <summary>A notification: of a company, or of every one (tenant "") when some may have been missed</summary>
    public void Deliver(string tenant, IReadOnlyList<string> entities)
    {
        lock (gate)
        {
            if (tenant.Length == 0)
            {
                foreach (var subscription in subscriptions.Values.SelectMany(s => s))
                {
                    subscription.Add(entities);
                }
                return;
            }
            foreach (var watcher in watchers)
            {
                watcher(tenant, entities);
            }
            if (subscriptions.TryGetValue(tenant, out var set))
            {
                foreach (var subscription in set)
                {
                    subscription.Add(entities);
                }
            }
        }
    }
}

/// <summary>Hears the notifications of every replica, on a connection of its own, until the API stops</summary>
public sealed class ChangeListener(Changes changes, Common.Settings.AppSettings settings, ILogger<ChangeListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var registration = stoppingToken.Register(changes.Close);
        var again = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Listen(again, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Sync events: listening again");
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

    private async Task Listen(bool again, CancellationToken ct)
    {
        // Not of the pool: it is held for as long as the API runs
        var builder = new NpgsqlConnectionStringBuilder(settings.ConnectionString()) { Pooling = false, KeepAlive = 30 };
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        connection.Notification += (_, e) =>
        {
            var cut = e.Payload.IndexOf('|');
            if (cut > 0)
            {
                changes.Deliver(e.Payload[..cut], e.Payload[(cut + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries));
            }
        };
        await using (var listen = new NpgsqlCommand("listen " + SyncedTables.Channel, connection))
        {
            await listen.ExecuteNonQueryAsync(ct);
        }
        if (again)
        {
            // What changed while nobody here listened
            changes.Deliver("", [SyncedTables.All]);
        }
        changes.Heard();
        while (true)
        {
            await connection.WaitAsync(ct);
        }
    }
}
