using System.Collections.Concurrent;
using System.Globalization;

namespace Decisao.Api.Infrastructure.Storage;

/// <summary>STORAGE_BACKEND=memory: the objects in the process (tests and dev without MinIO)</summary>
public sealed class MemoryStorage : IObjectStorage
{
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, DateTime> modified = new(StringComparer.Ordinal);

    /// <summary>Sets when an object was written (the tests of the cleanup)</summary>
    public void SetModified(string key, DateTime at) => modified[key] = at.ToUniversalTime();

    public async IAsyncEnumerable<(string Key, DateTime Modified)> List(string prefix,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            yield return (key, modified.GetValueOrDefault(key, DateTime.UtcNow));
        }
        await Task.CompletedTask;
    }

    public Task Put(string key, byte[] data, string contentType, string cacheControl, CancellationToken ct = default)
    {
        Objects[key] = data;
        modified[key] = DateTime.UtcNow;
        return Task.CompletedTask;
    }

    public Task Delete(string key, CancellationToken ct = default)
    {
        Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<int> DeletePrefix(string prefix, CancellationToken ct = default)
    {
        var n = 0;
        foreach (var key in Objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)))
        {
            n += Objects.TryRemove(key, out _) ? 1 : 0;
        }
        return Task.FromResult(n);
    }

    public string PresignedGet(string key, TimeSpan ttl) =>
        $"memory://{key}?ttl={((long)ttl.TotalSeconds).ToString(CultureInfo.InvariantCulture)}";

    public string? PublicUrl(string key) => null;

    public Task Ping(CancellationToken ct = default) => Task.CompletedTask;

    public Task<byte[]?> Read(string key, CancellationToken ct = default) =>
        Task.FromResult(Objects.TryGetValue(key, out var data) ? data : null);
}
