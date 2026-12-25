using System.Data.Common;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Features.ServiceOrders;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;

namespace Decisao.Core.Api.Features.Sync;

public sealed record SyncDeviceResponse(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("userId")] Guid UserId,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("platform")] string Platform,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("appVersion")] string? AppVersion,
    [property: JsonPropertyName("hasPushToken")] bool HasPushToken,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("lastSeenAt")] string LastSeenAt,
    [property: JsonPropertyName("revokedAt")] string? RevokedAt,
    [property: JsonPropertyName("createdAt")] string CreatedAt);

public sealed record SyncSessionContext(
    NpgsqlConnection Connection,
    NpgsqlTransaction Transaction,
    CallerContext Caller,
    IServiceProvider Services,
    Guid[] Stores,
    bool Mobile);

public abstract class SyncEntity(string name, string permission)
{
    public string Name => name;
    public string Permission => permission;
    public virtual string? AuditType => null;

    public abstract SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take);
    public abstract Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct);
    public virtual Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) => Task.FromResult(new List<Guid>());

    protected static SqlQueryBuilder Positions(
        SyncSessionContext s,
        string table,
        Action<SqlQueryBuilder> appendWhere,
        SyncPosition? after,
        DateTime horizon,
        int take)
    {
        var qb = new SqlQueryBuilder($"select t.updated_at, t.id from {table} t where t.tenant_id = ")
            .BindTenant(s.Caller, "t.");
        qb.Push(" and t.deleted_at is null");
        appendWhere(qb);
        qb.Push(" and t.updated_at <= ").Bind(new DateTimeOffset(DateTime.SpecifyKind(horizon, DateTimeKind.Utc)));
        if (after is { } last)
        {
            qb.Push(" and (t.updated_at, t.id) > (")
              .Bind(new DateTimeOffset(DateTime.SpecifyKind(last.At, DateTimeKind.Utc)))
              .Push(", ")
              .Bind(last.Id)
              .Push(")");
        }
        return qb.Push(" order by t.updated_at, t.id limit ").Bind(take);
    }

    protected static async Task<List<Guid>> QueryAliveIdsAsync(
        SyncSessionContext s,
        string table,
        Guid[] ids,
        CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql($"select id from {table} where tenant_id = $1 and company_uuid = $2 and id = any($3) and deleted_at is null", s.Transaction);
        var list = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
            list.Add(r.GetGuid(0));
        return list;
    }
}

public sealed class ResourceSyncEntity(
    string name,
    ResourceSpec spec,
    Action<SyncSessionContext, SqlQueryBuilder>? extraScope = null)
    : SyncEntity(name, spec.ActionPermission("read"))
{
    private readonly string _selectByIds = $"""
        select id, {string.Join(", ", spec.Fields.Select(f => f.SqlColumn))}
        from {spec.Table}
        where tenant_id = $1 and company_uuid = $2 and id = any($3) and deleted_at is null
        """;

    public override string? AuditType => spec.Entity;

    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, spec.Table, qb =>
        {
            qb.Push(" and t.updated_at is not null");
            extraScope?.Invoke(s, qb);
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql(_selectByIds, s.Transaction);
        var rows = await GenericCrudEngine.ReadRecordsAsync(cmd, [s.Caller.TenantId, s.Caller.CompanyUuid, ids], spec, ct);
        await GenericCrudEngine.LoadChildrenAsync(s.Connection, s.Caller.CompanyId, rows, ct, s.Transaction);
        if (spec.Hooks is not null)
            await spec.Hooks.PreloadAsync(s.Connection, s.Transaction, s.Caller, rows, ct);

        var dict = new Dictionary<Guid, JsonNode?>(rows.Count);
        foreach (var rec in rows)
            dict[rec.Id!.Value] = GenericCrudEngine.PresentRecord(s.Caller, rec, s.Services);
        return dict;
    }

    public override Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) =>
        QueryAliveIdsAsync(s, spec.Table, ids, ct);
}

