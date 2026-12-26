namespace Decisao.Core.Api.Features.Sync;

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
