using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.Brands;
using Decisao.Api.Features.CashSessions;
using Decisao.Api.Features.Partners;
using Decisao.Api.Features.PaymentMethods;
using Decisao.Api.Features.PaymentTerms;
using Decisao.Api.Features.ProductCategories;
using Decisao.Api.Features.Products;
using Decisao.Api.Features.SalesOrders;
using Decisao.Api.Features.ServiceOrderQuestions;
using Decisao.Api.Features.ServiceOrders;
using Decisao.Api.Features.Stores;
using Decisao.Api.Features.Units;
using Decisao.Api.Features.Warehouses;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Sync;

// What an offline client (the desktop, docs/12 §3) keeps of the company: GET /v1/sync/changes
// answers the records that changed since a cursor, entity by entity, each one as GET
// /{resource}/{id} answers it, and the ones deleted since.
//
// The cursor is opaque to the client: base64 of the (updated_at, id) of the last row answered of
// each entity, the last revision of the deletes it read, and the scope it was made for. Rows
// are read in that order and only up to five seconds ago, so a transaction that wrote an older
// updated_at and committed later is still read: a row may come twice, which the client takes
// as an upsert. A delete comes from the history (audit_record, rev_type 2), the one place every
// delete of a record is written; a record deleted and then restored is not answered as deleted.
//
// The scope is a hash of what the caller sees (the stores of their membership, the permissions
// the entities need and the ones that hide parts of them, the profile): when it changes, a
// cursor made for the old one answers 410 sync_reset and the client loads everything again.
//
// The profile mobile (?profile=mobile, docs/13 §3.2) keeps less, for a phone: only the caller's
// own sales of the last 30 days (even with sales.view_all), the open service orders that are
// theirs and theirs of the last 30 days, and only the open cash sessions.

/// <summary>Where an entity was left: the updated_at and the id of its last row</summary>
public sealed record Position([property: JsonPropertyName("t")] DateTime At, [property: JsonPropertyName("i")] Guid Id);

public sealed class Cursor
{
    // Written with the defaults of System.Text.Json (the names are its [JsonPropertyName])
    private static readonly JsonSerializerOptions Json = JsonConventions.Defaults();

    /// <summary>The version of the cursor: another one answers 410</summary>
    public const int Current = 1;

    [JsonPropertyName("v")]
    public int Version { get; set; } = Current;

    [JsonPropertyName("s")]
    public string Scope { get; set; } = "";

    [JsonPropertyName("e")]
    public Dictionary<string, Position> Entities { get; set; } = [];

    /// <summary>The last revision of the history whose deletes were read</summary>
    [JsonPropertyName("d")]
    public long Deletes { get; set; }

