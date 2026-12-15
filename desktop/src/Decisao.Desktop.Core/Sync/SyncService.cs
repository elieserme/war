using System.Net;
using System.Net.Http.Headers;
using Decisao.Desktop.Core.Api;
using Decisao.Desktop.Core.Data;

namespace Decisao.Desktop.Core.Sync;

public sealed record SyncStatus
{
    /// <summary>The last attempt reached the API.</summary>
    public bool Online { get; init; }
    public int Pending { get; init; }
    public int Conflicts { get; init; }
    /// <summary>The last pull that reached the API (UTC, ISO), or "".</summary>
    public string SyncedAt { get; init; } = "";
    /// <summary>A failure that is not the network (shown in the status bar).</summary>
    public string Error { get; init; } = "";
    /// <summary>The refresh was refused: sign in again.</summary>
    public bool SessionEnded { get; init; }
}

/// <summary>
/// The sync in the background (docs/12 §5.2), for the session of one company:
/// - The loop sends the outbox and pulls the changes (<see cref="SyncEngine"/>) on its own context of
///   the local database; it wakes on an event of the API, when a screen saves something
///   (<see cref="Wake"/>) and every 30 s, and raises <see cref="StatusChanged"/> after each round.
/// - The stream keeps GET /v1/sync/events open and wakes the sync on each change (and when the stream
///   opens again, for what changed meanwhile), and once more a little later: the API answers a row
///   only once it is 5 s old (Settle, so a transaction still committing is not skipped), and the
///   event comes before that. Dropped, it connects again after 1 s, then longer up to 60 s; a 401
///   renews the token first; a minute in silence (the ping comes every 25 s) is a dead connection.
/// Without network both keep trying, and the app works offline meanwhile. Dispose ends both at once.
/// </summary>
public sealed class SyncService : IAsyncDisposable
{
    readonly string dbFile;
    readonly ApiClient api;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim wake = new(0);
    readonly Lock gate = new();
    long followUp; // the tick (ms) of the pull after an event, or 0
    Task? loop, events;
    int cycles, changes;

    public SyncStatus Status { get; private set; } = new();

