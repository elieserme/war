using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Sync;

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
            var cmd = conn.Sql("""
                update sync_device set pushed_at = now()
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and push_token is not null and revoked_at is null
                  and (pushed_at is null or pushed_at <= now() - make_interval(secs => $2))
                returning id, push_token
                """);
            var list = new List<Target>();
            await using var r = await cmd.ExecuteReaderAsync([tenant, seconds], cancellationToken: tokenCt);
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
                    await conn.Sql("update sync_device set push_token = null where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 and push_token = $3").ExecuteAsync([tenant, target.Id, target.Token], tokenCt);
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
