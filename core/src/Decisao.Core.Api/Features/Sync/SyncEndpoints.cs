using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

public sealed record SyncSseEvent(
    [property: JsonPropertyName("entity")] string Entity,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("at")] string At);

public sealed record SyncDeviceResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("appVersion")] string? AppVersion,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("lastSeenAt")] string LastSeenAt,
    [property: JsonPropertyName("revokedAt")] string? RevokedAt,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public sealed record RegisterSyncDeviceRequest(
    Guid? Id,
    [property: Required] string Platform,
    [property: StringLength(100)] string? Name,
    [property: StringLength(30)] string? AppVersion,
    [property: StringLength(255)] string? PushToken,
    [property: Range(0, 1000000)] int Pending = 0);

public sealed record SyncEntitySummary(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("updatedAt")] string? UpdatedAt);

public sealed record SyncBootstrapResponse(
    [property: JsonPropertyName("serverTime")] string ServerTime,
    [property: JsonPropertyName("counts")] Dictionary<string, long> Counts,
    [property: JsonPropertyName("stores")] SyncEntitySummary[] Stores,
    [property: JsonPropertyName("warehouses")] SyncEntitySummary[] Warehouses,
    [property: JsonPropertyName("paymentMethods")] SyncEntitySummary[] PaymentMethods,
    [property: JsonPropertyName("units")] SyncEntitySummary[] Units);

public sealed record SyncChangeItem(
    [property: JsonPropertyName("entity")] string Entity,
    [property: JsonPropertyName("recordId")] string RecordId,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("at")] string At);

public sealed record SyncChangesResponse(
    [property: JsonPropertyName("serverTime")] string ServerTime,
    [property: JsonPropertyName("since")] string Since,
    [property: JsonPropertyName("hasMore")] bool HasMore,
    [property: JsonPropertyName("changes")] SyncChangeItem[] Changes);

/// <summary>
/// In-memory per-tenant SSE fan-out hub for real-time sync notifications (zero reflection).
/// </summary>
public sealed class SyncEventHub
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Channel<SyncSseEvent>>> _tenants = new(StringComparer.Ordinal);

    public (Guid SubscriptionId, ChannelReader<SyncSseEvent> Reader) Subscribe(string tenantId)
    {
        var subId = Guid.NewGuid();
        var channel = Channel.CreateBounded<SyncSseEvent>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        var group = _tenants.GetOrAdd(tenantId, _ => new ConcurrentDictionary<Guid, Channel<SyncSseEvent>>());
        group[subId] = channel;
        return (subId, channel.Reader);
    }

    public void Unsubscribe(string tenantId, Guid subId)
    {
        if (_tenants.TryGetValue(tenantId, out var group) && group.TryRemove(subId, out var ch))
        {
            ch.Writer.TryComplete();
            if (group.IsEmpty)
                _tenants.TryRemove(tenantId, out _);
        }
    }

    public void Publish(string tenantId, string entity, string action, string id)
    {
        if (!_tenants.TryGetValue(tenantId, out var group))
            return;
        var ev = new SyncSseEvent(entity, action, id, DateTimeOffset.UtcNow.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        foreach (var ch in group.Values)
            ch.Writer.TryWrite(ev);
    }
}

public static class SyncEndpoints
{
    public static void MapSyncEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/sync").WithTags("Sync");

        group.MapGet("/bootstrap", GetBootstrapAsync)
            .WithSummary("Download initial offline-sync bootstrap snapshot for the tenant");

        group.MapGet("/changes", GetChangesAsync)
            .WithSummary("Fetch incremental entity changes since a timestamp");

        group.MapGet("/events", StreamEventsAsync)
            .WithSummary("Subscribe to real-time tenant sync events via Server-Sent Events (SSE)");

        group.MapGet("/devices", ListDevicesAsync)
            .WithSummary("List registered sync devices for the company");

        group.MapPost("/devices", RegisterDeviceAsync)
            .WithSummary("Register or heartbeat a mobile/desktop sync device");

        group.MapGet("/devices/{id:guid}", GetDeviceAsync)
            .WithSummary("Get a registered sync device by id");

        group.MapPut("/devices/{id:guid}", UpsertDeviceByIdAsync)
            .WithSummary("Register or update a sync device by id");