public sealed class StockBalanceSyncEntity() : SyncEntity("stock_balance", "stock.read")
{
    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, "stock_balance", qb =>
        {
            if (s.Stores.Length > 0)
            {
                qb.Push(" and exists (select 1 from active_warehouse w where w.company_uuid = t.company_uuid and w.id = t.warehouse_id and w.store_id = any(")
                  .Bind(s.Stores).Push("))");
            }
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var canCost = s.Caller.Can(ProductsEndpoints.ViewCostPermission);
        var cmd = s.Connection.Sql("""
            select b.id, b.product_id, b.warehouse_id, w.store_id, b.quantity, b.reserved_quantity, b.average_cost, b.last_movement_at
            from stock_balance b
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            where b.tenant_id = $1 and b.company_uuid = $2 and b.id = any($3)
            """, s.Transaction);

        var dict = new Dictionary<Guid, JsonNode?>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetGuid(0);
            var qty = r.GetDecimal(4);
            var res = r.GetDecimal(5);
            dict[id] = new JsonObject
            {
                ["id"] = id.ToString(),
                ["productId"] = r.GetGuid(1).ToString(),
                ["warehouseId"] = r.GetGuid(2).ToString(),
                ["storeId"] = r.GetGuid(3).ToString(),
                ["quantity"] = Math.Round(qty, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["reserved"] = Math.Round(res, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["available"] = Math.Round(qty - res, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                ["averageCost"] = canCost ? Math.Round(r.GetDecimal(6), 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture) : null,
                ["lastMovementAt"] = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            };
        }
        return dict;
    }
}

public sealed class CashSessionSyncEntity() : SyncEntity("cash_session", "cash_sessions.open")
{
    public override string? AuditType => "CashSession";

    public override SqlQueryBuilder BuildPage(SyncSessionContext s, SyncPosition? after, DateTime horizon, int take) =>
        Positions(s, "cash_session", qb =>
        {
            qb.Push(" and t.updated_at is not null and t.operator_id = ").Bind(s.Caller.UserId);
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            if (s.Mobile)
                qb.Push(" and t.status = 'open'");
            else
                qb.Push(" and (t.status = 'open' or t.opened_at >= ").Bind(DateTimeOffset.UtcNow.AddDays(-SyncFeed.Window)).Push(")");
        }, after, horizon, take);

    public override async Task<Dictionary<Guid, JsonNode?>> PresentAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return [];
        var cmd = s.Connection.Sql("""
            select id, store_id, financial_account_id, operator_id, status, opened_at, opening_amount,
                   closed_at, closing_amount_declared, closing_amount_expected, difference, closing_summary::text, notes, late_cash
            from cash_session
            where tenant_id = $1 and company_uuid = $2 and id = any($3)
            """, s.Transaction);

        var dict = new Dictionary<Guid, JsonNode?>(ids.Length);
        await using var r = await cmd.ExecuteReaderAsync([s.Caller.TenantId, s.Caller.CompanyUuid, ids], cancellationToken: ct);
        while (await r.ReadAsync(ct))
        {
            var resp = CashSessionsEndpoints.ReadSession(r);
            var json = JsonSerializer.Serialize(resp, AppJsonContext.Default.CashSessionResponse);
            dict[resp.Id] = JsonNode.Parse(json);
        }
        return dict;
    }

    public override Task<List<Guid>> AliveAsync(SyncSessionContext s, Guid[] ids, CancellationToken ct) =>
        QueryAliveIdsAsync(s, "cash_session", ids, ct);
}

public static class SyncFeed
{
    public const int DefaultLimit = 500;
    public const int MaxLimit = 1000;
    public const int Window = 90;
    public const int MobileWindow = 30;

    /// <summary>Rows newer than this wait for the next call; tests set it to TimeSpan.Zero.</summary>
    public static TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(5);

