using System.Collections.Concurrent;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;

namespace Decisao.Api.Common.Security;

/// <summary>
/// At most TENANT_WRITE_MAX_CONCURRENT writes of a company at once (docs/02-api.md §6): a
/// company that floods the API waits for its own slots, without taking the pool of the
/// others. A write that waits longer than the acquisition timeout answers 503.
/// </summary>
public sealed class WriteSlots(AppSettings settings)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> companies = new(StringComparer.Ordinal);

    public async Task<IDisposable> Take(string company, CancellationToken cancel)
    {
        var slot = companies.GetOrAdd(company, _ => new SemaphoreSlim(settings.TenantWriteMaxConcurrent));
        bool taken;
        try
        {
            taken = await slot.WaitAsync(settings.DatabaseAcquisitionTimeout, cancel);
        }
        catch (OperationCanceledException)
        {
            taken = false;
        }
        if (!taken)
        {
            throw Problem.Unavailable().ToException();
        }
        return new SlotRelease(slot);
    }
}

/// <summary>A slot taken from a semaphore, given back once however many times it is disposed</summary>
public sealed class SlotRelease(SemaphoreSlim slot) : IDisposable
{
    private int done;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref done, 1) == 0)
        {
            slot.Release();
        }
    }
}