        group.MapDelete("/devices/{id:guid}", RevokeDeviceAsync)
            .WithSummary("Revoke a registered sync device");
    }

    private static async Task<IResult> GetBootstrapAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var now = DateTimeOffset.UtcNow;

        var response = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            string[] tables = ["product", "partner", "sales_order", "service_order", "store", "warehouse", "payment_method", "unit"];
            foreach (var table in tables)
            {
                await using var cntCmd = new NpgsqlCommand($"select count(*) from {table} where tenant_id = $1", conn);
                cntCmd.Parameters.AddWithValue(caller.CompanyId);
                counts[table] = (long)(await cntCmd.ExecuteScalarAsync(token) ?? 0L);
            }

            var stores = await LoadEntitySummariesAsync(conn, "store", "name", caller.CompanyId, token);
            var warehouses = await LoadEntitySummariesAsync(conn, "warehouse", "name", caller.CompanyId, token);
            var paymentMethods = await LoadEntitySummariesAsync(conn, "payment_method", "name", caller.CompanyId, token);
            var units = await LoadEntitySummariesAsync(conn, "unit", "code", caller.CompanyId, token);

            return new SyncBootstrapResponse(
                ServerTime: FormatInstant(now),
                Counts: counts,
                Stores: stores,
                Warehouses: warehouses,
                PaymentMethods: paymentMethods,
                Units: units);
        }, ct);

        return Results.Json(response, AppJsonContext.Default.SyncBootstrapResponse);
    }

    private static async Task<IResult> GetChangesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var sinceRaw = ctx.Request.Query["since"].ToString().Trim();
        var since = DateTimeOffset.TryParse(sinceRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : DateTimeOffset.UtcNow.AddHours(-24);

        var limit = int.TryParse(ctx.Request.Query["limit"].ToString(), out var parsedLimit)
            ? Math.Clamp(parsedLimit, 1, 500)
            : 200;

        var now = DateTimeOffset.UtcNow;
        var (items, hasMore) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select ar.table_name, ar.record_id, ar.action, rev.at
                from audit_record ar
                join audit_revision rev on rev.tenant_id = ar.tenant_id and rev.id = ar.revision_id
                where ar.tenant_id = $1 and rev.at >= $2
                order by rev.at asc, ar.id asc
                limit $3
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(since);
            cmd.Parameters.AddWithValue(limit + 1);

            var list = new List<SyncChangeItem>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                list.Add(new SyncChangeItem(
                    Entity: r.GetString(0),
                    RecordId: r.GetString(1),
                    Action: r.GetString(2),
                    At: FormatInstant(r.GetFieldValue<DateTimeOffset>(3))));
            }

            var more = list.Count > limit;
            if (more) list.RemoveAt(list.Count - 1);
            return (list.ToArray(), more);
        }, ct);

        var payload = new SyncChangesResponse(FormatInstant(now), FormatInstant(since), hasMore, items);
        return Results.Json(payload, AppJsonContext.Default.SyncChangesResponse);
    }

    private static async Task StreamEventsAsync(HttpContext ctx, SyncEventHub hub, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers.Append("X-Accel-Buffering", "no");

        var (subId, reader) = hub.Subscribe(caller.CompanyId);
        try
        {
            await ctx.Response.WriteAsync($"event: connected\ndata: {{\"tenantId\":\"{caller.CompanyId}\",\"at\":\"{FormatInstant(DateTimeOffset.UtcNow)}\"}}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);

            using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(20));
            while (!ct.IsCancellationRequested)
            {
                var readTask = reader.WaitToReadAsync(ct).AsTask();
                var tickTask = heartbeat.WaitForNextTickAsync(ct).AsTask();
                var completed = await Task.WhenAny(readTask, tickTask);

                if (completed == readTask)
                {
                    if (!await readTask) break;
                    while (reader.TryRead(out var ev))
                    {
                        var json = JsonSerializer.Serialize(ev, AppJsonContext.Default.SyncSseEvent);
                        await ctx.Response.WriteAsync($"event: change\ndata: {json}\n\n", ct);
                    }
                    await ctx.Response.Body.FlushAsync(ct);
                }
                else
                {
                    await tickTask;
                    await ctx.Response.WriteAsync($": ping {FormatInstant(DateTimeOffset.UtcNow)}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal client disconnect
        }
        finally
        {
            hub.Unsubscribe(caller.CompanyId, subId);
        }
    }

    private static async Task<IResult> ListDevicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var items = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, user_id, number, platform, name, app_version, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where tenant_id = $1
                order by last_seen_at desc
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            var list = new List<SyncDeviceResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(ReadDevice(r));
            return list.ToArray();
        }, ct);

        return Results.Json(items, AppJsonContext.Default.SyncDeviceResponseArray);
    }

    private static async Task<IResult> RegisterDeviceAsync(
        HttpContext ctx,
        RegisterSyncDeviceRequest req,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var platform = req.Platform.Trim().ToLowerInvariant();
        if (platform is not ("ios" or "android" or "windows"))
            throw ProblemException.Invalid("platform", "Plataforma deve ser 'ios', 'android' ou 'windows'.");

        var deviceId = req.Id ?? Guid.CreateVersion7();
        SyncDeviceResponse result;

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var nextNumCmd = tx.CreateCommand(
            "select coalesce(max(number), 0) + 1 from sync_device where tenant_id = $1");
        nextNumCmd.Parameters.AddWithValue(caller.CompanyId);
        var nextNum = Convert.ToInt32(await nextNumCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);

        await using var upsertCmd = tx.CreateCommand("""
            insert into sync_device (
                tenant_id, id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, created_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $10)
            on conflict (tenant_id, id) do update set
                user_id = excluded.user_id,
                platform = excluded.platform,
                name = coalesce(excluded.name, sync_device.name),
                app_version = coalesce(excluded.app_version, sync_device.app_version),
                push_token = coalesce(excluded.push_token, sync_device.push_token),
                pending = excluded.pending,
                last_seen_at = excluded.last_seen_at,
                revoked_at = null
            returning id, user_id, number, platform, name, app_version, pending, last_seen_at, revoked_at, created_at
            """);
        upsertCmd.Parameters.AddWithValue(caller.CompanyId);
        upsertCmd.Parameters.AddWithValue(deviceId);
        upsertCmd.Parameters.AddWithValue(caller.UserId);
        upsertCmd.Parameters.AddWithValue(nextNum);
        upsertCmd.Parameters.AddWithValue(platform);
        upsertCmd.Parameters.AddWithValue((object?)req.Name?.Trim() ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue((object?)req.AppVersion?.Trim() ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue((object?)req.PushToken?.Trim() ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue(req.Pending);
        upsertCmd.Parameters.AddWithValue(tx.Now);

        await using (var r = await upsertCmd.ExecuteReaderAsync(ct))
        {
            await r.ReadAsync(ct);
            result = ReadDevice(r);
        }

        await tx.CommitAsync(ct);
        return Results.Json(result, AppJsonContext.Default.SyncDeviceResponse);
    }

    private static async Task<IResult> GetDeviceAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var device = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, user_id, number, platform, name, app_version, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where tenant_id = $1 and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            return await r.ReadAsync(token) ? ReadDevice(r) : null;
        }, ct);

        if (device is null)
            throw ProblemException.NotFound("Dispositivo");
        return Results.Json(device, AppJsonContext.Default.SyncDeviceResponse);
    }

    private static Task<IResult> UpsertDeviceByIdAsync(
        HttpContext ctx,
        Guid id,
        RegisterSyncDeviceRequest req,
        DbSession db,
        CancellationToken ct) =>
        RegisterDeviceAsync(ctx, req with { Id = id }, db, ct);

    private static async Task<IResult> RevokeDeviceAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand(
            "update sync_device set revoked_at = $1 where tenant_id = $2 and id = $3");
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(id);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        if (affected == 0)
            throw ProblemException.NotFound("Dispositivo");
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<SyncEntitySummary[]> LoadEntitySummariesAsync(
        NpgsqlConnection conn,
        string table,
        string nameCol,
        string tenantId,
        CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            $"select id, {nameCol}, updated_at from {table} where tenant_id = $1 order by {nameCol} asc limit 500",
            conn);
        cmd.Parameters.AddWithValue(tenantId);
        var list = new List<SyncEntitySummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            list.Add(new SyncEntitySummary(
                r.GetGuid(0).ToString(),
                r.GetString(1),
                r.IsDBNull(2) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(2))));
        }
        return list.ToArray();
    }

    private static SyncDeviceResponse ReadDevice(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0).ToString(),
        UserId: r.GetGuid(1).ToString(),
        Number: r.GetInt32(2),
        Platform: r.GetString(3),
        Name: r.IsDBNull(4) ? null : r.GetString(4),
        AppVersion: r.IsDBNull(5) ? null : r.GetString(5),
        Pending: r.GetInt32(6),
        LastSeenAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(7)),
        RevokedAt: r.IsDBNull(8) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(8)),
        CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(9)));

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