    private static readonly string[] ScopePermissions = ["products.view_cost", "sales.view_all", "service_orders.view_all"];

    public static readonly IReadOnlyList<SyncEntity> Entities =
    [
        new ResourceSyncEntity("store", RegistersEndpoints.StoreSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0) qb.Push(" and t.id = any(").Bind(s.Stores).Push(")");
        }),
        new ResourceSyncEntity("warehouse", RegistersEndpoints.WarehouseSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0) qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
        }),
        new ResourceSyncEntity("category", RegistersEndpoints.ProductCategorySpec),
        new ResourceSyncEntity("unit", RegistersEndpoints.UnitSpec),
        new ResourceSyncEntity("brand", RegistersEndpoints.BrandSpec),
        new ResourceSyncEntity("payment_method", RegistersEndpoints.PaymentMethodSpec),
        new ResourceSyncEntity("payment_term", RegistersEndpoints.PaymentTermSpec),
        new ResourceSyncEntity("product", ProductsEndpoints.ProductSpec),
        new ResourceSyncEntity("service_order_question", ServiceOrdersEndpoints.QuestionSpec),
        new StockBalanceSyncEntity(),
        new ResourceSyncEntity("partner", PartnersEndpoints.PartnerSpec, (_, qb) => qb.Push(" and t.is_customer")),
        new CashSessionSyncEntity(),
        new ResourceSyncEntity("sales_order", SalesEndpoints.OrderSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            var since = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)).AddDays(-(s.Mobile ? MobileWindow : Window));
            if (s.Mobile || !s.Caller.Can("sales.view_all"))
                qb.Push(" and t.seller_id = ").Bind(s.Caller.UserId);
            qb.Push(" and t.issue_date >= ").Bind(since);
        }),
        new ResourceSyncEntity("service_order", ServiceOrdersEndpoints.OrderSpec, (s, qb) =>
        {
            if (s.Stores.Length > 0)
                qb.Push(" and t.store_id = any(").Bind(s.Stores).Push(")");
            var since = DateTimeOffset.UtcNow.AddDays(-(s.Mobile ? MobileWindow : Window));
            if (s.Mobile || !s.Caller.Can("service_orders.view_all"))
                qb.Push(" and (t.technician_id = ").Bind(s.Caller.UserId).Push(" or t.attendant_id = ").Bind(s.Caller.UserId).Push(")");
            qb.Push(" and (t.status not in ('delivered', 'cancelled') or t.opened_at >= ").Bind(since).Push(")");
        }),
    ];

    // Bound lookahead so a full page does not fetch positions for the entire feed.
    internal const int PositionBatchSize = 3;

    internal static async Task<List<SyncPosition>[]> ReadPositionsAsync(
        SyncSessionContext session, SyncEntity[] entities, SyncCursor cursor, DateTime horizon, int take, CancellationToken ct)
    {
        var batch = new PgReadBatch(session.Connection, session.Transaction);
        foreach (var entity in entities)
            batch.Add(entity.BuildPage(session, cursor.Entities.GetValueOrDefault(entity.Name), horizon, take));

        var pages = new List<SyncPosition>[entities.Length];
        await using var reader = await batch.ExecuteReaderAsync(ct);
        for (var i = 0; i < pages.Length; i++)
        {
            if (i > 0 && !await reader.NextResultAsync(ct))
                throw new InvalidOperationException("Missing sync position result.");
            var page = pages[i] = [];
            while (await reader.ReadAsync(ct))
                page.Add(new SyncPosition(reader.GetFieldValue<DateTimeOffset>(0).UtcDateTime, reader.GetGuid(1)));
        }
        return pages;
    }

    public static string ScopeOf(CallerContext caller, IReadOnlyList<Guid> stores, bool mobile, string generation)
    {
        var sb = new StringBuilder(mobile ? "mobile|" : string.Empty);
        sb.Append(caller.TenantId).Append('|').Append(caller.CompanyUuid).Append('|').Append(caller.UserId).Append('|');
        sb.Append(string.Join(",", stores.Select(s => s.ToString()).Order(StringComparer.Ordinal))).Append('|');
        foreach (var e in Entities.Where(e => caller.Can(e.Permission)))
            sb.Append(e.Name).Append(',');
        sb.Append('|');
        foreach (var p in ScopePermissions.Where(caller.Can))
            sb.Append(p).Append(',');
        if (generation.Length > 0) sb.Append('|').Append(generation);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    public static JsonObject MakeChange(string entity, string op, Guid id, JsonNode? data = null)
    {
        var obj = new JsonObject
        {
            ["entity"] = entity,
            ["op"] = op,
            ["id"] = id.ToString()
        };
        if (data is not null)
            obj["data"] = data;
        return obj;
    }
}