    /// <summary>After each round, on the thread of the sync: the screens move it to theirs.</summary>
    public event Action<SyncStatus>? StatusChanged;

    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>How long after an event the second pull comes (the Settle of the API, 5 s, plus a margin).</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(5500);
    public TimeSpan Silence { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan ReconnectFirst { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan ReconnectMost { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How many rounds ran and how many change events came (the tests).</summary>
    public int Cycles => Volatile.Read(ref cycles);
    public int Changes => Volatile.Read(ref changes);

    public SyncService(string dbFile, ApiClient api)
    {
        this.dbFile = dbFile;
        this.api = api;
    }

    public void Start()
    {
        loop ??= Task.Run(() => LoopAsync(stop.Token));
        events ??= Task.Run(() => EventsAsync(stop.Token));
    }

    /// <summary>Something was saved here: send it now.</summary>
    public void Wake()
    {
        if (wake.CurrentCount == 0)
            wake.Release();
    }

    /// <summary>The API said something changed: a pull now and another once the rows settled there.</summary>
    public void Changed()
    {
        lock (gate)
            followUp = Environment.TickCount64 + (long)Settle.TotalMilliseconds;
        Wake();
    }

    async Task CycleAsync(SyncEngine engine, CancellationToken ct)
    {
        var online = true;
        var ended = false;
        var error = "";
        try
        {
            await engine.PushAsync(ct).ConfigureAwait(false);
            await engine.FollowAsync(ct).ConfigureAwait(false);
            await engine.PullAsync(ct).ConfigureAwait(false);
        }
        catch (NetworkException)
        {
            online = false;
        }
        catch (ApiException e) when (e.Status == 401)
        {
            ended = true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            error = e.Message;
        }
        int pending = 0, conflicts = 0;
        var syncedAt = "";
        try
        {
            pending = engine.Pending();
            conflicts = engine.Conflicts();
            syncedAt = engine.SyncedAt();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            error = e.Message;
        }
        Status = new SyncStatus
        {
            Online = online, SessionEnded = ended, Error = error, Pending = pending, Conflicts = conflicts, SyncedAt = syncedAt,
        };
        Interlocked.Increment(ref cycles);
        StatusChanged?.Invoke(Status);
    }

    async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            using var db = new LocalDb(dbFile);
            var engine = new SyncEngine(db, api);
            while (!ct.IsCancellationRequested)
            {
                // A wake while it syncs leaves the semaphore set: one more round at once
                while (wake.CurrentCount > 0)
                    await wake.WaitAsync(ct).ConfigureAwait(false);
                var started = Environment.TickCount64;
                await CycleAsync(engine, ct).ConfigureAwait(false);
                if (Status.SessionEnded)
                    return; // the operator signs in again; a new service starts then
                TimeSpan wait;
                lock (gate)
                {
                    // A pull that began after the follow-up was due covered it
                    if (followUp != 0 && followUp <= started)
                        followUp = 0;
                    wait = Interval;
                    if (followUp != 0)
                        wait = TimeSpan.FromMilliseconds(Math.Clamp(followUp - Environment.TickCount64, 0, (long)Interval.TotalMilliseconds));
                }
                await wake.WaitAsync(wait, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            Status = Status with { Error = e.Message };
            StatusChanged?.Invoke(Status);
        }
    }

    async Task EventsAsync(CancellationToken ct)
    {
        var delay = ReconnectFirst;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await ListenAsync(ct).ConfigureAwait(false))
                    delay = ReconnectFirst;
                else if (delay < ReconnectMost)
                    delay *= 2;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Never ends the stream: the next attempt comes
                if (delay < ReconnectMost)
                    delay *= 2;
            }
            if (delay > ReconnectMost)
                delay = ReconnectMost;
            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One connection of the stream; true when it opened (or the token was renewed: try again at once).</summary>
    async Task<bool> ListenAsync(CancellationToken ct)
    {
        var token = api.Tokens.Access;
        if (token.Length == 0 && await api.RefreshAfterAsync("", ct).ConfigureAwait(false))
            token = api.Tokens.Access;
        if (token.Length == 0)
            return false;
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(Silence);
        using var request = new HttpRequestMessage(HttpMethod.Get, api.BaseUrl + "/sync/events");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        HttpResponseMessage response;
        try
        {
            response = await api.StreamClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, silence.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        using (response)
        {
            // The token expired (the API closes the stream then, or refuses it): a new one, at once
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return await api.RefreshAfterAsync(token, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return false;
            var opened = false;
            string evt = "", data = "";
            try
            {
                await using var body = await response.Content.ReadAsStreamAsync(silence.Token).ConfigureAwait(false);
                using var reader = new StreamReader(body);
                while (await reader.ReadLineAsync(silence.Token).ConfigureAwait(false) is { } line)
                {
                    silence.CancelAfter(Silence);
                    if (line == ": ok")
                    {
                        // The comment that opens the stream: what changed while it was closed is pulled now
                        opened = true;
                        Changed();
                    }
                    else if (line.StartsWith("event: ", StringComparison.Ordinal))
                        evt = line[7..];
                    else if (line.StartsWith("data: ", StringComparison.Ordinal))
                        data = line[6..];
                    else if (line.Length == 0)
                    {
                        if (evt == "change" && data.Length > 0)
                        {
                            Interlocked.Increment(ref changes);
                            Changed();
                        }
                        evt = data = "";
                    }
                }
            }
            catch (Exception e) when (e is IOException or HttpRequestException ||
                                      (e is OperationCanceledException && !ct.IsCancellationRequested))
            {
                // Dropped or silent: the loop decides when to try again
            }
            return opened;
        }
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        foreach (var task in new[] { events, loop })
            if (task is not null)
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
        stop.Dispose();
        wake.Dispose();
    }
}