    public string Encode() => Convert.ToBase64String(JsonConventions.SerializeToUtf8Bytes(this, Json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static Exception Reset() => new Problem(410, "sync_reset", "Recarregue os dados",
        "Os dados guardados mudaram de escopo ou estão velhos demais: carregue tudo de novo.").ToException();

    public static Cursor Decode(string? text, string scope)
    {
        if (string.IsNullOrEmpty(text))
        {
            return new Cursor { Scope = scope };
        }
        Cursor? read;
        try
        {
            var padded = text.Replace('-', '+').Replace('_', '/');
            read = JsonConventions.Deserialize<Cursor>(Convert.FromBase64String(padded + new string('=', (4 - padded.Length % 4) % 4)), Json);
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            read = null;
        }
        if (read is null)
        {
            throw Problem.Invalid("since", "Cursor inválido.").ToException();
        }
        if (read.Version != Current || read.Scope != scope)
        {
            throw Reset();
        }
        read.Entities ??= [];
        foreach (var (name, p) in read.Entities.ToList())
        {
            read.Entities[name] = p with { At = p.At.ToUniversalTime() };
        }
        return read;
    }
}

/// <summary>A sync of a caller: what they see</summary>
public sealed record SyncSession(AppDbContext Db, Caller Caller, IReadOnlyList<Guid> Stores, bool Mobile);

/// <summary>A kind of row the client keeps</summary>
public abstract class SyncEntity(string name, string permission)
{
    public string Name => name;
    public string Permission => permission;

    /// <summary>The type of its deletes in the history; null when it has none (the balances)</summary>
    public virtual string? AuditType => null;

    /// <summary>The rows after the position, up to the horizon, in the order of the cursor</summary>
    public abstract Task<List<Position>> Page(SyncSession s, Position? after, DateTime horizon, int take, CancellationToken ct);

    /// <summary>The rows by id, as their GET answers them</summary>
    public abstract Task<Dictionary<Guid, JsonNode?>> Present(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct);

    /// <summary>Which of the ids are there (a record restored after its delete)</summary>
    public virtual Task<List<Guid>> Alive(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct) => Task.FromResult(new List<Guid>());

    /// <summary>A row of the cursor, as the queries project it</summary>
    protected sealed class Row
    {
        public DateTime At { get; init; }
        public Guid Id { get; init; }
    }

    protected static async Task<List<Position>> Positions<T>(IQueryable<T> query, Expression<Func<T, Row>> position, Position? after,
        DateTime horizon, int take, CancellationToken ct) where T : class
    {
        // (updated_at, id) > (t, i), as the index of the sync reads it
        var rows = query.Select(position).Where(p => p.At <= horizon);
        if (after is { } last)
        {
            var (at, id) = (last.At, last.Id);
            rows = rows.Where(p => p.At > at || (p.At == at && p.Id > id));
        }
        return (await rows.OrderBy(p => p.At).ThenBy(p => p.Id).Take(take).ToListAsync(ct)).Select(p => new Position(p.At, p.Id)).ToList();
    }
}

/// <summary>An entity of a resource: its rows as the GET of the resource presents them</summary>
public sealed class ResourceEntity<TResource, TEntity, TRequest, TResponse>(string name,
    Func<SyncSession, IQueryable<TEntity>, IQueryable<TEntity>>? scope = null)
    : SyncEntity(name, new TResource().Action("read"))
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    private static readonly TResource Resource = new();

    public override string? AuditType => Resource.Entity;

    public override Task<List<Position>> Page(SyncSession s, Position? after, DateTime horizon, int take, CancellationToken ct)
    {
        var query = s.Db.Set<TEntity>().AsNoTracking().Where(e => e.UpdatedAt != null);
        return Positions(scope is null ? query : scope(s, query), e => new Row { At = e.UpdatedAt!.Value, Id = e.Id }, after, horizon, take, ct);
    }

    public override async Task<Dictionary<Guid, JsonNode?>> Present(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var records = await Resource.Query(s.Db).AsNoTracking().Where(e => ids.Contains(e.Id)).ToListAsync(ct);
        return records.ToDictionary(r => r.Id, r => JsonConventions.ToNode(Resource.Present(r, s.Caller)));
    }

    public override Task<List<Guid>> Alive(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        s.Db.Set<TEntity>().Where(e => ids.Contains(e.Id)).Select(e => e.Id).ToListAsync(ct);
}

/// <summary>A stock balance as GET /v1/stock/balances lists it, with its id</summary>
public sealed class BalanceEntity() : SyncEntity("stock_balance", "stock.read")
{
    public override Task<List<Position>> Page(SyncSession s, Position? after, DateTime horizon, int take, CancellationToken ct)
    {
        var query = s.Db.StockBalances.AsNoTracking();
        if (s.Stores.Count > 0)
        {
            query = query.Where(b => s.Db.Warehouses.Any(w => w.Id == b.WarehouseId && s.Stores.Contains(w.StoreId)));
        }
        return Positions(query, b => new Row { At = b.UpdatedAt, Id = b.Id }, after, horizon, take, ct);
    }

    public override async Task<Dictionary<Guid, JsonNode?>> Present(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        var cost = s.Caller.Can(SalesOrderResource.ViewCost);
        var rows = await (from b in s.Db.StockBalances.AsNoTracking()
            join w in s.Db.Warehouses on b.WarehouseId equals w.Id
            where ids.Contains(b.Id)
            select new { b.Id, b.ProductId, b.WarehouseId, w.StoreId, b.Quantity, b.ReservedQuantity, b.AverageCost, b.LastMovementAt })
            .ToListAsync(ct);
        return rows.ToDictionary(b => b.Id, b => (JsonNode?)new JsonObject
        {
            ["id"] = b.Id, ["productId"] = b.ProductId, ["warehouseId"] = b.WarehouseId, ["storeId"] = b.StoreId,
            ["quantity"] = JsonConventions.Scaled(b.Quantity, 4), ["reserved"] = JsonConventions.Scaled(b.ReservedQuantity, 4),
            ["available"] = JsonConventions.Scaled(b.Quantity - b.ReservedQuantity, 4),
            ["averageCost"] = cost ? JsonConventions.Scaled(b.AverageCost, 4) : null,
            ["lastMovementAt"] = JsonConventions.ToNode(b.LastMovementAt),
        });
    }
}

/// <summary>The cash sessions of the caller: the open ones and, on the desktop, the ones of the window</summary>
public sealed class CashSessionEntity() : SyncEntity("cash_session", "cash_sessions.open")
{
    public override string? AuditType => CashSessionResponse.EntityName;

    public override Task<List<Position>> Page(SyncSession s, Position? after, DateTime horizon, int take, CancellationToken ct)
    {
        var user = s.Caller.UserId;
        var query = s.Db.CashSessions.AsNoTracking().Where(c => c.UpdatedAt != null && c.OperatorId == user);
        if (s.Stores.Count > 0)
        {
            query = query.Where(c => s.Stores.Contains(c.StoreId));
        }
        var since = Clock.Now().AddDays(-SyncFeed.Window);
        query = s.Mobile ? query.Where(c => c.Status == "open") : query.Where(c => c.Status == "open" || c.OpenedAt >= since);
        return Positions(query, c => new Row { At = c.UpdatedAt!.Value, Id = c.Id }, after, horizon, take, ct);
    }

    public override async Task<Dictionary<Guid, JsonNode?>> Present(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        (await s.Db.CashSessions.AsNoTracking().Where(c => ids.Contains(c.Id)).ToListAsync(ct))
        .ToDictionary(c => c.Id, c => JsonConventions.ToNode(CashSessionResponse.Of(c)));

    public override Task<List<Guid>> Alive(SyncSession s, IReadOnlyList<Guid> ids, CancellationToken ct) =>
        s.Db.CashSessions.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct);
}

public static class SyncFeed
{
    /// <summary>What a client takes per call by default and at most</summary>
    public const int DefaultLimit = 500;

    public const int MaxLimit = 1000;

    /// <summary>Sales and service orders older than this stay on the server</summary>
    public const int Window = 90;

    /// <summary>The same of the profile mobile</summary>
    public const int MobileWindow = 30;

    /// <summary>
    /// Rows newer than this wait for the next call (a transaction may still be committing). The
    /// tests set it to zero, so what they wrote is answered at once.
    /// </summary>
    public static TimeSpan Settle { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>What hides part of a record (the costs) or widens what is seen: changing it reloads</summary>
    private static readonly string[] ScopePermissions = ["products.view_cost", "sales.view_all", "service_orders.view_all"];

    private static readonly SalesOrderResource Sales = new();
    private static readonly ServiceOrderResource Orders = new();

    private static IQueryable<T> Seen<T>(IQueryable<T> query, Expression<Func<T, bool>>? visible) =>
        visible is null ? query : query.Where(visible);

    /// <summary>
    /// The order is the one of the references: a store before its warehouses, a product before
    /// its balances, a customer before their sales
    /// </summary>
    public static readonly IReadOnlyList<SyncEntity> Entities =
    [
        new ResourceEntity<StoreResource, Store, StoreRequest, StoreResponse>("store",
            (s, q) => s.Stores.Count > 0 ? q.Where(e => s.Stores.Contains(e.Id)) : q),
        new ResourceEntity<WarehouseResource, Warehouse, WarehouseRequest, WarehouseResponse>("warehouse",
            (s, q) => s.Stores.Count > 0 ? q.Where(e => s.Stores.Contains(e.StoreId)) : q),
        new ResourceEntity<ProductCategoryResource, ProductCategory, ProductCategoryRequest, ProductCategoryResponse>("category"),
        new ResourceEntity<UnitResource, Unit, UnitRequest, UnitResponse>("unit"),
        new ResourceEntity<BrandResource, Brand, BrandRequest, BrandResponse>("brand"),
        new ResourceEntity<PaymentMethodResource, PaymentMethod, PaymentMethodRequest, PaymentMethodResponse>("payment_method"),
        new ResourceEntity<PaymentTermResource, PaymentTerm, PaymentTermRequest, PaymentTermResponse>("payment_term"),
        new ResourceEntity<ProductResource, Product, ProductRequest, ProductResponse>("product"),
        // The questionnaire of the opening of the orders
        new ResourceEntity<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>(
            "service_order_question"),
        new BalanceEntity(),
        new ResourceEntity<PartnerResource, Partner, PartnerRequest, PartnerResponse>("partner", (_, q) => q.Where(p => p.IsCustomer)),
        new CashSessionEntity(),
        new ResourceEntity<SalesOrderResource, SalesOrder, SalesOrderRequest, SalesOrderResponse>("sales_order", (s, q) =>
        {
            var user = s.Caller.UserId;
            if (s.Stores.Count > 0)
            {
                q = q.Where(o => s.Stores.Contains(o.StoreId));
            }
            var since = Clock.Today().AddDays(-(s.Mobile ? MobileWindow : Window));
            q = s.Mobile ? q.Where(o => o.SellerId == user) : Seen(q, Sales.Visible(s.Caller));
            return q.Where(o => o.IssueDate >= since);
        }),
        new ResourceEntity<ServiceOrderResource, ServiceOrder, ServiceOrderRequest, ServiceOrderResponse>("service_order", (s, q) =>
        {
            var user = s.Caller.UserId;
            if (s.Stores.Count > 0)
            {
                q = q.Where(o => s.Stores.Contains(o.StoreId));
            }
            var since = Clock.Now().AddDays(-(s.Mobile ? MobileWindow : Window));
            q = s.Mobile ? q.Where(o => o.TechnicianId == user || o.AttendantId == user) : Seen(q, Orders.Visible(s.Caller));
            return q.Where(o => (o.Status != "delivered" && o.Status != "cancelled") || o.OpenedAt >= since);
        }),
    ];

    /// <summary>The hash of what the caller sees</summary>
    public static string ScopeOf(Caller caller, IReadOnlyList<Guid> stores, bool mobile)
    {
        var text = new StringBuilder(mobile ? "mobile|" : "");
        text.Append(string.Join(",", stores.Select(s => s.ToString()).Order(StringComparer.Ordinal))).Append('|');
        foreach (var e in Entities.Where(e => caller.Can(e.Permission)))
        {
            text.Append(e.Name).Append(',');
        }
        text.Append('|');
        foreach (var p in ScopePermissions.Where(caller.Can))
        {
            text.Append(p).Append(',');
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16];
    }

    public static JsonObject Change(string entity, string op, Guid id, JsonNode? data = null)
    {
        var change = new JsonObject { ["entity"] = entity, ["op"] = op, ["id"] = id };
        if (data is not null)
        {
            change["data"] = data;
        }
        return change;
    }

    /// <summary>The rows of an entity after its position, up to limit (full: there are more)</summary>
    public static async Task<(List<JsonObject> Rows, bool Full)> Upserts(SyncSession s, SyncEntity e, Cursor cursor, DateTime horizon,
        int limit, CancellationToken ct)
    {
        // One more than asked: there are more
        var page = await e.Page(s, cursor.Entities.GetValueOrDefault(e.Name), horizon, limit + 1, ct);
        var full = page.Count > limit;
        if (full)
        {
            page.RemoveAt(limit);
        }
        if (page.Count == 0)
        {
            return ([], false);
        }
        var views = await e.Present(s, page.Select(p => p.Id).ToList(), ct);
        cursor.Entities[e.Name] = page[^1];
        return (page.Where(p => views.ContainsKey(p.Id)).Select(p => Change(e.Name, "upsert", p.Id, views[p.Id])).ToList(), full);
    }

    /// <summary>The deletes of the history after the cursor, up to limit (full: there are more)</summary>
    public static async Task<(List<JsonObject> Rows, bool Full)> Deletes(SyncSession s, Cursor cursor, DateTime horizon, int limit,
        CancellationToken ct)
    {
        var byType = Entities.Where(e => e.AuditType is not null && s.Caller.Can(e.Permission))
            .ToDictionary(e => e.AuditType!);
        var kinds = byType.Keys.ToList();
        var after = cursor.Deletes;
        var rows = await (from r in s.Db.AuditRecords.AsNoTracking()
            join v in s.Db.AuditRevisions on r.RevisionId equals v.Id
            where r.RevType == 2 && r.RevisionId > after && kinds.Contains(r.EntityType)
            orderby r.RevisionId
            select new { r.RevisionId, r.EntityType, r.EntityId, v.Timestamp }).Take(limit + 1).ToListAsync(ct);
        var until = new DateTimeOffset(horizon).ToUnixTimeMilliseconds();
        // Not yet: the ones after it wait as well, in the order of the history
        var found = rows.TakeWhile(r => r.Timestamp <= until).ToList();
        var full = found.Count > limit;
        if (full)
        {
            found.RemoveAt(limit);
        }
        if (found.Count == 0)
        {
            return ([], false);
        }
        // A record restored after its delete is there again: not a delete
        var alive = new HashSet<Guid>();
        foreach (var group in found.GroupBy(d => d.EntityType))
        {
            alive.UnionWith(await byType[group.Key].Alive(s, group.Select(d => d.EntityId).Distinct().ToList(), ct));
        }
        cursor.Deletes = found[^1].RevisionId;
        return (found.Where(d => !alive.Contains(d.EntityId)).Select(d => Change(byType[d.EntityType].Name, "delete", d.EntityId)).ToList(),
            full);
    }
}

/// <summary>
/// GET /v1/sync/changes?since=&amp;limit=&amp;profile=&amp;deviceId=: what changed since the cursor.
/// Without since, the first load. With more, call again with the cursor. 410 sync_reset: the
/// scope changed; load everything again.
/// </summary>
public sealed class SyncChanges(AppDbContext db, Authenticator authenticator) : EndpointWithoutRequest<JsonObject>
{
    public override void Configure()
    {
        Get("/v1/sync/changes");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await authenticator.Caller();
        caller.Company();
        caller.Require("products.read");
        var query = QueryParams.Of(HttpContext.Request);
        await Devices.Check(db, caller, query, ct);
        var mobile = query.Get("profile") switch
        {
            null or "desktop" => false,
            "mobile" => true,
            _ => throw Problem.Invalid("profile", "Informe desktop ou mobile.").ToException(),
        };
        var limit = SyncFeed.DefaultLimit;
        if (query.Get("limit") is { } text)
        {
            limit = int.TryParse(text, out var n) && n is >= 1 and <= SyncFeed.MaxLimit
                ? n
                : throw Problem.Invalid("limit", "Informe um limite de 1 a 1000.").ToException();
        }
        var session = new SyncSession(db, caller, caller.Access.StoreIds, mobile);
        var scope = SyncFeed.ScopeOf(caller, session.Stores, mobile);
        var cursor = Cursor.Decode(query.Get("since"), scope);
        var horizon = Clock.Now() - SyncFeed.Settle;
        var changes = new JsonArray();
        var (more, remaining) = (false, limit);
        // One snapshot for every entity: a sale and its stock come together
        await using (var read = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct))
        {
            foreach (var entity in SyncFeed.Entities.Where(e => caller.Can(e.Permission)))
            {
                if (remaining == 0)
                {
                    more = true;
                    break;
                }
                var (rows, full) = await SyncFeed.Upserts(session, entity, cursor, horizon, remaining, ct);
                rows.ForEach(r => changes.Add((JsonNode)r));
                remaining -= rows.Count;
                more |= full;
            }
            if (remaining == 0)
            {
                more = true;
            }
            else
            {
                var (rows, full) = await SyncFeed.Deletes(session, cursor, horizon, remaining, ct);
                rows.ForEach(r => changes.Add((JsonNode)r));
                more |= full;
            }
            await read.CommitAsync(ct);
        }
        await Send.OkAsync(new JsonObject { ["cursor"] = cursor.Encode(), ["more"] = more, ["scope"] = scope, ["changes"] = changes }, ct);
    }
}