public static class SyncEvents
{
    public static TimeSpan Gather { get; set; } = TimeSpan.FromSeconds(1);
    public static TimeSpan Ping { get; set; } = TimeSpan.FromSeconds(25);
}

public static class SyncEndpoints
{
    private const string UsersRead = "users.read";
    private const string UsersUpdate = "users.update";

    private static readonly HashSet<string> ValidPlatforms = new(StringComparer.Ordinal) { "ios", "android", "windows" };

    public static void MapSyncEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/sync").WithTags("Sync");

        group.MapGet("/changes", GetChangesAsync)
            .WithSummary("Fetch incremental entity changes since a cursor");

        group.MapGet("/events", StreamEventsAsync)
            .WithSummary("Subscribe to real-time tenant sync events via Server-Sent Events (SSE)");

        group.MapGet("/devices", ListDevicesAsync)
            .WithSummary("List registered sync devices");

        group.MapGet("/devices/{id}", GetDeviceAsync)
            .WithSummary("Get a registered sync device by id");

        group.MapPut("/devices/{id}", PutDeviceAsync)
            .WithSummary("Register or update a sync device by id");

        group.MapDelete("/devices/{id}", RevokeDeviceAsync)
            .WithSummary("Revoke a registered sync device");
    }

    private static ProblemException DeviceRevoked() =>
        ProblemException.Unauthorized("device_revoked", "Este aparelho foi desconectado: entre de novo.");

    private static ProblemException DeviceConflict() =>
        ProblemException.Conflict("device_conflict", "Este aparelho está registrado para outro usuário.");

    private static async Task CheckDeviceQueryAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var text = query["deviceId"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!Guid.TryParse(text.Trim(), out var deviceId))
            throw ProblemException.Invalid("deviceId", "Informe um id válido.");

        var cmd = conn.Sql("select user_id, revoked_at from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3", tx);
        await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: ct);
        if (!await r.ReadAsync(ct)) return;
        var ownerId = r.GetGuid(0);
        var revoked = !r.IsDBNull(1);
        if (revoked) throw DeviceRevoked();
        if (ownerId != caller.UserId) throw DeviceConflict();
    }

    // ---- GET /v1/sync/changes

    private static async Task<IResult> GetChangesAsync(HttpContext ctx, DbSession db, AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
        var query = ctx.Request.Query;

        var profileRaw = query["profile"].FirstOrDefault();
        var mobile = profileRaw switch
        {
            null or "" or "desktop" => false,
            "mobile" => true,
            _ => throw ProblemException.Invalid("profile", "Informe desktop ou mobile.")
        };

        var limit = SyncFeed.DefaultLimit;
        var limitRaw = query["limit"].FirstOrDefault();
        if (!string.IsNullOrEmpty(limitRaw))
        {
            if (!int.TryParse(limitRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ||
                parsed < 1 || parsed > SyncFeed.MaxLimit)
            {
                throw ProblemException.Invalid("limit", "Informe um limite de 1 a 1000.");
            }
            limit = parsed;
        }

        var stores = caller.Access.StoreIds;
        var scope = SyncFeed.ScopeOf(caller, stores, mobile, settings.SyncGeneration);
        var cursor = SyncCursor.Decode(query["since"].FirstOrDefault(), scope);
        var horizon = DateTime.UtcNow - SyncFeed.Settle;

        var payload = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await CheckDeviceQueryAsync(conn, null, caller, query, token);

            var changes = new JsonArray();
            var more = false;
            var remaining = limit;

            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var session = new SyncSessionContext(conn, tx, caller, ctx.RequestServices, stores, mobile);

            var checkpoint = await cursor.BindScopeAndCheckHistoryAsync(session, token);
            var allowed = SyncFeed.Entities.Where(e => caller.Can(e.Permission));
            foreach (var group in allowed.Chunk(SyncFeed.PositionBatchSize))
            {
                if (remaining == 0) break;
                var pages = await SyncFeed.ReadPositionsAsync(session, group, cursor, horizon, remaining + 1, token);
                for (var i = 0; i < group.Length && remaining > 0; i++)
                {
                    var entity = group[i];
                    var page = pages[i];
                    // Earlier entities may have consumed part of this batch's original budget.
                    if (page.Count > remaining)
                    {
                        page.RemoveRange(remaining, page.Count - remaining);
                        more = true;
                    }
                    if (page.Count == 0) continue;

                    var views = await entity.PresentAsync(session, page.Select(p => p.Id).ToArray(), token);
                    cursor.Entities[entity.Name] = page[^1];
                    foreach (var pos in page)
                    {
                        if (views.TryGetValue(pos.Id, out var view))
                        {
                            changes.Add((JsonNode)SyncFeed.MakeChange(entity.Name, "upsert", pos.Id, view));
                            remaining--;
                        }
                    }
                }
            }

            if (remaining == 0)
            {
                more = true;
            }
            else
            {
                var byType = SyncFeed.Entities
                    .Where(e => e.AuditType is not null && caller.Can(e.Permission))
                    .ToDictionary(e => e.AuditType!, StringComparer.Ordinal);
                var kinds = byType.Keys.ToArray();
                if (kinds.Length > 0)
                {
                    var delCmd = conn.Sql($"""
                        select r.revision_id, r.entity_type, r.entity_id, v."timestamp"
                        from audit_record r
                        join audit_revision v on v.company_uuid = r.company_uuid and v.id = r.revision_id
                        where r.tenant_id = $1 and r.company_uuid = $2 and r.rev_type = 2 and r.revision_id > $3 and r.entity_type = any($4)
                        order by r.revision_id
                        limit {remaining + 1}
                        """, tx);

                    var rawDeletes = new List<(long RevId, string EntityType, Guid EntityId, long Timestamp)>();
                    await using (var r = await delCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, cursor.Deletes, kinds], cancellationToken: token))
                    {
                        while (await r.ReadAsync(token))
                            rawDeletes.Add((r.GetInt64(0), r.GetString(1), r.GetGuid(2), r.GetInt64(3)));
                    }

                    var untilMs = new DateTimeOffset(DateTime.SpecifyKind(horizon, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                    var found = rawDeletes.TakeWhile(d => d.Timestamp <= untilMs).ToList();
                    var delFull = found.Count > remaining;
                    if (delFull) found.RemoveAt(remaining);

                    if (found.Count > 0)
                    {
                        var alive = new HashSet<Guid>();
                        foreach (var grp in found.GroupBy(d => d.EntityType))
                        {
                            var aliveIds = await byType[grp.Key].AliveAsync(session, grp.Select(d => d.EntityId).Distinct().ToArray(), token);
                            alive.UnionWith(aliveIds);
                        }
                        cursor.Deletes = found[^1].RevId;
                        foreach (var d in found)
                        {
                            if (!alive.Contains(d.EntityId))
                                changes.Add((JsonNode)SyncFeed.MakeChange(byType[d.EntityType].Name, "delete", d.EntityId));
                        }
                    }
                    more |= delFull;
                }
            }

            if (changes.Count != 0 || cursor.Checkpoint == null) cursor.Checkpoint = checkpoint;
            await tx.CommitAsync(token);

            return new JsonObject
            {
                ["cursor"] = cursor.Encode(),
                ["more"] = more,
                ["scope"] = scope,
                ["changes"] = changes
            };
        }, ct);

        return Results.Text(payload.ToJsonString(), "application/json");
    }

    // ---- GET /v1/sync/events

    private static DateTime? ReadJwtExpiry(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.Length <= 7) return null;
        var token = header[7..].Trim();
        var parts = token.Split('.');
        if (parts.Length < 2) return null;
        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            if (JsonNode.Parse(json) is JsonObject obj &&
                obj.TryGetPropertyValue("exp", out var expNode) &&
                expNode is JsonValue jv && jv.TryGetValue<long>(out var expSec))
            {
                return DateTimeOffset.FromUnixTimeSeconds(expSec).UtcDateTime;
            }
        }
        catch
        {
            // ignore malformed token payload (already verified by JwtService)
        }
        return null;
    }

    private static async Task StreamEventsAsync(HttpContext ctx, DbSession db, Changes changes, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "products.read", ct);
        await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await CheckDeviceQueryAsync(conn, null, caller, ctx.Request.Query, token);
            return 0;
        }, ct);

        var readable = SyncFeed.Entities.Where(e => caller.Can(e.Permission)).Select(e => e.Name).ToList();
        using var subscription = changes.Subscribe(caller.CompanyId);
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct, changes.Done);

        if (ReadJwtExpiry(ctx.Request) is { } expires && expires > DateTime.MinValue)
        {
            var left = expires - DateTime.UtcNow;
            end.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }

        var response = ctx.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        try
        {
            await response.WriteAsync("retry: 5000\n: ok\n\n", end.Token);
            await response.Body.FlushAsync(end.Token);

            var pending = new SortedSet<string>(StringComparer.Ordinal);
            var ready = subscription.Ready(end.Token);
            var ping = Task.Delay(SyncEvents.Ping, end.Token);
            Task? gather = null;

            while (!end.IsCancellationRequested)
            {
                var first = await Task.WhenAny(gather is null ? [ready, ping] : [ready, ping, gather]);
                if (end.IsCancellationRequested) break;

                if (first == ready)
                {
                    foreach (var entity in subscription.Take())
                    {
                        foreach (var name in readable)
                        {
                            if (entity == SyncedTables.All || entity == name)
                                pending.Add(name);
                        }
                    }
                    if (pending.Count > 0)
                        gather ??= Task.Delay(SyncEvents.Gather, end.Token);
                    ready = subscription.Ready(end.Token);
                }
                else if (first == gather)
                {
                    gather = null;
                    var arr = new JsonArray();
                    foreach (var e in pending) arr.Add((JsonNode?)JsonValue.Create(e));
                    pending.Clear();
                    var data = new JsonObject { ["entities"] = arr }.ToJsonString();
                    await response.WriteAsync($"event: change\ndata: {data}\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
                else
                {
                    ping = Task.Delay(SyncEvents.Ping, end.Token);
                    await response.WriteAsync(": ping\n\n", end.Token);
                    await response.Body.FlushAsync(end.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- Devices endpoints

    private static Guid ParseRouteId(string raw) =>
        Guid.TryParse(raw, out var id) ? id : throw ProblemException.Invalid("id", "Informe um id válido.");

    private static async Task<IResult> PutDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, ct);

        var errors = new ValidationErrors();
        void MaxLen(string field, string? value, int max)
        {
            if (value is not null && value.EnumerateRunes().Count() > max)
                errors.Add(field, $"tamanho deve ser entre 0 e {max}");
        }

        var platform = AuthParitySupport.OptionalString(body, "platform");
        if (platform is null)
            errors.Add("platform", "não deve ser nulo");
        else if (!ValidPlatforms.Contains(platform))
            errors.Add("platform", "deve corresponder a \"ios|android|windows\"");

        var name = AuthParitySupport.OptionalString(body, "name");
        var appVersion = AuthParitySupport.OptionalString(body, "appVersion");
        var pushTokenSent = body.TryGetPropertyValue("pushToken", out var ptNode) && ptNode is not null;
        var pushToken = pushTokenSent ? ptNode!.GetValue<string>() : null;

        MaxLen("name", name, 100);
        MaxLen("appVersion", appVersion, 30);
        MaxLen("pushToken", pushToken, 255);

        long pendingLong = 0;
        if (body.TryGetPropertyValue("pending", out var pendNode) && pendNode is not null)
        {
            if (pendNode is JsonValue jv && jv.TryGetValue<long>(out var p))
                pendingLong = p;
            else
                errors.Add("pending", "Informe de 0 a 1000000.");
        }
        if (pendingLong is < 0 or > 1_000_000)
            errors.Add("pending", "Informe de 0 a 1000000.");

        errors.ThrowIfAny();
        caller.Require("products.read");

        var pending = (int)pendingLong;
        SyncDeviceResponse result;
        bool created;

        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            {
                var lockCmd = tx.Sql(
                "select user_id, number, push_token, revoked_at, created_at from sync_device where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 for update");
                await using var r = await lockCmd.ExecuteReaderAsync([caller.CompanyId, deviceId], cancellationToken: ct);
                if (!await r.ReadAsync(ct))
                {
                    created = true;
                    await r.CloseAsync();

                    await tx.Sql("select pg_advisory_xact_lock(hashtext($1))").ExecuteAsync(["sync_device:" + caller.CompanyId], ct);

                    int nextNum;
                    {
                        var numCmd = tx.Sql("select coalesce(max(number), 0) + 1 from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)");
                        nextNum = Convert.ToInt32(await numCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid], ct), CultureInfo.InvariantCulture);
                    }

                    var initialPush = string.IsNullOrEmpty(pushToken) ? null : pushToken;
                    await tx.Sql("""
                        insert into sync_device (
                            company_uuid, id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, created_at)
                        values (public.core_company($1), $2, $3, $4, $5, $6, $7, $8, $9, $10, $10)
                        """).ExecuteAsync([
                        caller.CompanyId,
                        deviceId,
                        caller.UserId,
                        nextNum,
                        platform!,
                        name,
                        appVersion,
                        initialPush,
                        pending,
                        tx.Now
                    ], ct);

                    result = new SyncDeviceResponse(
                        deviceId, caller.UserId, nextNum, platform!, name, appVersion,
                        !string.IsNullOrEmpty(initialPush), pending,
                        FormatInstant(tx.Now), null, FormatInstant(tx.Now));
                }
                else
                {
                    created = false;
                    var existingUserId = r.GetGuid(0);
                    var existingNumber = r.GetInt32(1);
                    var existingPush = r.IsDBNull(2) ? null : r.GetString(2);
                    var revokedAt = r.IsDBNull(3) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(3);
                    var createdAt = r.GetFieldValue<DateTimeOffset>(4);
                    await r.CloseAsync();

                    if (revokedAt.HasValue) throw DeviceRevoked();
                    if (existingUserId != caller.UserId) throw DeviceConflict();

                    var newPush = pushTokenSent
                        ? (string.IsNullOrEmpty(pushToken) ? null : pushToken)
                        : existingPush;

                    await tx.Sql("""
                        update sync_device
                        set platform = $1, name = $2, app_version = $3, push_token = $4, pending = $5, last_seen_at = $6
                        where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $7 and deleted_at is null)
                          and id = $8
                        """).ExecuteAsync([
                        platform!,
                        name,
                        appVersion,
                        newPush,
                        pending,
                        tx.Now,
                        caller.CompanyId,
                        deviceId
                    ], ct);

                    result = new SyncDeviceResponse(
                        deviceId, existingUserId, existingNumber, platform!, name, appVersion,
                        !string.IsNullOrEmpty(newPush), pending,
                        FormatInstant(tx.Now), null, FormatInstant(createdAt));
                }
            }
            await tx.CommitAsync(ct);
        }

        if (created)
        {
            ctx.Response.Headers.Location = "/v1/sync/devices/" + deviceId;
            return Results.Json(result, AppJsonContext.Default.SyncDeviceResponse, statusCode: StatusCodes.Status201Created);
        }
        return Results.Json(result, AppJsonContext.Default.SyncDeviceResponse);
    }

    private static async Task<IResult> ListDevicesAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var userId = caller.UserId;
        var userRaw = ctx.Request.Query["userId"].FirstOrDefault();
        if (!string.IsNullOrEmpty(userRaw))
        {
            if (!Guid.TryParse(userRaw, out userId))
                throw ProblemException.Invalid("userId", "Informe um id válido.");
        }
        if (userId != caller.UserId)
            caller.Require(UsersRead);

        var items = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                  and user_id = $2
                order by number
                """);
            var list = new List<SyncDeviceResponse>();
            await using var r = await cmd.ExecuteReaderAsync([caller.CompanyId, userId], cancellationToken: token);
            while (await r.ReadAsync(token))
                list.Add(ReadDevice(r));
            return list.ToArray();
        }, ct);

        return Results.Json(items, AppJsonContext.Default.SyncDeviceResponseArray);
    }

    private static async Task<IResult> GetDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);

        var device = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var cmd = conn.Sql("""
                select id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at
                from sync_device
                where tenant_id = $1 and company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and id = $3
                """);
            await using var r = await cmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: token);
            return await r.ReadAsync(token) ? ReadDevice(r) : null;
        }, ct);

        if (device is null || (device.UserId != caller.UserId && !caller.Can(UsersRead)))
            throw ProblemException.NotFound();

        return Results.Json(device, AppJsonContext.Default.SyncDeviceResponse);
    }

    private static async Task<IResult> RevokeDeviceAsync(HttpContext ctx, string id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        var deviceId = ParseRouteId(id);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        Guid ownerId;
        bool alreadyRevoked;
        {
            var sel = tx.Sql("select user_id, revoked_at from sync_device where tenant_id = $1 and company_uuid = $2 and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null) and id = $3 for update");
            await using var r = await sel.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, deviceId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound();
            ownerId = r.GetGuid(0);
            alreadyRevoked = !r.IsDBNull(1);
        }

        if (ownerId != caller.UserId)
        {
            if (!caller.Can(UsersRead)) throw ProblemException.NotFound();
            caller.Require(UsersUpdate);
        }

        if (!alreadyRevoked)
        {
            var upd = tx.Sql(
                "update sync_device set revoked_at = $1, push_token = null where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $2 and deleted_at is null) and id = $3");
            await upd.ExecuteAsync([tx.Now, caller.CompanyId, deviceId], ct);
        }

        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static SyncDeviceResponse ReadDevice(DbDataReader r) => new(
        Id: r.GetGuid(0),
        UserId: r.GetGuid(1),
        Number: r.GetInt32(2),
        Platform: r.GetString(3),
        Name: r.IsDBNull(4) ? null : r.GetString(4),
        AppVersion: r.IsDBNull(5) ? null : r.GetString(5),
        HasPushToken: !r.IsDBNull(6) && !string.IsNullOrEmpty(r.GetString(6)),
        Pending: r.GetInt32(7),
        LastSeenAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(8)),
        RevokedAt: r.IsDBNull(9) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(9)),
        CreatedAt: FormatInstant(r.GetFieldValue<DateTimeOffset>(10)));

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
