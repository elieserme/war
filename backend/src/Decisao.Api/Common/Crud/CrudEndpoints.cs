using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Common.Crud;

/// <summary>A revision of the history: the change, when, by whom, and the record after it</summary>
public sealed record RevisionResponse(long Revision, DateTime Timestamp, Guid? UserId, string Type, object Data);

/// <summary>The id of the path of a record route ({recordId}, so it does not bind over the id of the body)</summary>
[Decisao.Api.Common.Http.OptionalBody]
public sealed class RecordPath
{
    public string? RecordId { get; init; }
}

/// <summary>The shared work of the generic endpoints: the caller, the resource and the writes</summary>
public static class Crud
{
    public static async Task<Caller> Caller(this IEndpoint endpoint, string permission)
    {
        var caller = await endpoint.HttpContext.Resolve<Authenticator>().Caller();
        caller.Require(permission);
        caller.Company();
        return caller;
    }

    /// <summary>
    /// The caller with the permission and the id of the path, checked in the order of the Go API:
    /// 401 without a valid token, then 400 for a malformed id, then 403 without the permission
    /// </summary>
    public static async Task<(Caller Caller, Guid Id)> CallerAndId(this IEndpoint endpoint, string permission, string? pathId)
    {
        await endpoint.HttpContext.Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(pathId);
        return (await endpoint.Caller(permission), id);
    }

    public static CrudContext Context(this IEndpoint endpoint, Caller caller)
    {
        var services = endpoint.HttpContext.RequestServices;
        return new CrudContext(services.GetRequiredService<AppDbContext>(), services.GetRequiredService<AuditTrail>(), caller, services);
    }

    public static string Json(object value) => JsonConventions.SerializeAs(value);

    public static Task<List<RevisionResponse>> Revisions<TEntity, TRequest, TResponse>(Sql sql,
        CrudResource<TEntity, TRequest, TResponse> resource, Caller caller, SqlText records, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class =>
        Revisions(sql, data => resource.PresentHistory(data, caller), records, ct);

    /// <summary>
    /// The revisions of the records the statement selects (select ... from audit_record r where
    /// ..., see <see cref="History"/>), with their data as <paramref name="data"/> reads it
    /// </summary>
    public static async Task<List<RevisionResponse>> Revisions(Sql sql, Func<JsonNode, object> data, SqlText records,
        CancellationToken ct)
    {
        var rows = await sql.Rows(records, r => (Revision: r.GetInt64(0), At: r.GetInt64(1), User: r.IsDBNull(2) ? (Guid?)null : r.GetGuid(2),
            Type: r.GetInt16(3), Data: r.GetString(4)), ct);
        return rows.Select(r => new RevisionResponse(r.Revision, DateTimeOffset.FromUnixTimeMilliseconds(r.At).UtcDateTime,
            r.User, r.Type switch { 0 => "create", 1 => "update", _ => "delete" },
            data(JsonNode.Parse(r.Data)!))).ToList();
    }

    /// <summary>
    /// The audit records of the entity with their revision (revision_id, timestamp, user_id,
    /// rev_type, data), of the company, where the condition holds (on r)
    /// </summary>
    public static SqlText History(Sql sql, string entity, FormattableString? where = null)
    {
        var text = new SqlText("select r.revision_id, v.timestamp, v.user_id, r.rev_type, r.data from audit_record r"
            + " join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id where r.tenant_id = ")
            .Value(sql.TenantId).Push(" and r.entity_type = ").Value(entity);
        if (where is not null)
        {
            text.Push(" and (").Append(where).Push(")");
        }
        return text;
    }

    /// <summary>The condition (on r) of the records whose last revision is a delete</summary>
    public const string IsDeleted = "r.rev_type = 2 and r.revision_id = (select max(x.revision_id) from audit_record x"
        + " where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)";

    /// <summary>The revisions of the records, with their data as <paramref name="data"/> reads it</summary>
    public static async Task<List<RevisionResponse>> Revisions(AppDbContext db, Func<JsonNode, object> data,
        IQueryable<AuditRecord> records, CancellationToken ct)
    {
        var rows = await records
            .Join(db.AuditRevisions, r => r.RevisionId, v => v.Id, (r, v) => new { r.RevisionId, v.Timestamp, v.UserId, r.RevType, r.Data })
            .ToListAsync(ct);
        return rows.Select(r => new RevisionResponse(r.RevisionId, DateTimeOffset.FromUnixTimeMilliseconds(r.Timestamp).UtcDateTime,
            r.UserId, r.RevType switch { 0 => "create", 1 => "update", _ => "delete" },
            data(JsonNode.Parse(r.Data)!))).ToList();
    }

    /// <summary>
    /// Whether the caller sees the record of a snapshot of the history (their own, of their
    /// stores), by the same rule as the lists
    /// </summary>
    public static bool Sees<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource, Caller caller, string data)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class =>
        resource.Visible(caller) is null || resource.SeesSnapshot(caller, JsonNode.Parse(data)!);

    /// <summary>The records whose last revision is a delete</summary>
    public static IQueryable<AuditRecord> Deleted(AppDbContext db, string entity) =>
        db.AuditRecords.Where(r => r.EntityType == entity && r.RevType == 2
            && r.RevisionId == db.AuditRecords.Where(x => x.EntityType == r.EntityType && x.EntityId == r.EntityId).Max(x => x.RevisionId));

    /// <summary>The records of the resource the caller may see: select ... from the table t where ...</summary>
    public static SqlText Seen<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource, Sql sql,
        Caller caller)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var text = sql.From<TEntity>();
        resource.Scope(caller)?.Invoke(text);
        return text;
    }

    /// <summary>The records of the statement, with the children the answer shows</summary>
    public static async Task<List<TEntity>> Read<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        Sql sql, SqlText text, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var records = await sql.List<TEntity>(text, ct);
        await resource.Load(sql, records, ct);
        return records;
    }

    /// <summary>The record (with its children), or null when it does not exist or the caller may not see it</summary>
    public static async Task<TEntity?> Find<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        Sql sql, Caller caller, Guid id, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var text = Seen(resource, sql, caller).And($"t.id = {id}");
        return (await Read(resource, sql, text, ct)) is [var record] ? record : null;
    }

    /// <summary>The record (with its children) as stored, whoever sees it</summary>
    public static async Task<TEntity> Stored<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        Sql sql, Guid id, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class =>
        (await Read(resource, sql, sql.From<TEntity>($"t.id = {id}"), ct)).Single();

    /// <summary>The query of the resource limited to the records the caller may see (in SQL, not compiled per request)</summary>
    public static IQueryable<TEntity> Seen<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        AppDbContext db, Caller caller)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var query = resource.Query(db);
        return resource.Visible(caller) is { } visible ? query.Where(visible) : query;
    }

    /// <summary>The record, or null when it does not exist or the caller may not see it</summary>
    public static Task<TEntity?> Find<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        AppDbContext db, Caller caller, Guid id, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class =>
        Seen(resource, db, caller).FirstOrDefaultAsync(e => e.Id == id, ct);

    /// <summary>The conditions of <paramref name="where"/> after those of <paramref name="text"/>, its parameters renumbered</summary>
    public static void Append(SqlText text, SqlText where)
    {
        var offset = text.Args.Count;
        text.Push(System.Text.RegularExpressions.Regex.Replace(where.ToString(), @"\$(\d+)",
            m => "$" + (int.Parse(m.Groups[1].Value) + offset)));
        text.Args.AddRange(where.Args);
    }

    public static void CheckV7(Guid? id)
    {
        if (id is { } v && !Ids.IsV7(v))
        {
            throw Problem.BadRequest("JSON inválido: " + Ids.NotV7Message(v)).ToException();
        }
    }

    /// <summary>Inserts a new record from the request, with its hooks and history</summary>
    public static async Task<TEntity> Insert<TEntity, TRequest, TResponse>(CrudResource<TEntity, TRequest, TResponse> resource,
        CrudContext context, TRequest request, Guid id)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
    {
        var record = new TEntity { Id = id };
        resource.Apply(request, record, context);
        await resource.Validate(context, request, record, null);
        // What the hooks wrote through the context goes first
        await context.Db.SaveChangesAsync();
        var sql = context.Sql;
        await sql.Insert(record);
        await resource.SaveChildren(sql, record, null, default);
        await resource.AfterCreate(context, record);
        context.Trail.Record(resource.Entity, id, RevType.Create, resource.Snapshot(record));
        return record;
    }
}

public abstract class ListEndpoint<TResource, TEntity, TRequest, TResponse> : EndpointWithoutRequest<List<TResponse>>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    /// <summary>The conditions of a statement after those of another (renumbered after its parameters)</summary>
    internal static void Append(SqlText text, SqlText where) => Crud.Append(text, where);

    public override void Configure()
    {
        Get(Resource.Route);
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Action("read"));
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var sql = Resolve<Sql>();
        // The page of the records, then their children (one statement for each kind), and the
        // count of the same conditions
        var where = new SqlText();
        Resource.Scope(caller)?.Invoke(where);
        ListQuery.Filter(where, Resource.FieldsFor(caller), parameters, Resource.Extra, Resource.Search);
        await Resource.FilterList(sql, where, parameters, caller);
        var text = sql.From<TEntity>();
        Append(text, where);
        ListQuery.Order(text, Resource.FieldsFor(caller), parameters);
        text.Push(" limit ").Value(size).Push(" offset ").Value(page * size);
        var records = await Crud.Read(Resource, sql, text, ct);
        // A page that came short is the last one: the total is known without counting (most
        // lists of a company fit in one page). An empty page past the first still counts
        long total;
        if (records.Count < size && (page == 0 || records.Count > 0))
        {
            total = (long)page * size + records.Count;
        }
        else
        {
            var count = new SqlText("select count(*) from " + Table<TEntity>.Map.Name + " t where ");
            sql.Scope(count, Table<TEntity>.Map);
            Append(count, where);
            total = await sql.Scalar<long>(count, ct);
        }
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(records.Select(e => Resource.Present(e, caller)).ToList(), ct);
    }
}

/// <summary>
/// GET /{r}/export?format=csv (04 §1): the list as the screen filters and sorts it, every page,
/// as CSV (";" separated, UTF-8 with BOM, CRLF, the cells neutralized against formulas, as the
/// reports). The columns are the record's own fields as the list answers them (the hidden ones,
/// such as the cost without products.view_cost, stay hidden); the children and the nested
/// objects are left out. Above REPORT_MAX_ROWS rows it asks for a narrower filter (422
/// too_many_rows) rather than holding them all in memory.
/// </summary>
public abstract class ExportEndpoint<TResource, TEntity, TRequest, TResponse> : EndpointWithoutRequest
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Get(Resource.Route + "/export");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Action("read"));
        var parameters = QueryParams.Of(HttpContext.Request);
        if (parameters.Values("format").Any(f => f != "csv"))
        {
            throw Problem.Invalid("format", "Use format=csv.").ToException();
        }
        var sql = Resolve<Sql>();
        var limit = Resolve<Settings.AppSettings>().ReportMaxRows;
        var query = Crud.Seen(Resource, sql, caller);
        ListQuery.Filter(query, Resource.FieldsFor(caller), parameters, Resource.Extra, Resource.Search);
        await Resource.FilterList(sql, query, parameters, caller);
        ListQuery.Order(query, Resource.FieldsFor(caller), parameters);
        query.Push(" limit ").Value(limit + 1);
        var records = await Crud.Read(Resource, sql, query, ct);
        if (records.Count > limit)
        {
            throw new Problem(422, "too_many_rows", "Muitas linhas",
                $"A exportação passa de {limit} linhas. Filtre a lista e exporte de novo.").ToException();
        }
        var text = Http.Csv.Start();
        List<string>? keys = null;
        foreach (var record in records)
        {
            var item = JsonConventions.ToNode(Resource.Present(record, caller))!
                .AsObject();
            if (keys is null)
            {
                // The keys whose values are not lists nor objects
                keys = item.Where(p => p.Value is not (System.Text.Json.Nodes.JsonObject or System.Text.Json.Nodes.JsonArray))
                    .Select(p => p.Key).ToList();
                Http.Csv.Line(text, keys);
            }
            Http.Csv.Line(text, keys.Select(key => Exports.Cell(item[key], Exports.Decimals<TResponse>.Keys.Contains(key))));
        }
        if (keys is null)
        {
            // No row: the header of the fields alone
            Http.Csv.Line(text, Exports.Decimals<TResponse>.Scalars);
        }
        HttpContext.Response.Headers.ContentDisposition = $"attachment; filename=\"{Exports.Table(Resource.Entity)}-{Clock.Today():yyyy-MM-dd}.csv\"";
        await Send.BytesAsync(System.Text.Encoding.UTF8.GetBytes(text.ToString()), contentType: Http.Csv.ContentType, cancellation: ct);
    }
}

public static class Exports
{
    /// <summary>The name of the table of an entity (SalesOrder: sales_order), which names the file</summary>
    public static string Table(string entity) =>
        string.Concat(entity.Select((c, i) => char.IsUpper(c) ? (i > 0 ? "_" : "") + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>The fields of an answer, as its JSON names them: the decimal ones and the ones that are not lists nor objects</summary>
    public static class Decimals<T>
    {
        // The properties as the JSON of the API writes them, from the metadata made at build (no reflection)
        private static readonly IList<System.Text.Json.Serialization.Metadata.JsonPropertyInfo> Properties =
            Json.JsonConventions.Info<T>().Properties;

        private static string Name(System.Text.Json.Serialization.Metadata.JsonPropertyInfo p) => p.Name;

        public static readonly HashSet<string> Keys = Properties
            .Where(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) == typeof(decimal)).Select(Name).ToHashSet();

        public static readonly List<string> Scalars = Properties.Where(p =>
        {
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(Guid)
                || type == typeof(DateTime) || type == typeof(DateOnly) || type == typeof(TimeOnly);
        }).Select(Name).ToList();
    }

    /// <summary>
    /// The text of a value: decimals with a comma (pt-BR, as the reports), Sim/Não, instants in
    /// São Paulo time, null as empty
    /// </summary>
    public static string Cell(System.Text.Json.Nodes.JsonNode? value, bool isDecimal)
    {
        if (value is not System.Text.Json.Nodes.JsonValue scalar)
        {
            return "";
        }
        switch (scalar.GetValueKind())
        {
            case System.Text.Json.JsonValueKind.True:
                return "Sim";
            case System.Text.Json.JsonValueKind.False:
                return "Não";
            case System.Text.Json.JsonValueKind.String:
                break;
            default:
                return scalar.ToJsonString();
        }
        var text = scalar.GetValue<string>();
        if (isDecimal)
        {
            var dot = text.IndexOf('.');
            return dot < 0 ? text : text[..dot] + "," + text[(dot + 1)..];
        }
        if (text.Contains('T') && DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.RoundtripKind, out var at))
        {
            return Clock.Local(at.ToUniversalTime()).ToString("dd/MM/yyyy HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }
        return text;
    }
}

public abstract class CountEndpoint<TResource, TEntity, TRequest, TResponse> : EndpointWithoutRequest<long>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Get(Resource.Route + "/count");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Action("read"));
        // Only what the caller sees (their own records, the stores of their membership)
        var sql = Resolve<Sql>();
        var text = new SqlText("select count(*) from " + Table<TEntity>.Map.Name + " t where ");
        sql.Scope(text, Table<TEntity>.Map);
        Resource.Scope(caller)?.Invoke(text);
        await Send.OkAsync(await sql.Scalar<long>(text, ct), ct);
    }
}

public abstract class TrashEndpoint<TResource, TEntity, TRequest, TResponse> : EndpointWithoutRequest<List<RevisionResponse>>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Get(Resource.Route + "/trash");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Trash);
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var sql = Resolve<Sql>();
        long total;
        List<RevisionResponse> list;
        if (Resource.Scope(caller) is null)
        {
            var count = new SqlText("select count(*) from audit_record r where r.tenant_id = ").Value(sql.TenantId)
                .Push(" and r.entity_type = ").Value(Resource.Entity).Push(" and " + Crud.IsDeleted);
            total = await sql.Scalar<long>(count, ct);
            var page_ = Crud.History(sql, Resource.Entity, $"{new Raw(Crud.IsDeleted)}")
                .Push(" order by r.revision_id desc limit ").Value(size).Push(" offset ").Value(page * size);
            list = await Crud.Revisions(sql, Resource, caller, page_, ct);
        }
        else
        {
            // A caller who sees part of the records: the deleted ones are told apart by their snapshot
            var deleted = new SqlText("select r.revision_id, r.data from audit_record r where r.tenant_id = ").Value(sql.TenantId)
                .Push(" and r.entity_type = ").Value(Resource.Entity).Push(" and " + Crud.IsDeleted);
            var seen = (await sql.Rows(deleted, r => (Revision: r.GetInt64(0), Data: r.GetString(1)), ct))
                .Where(r => Crud.Sees(Resource, caller, r.Data)).Select(r => r.Revision).OrderByDescending(r => r).ToList();
            total = seen.Count;
            var shown = seen.Skip(page * size).Take(size).ToArray();
            list = await Crud.Revisions(sql, Resource, caller,
                Crud.History(sql, Resource.Entity, $"r.rev_type = 2 and r.revision_id = any({shown})"), ct);
        }
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(list.OrderByDescending(r => r.Revision).ToList(), ct);
    }
}

public abstract class GetEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<RecordPath, TResponse>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Get(Resource.Route + "/{recordId}");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(Resource.Action("read"), path.RecordId);
        var record = await Crud.Find(Resource, Resolve<Sql>(), caller, id, ct) ?? throw Problem.NotFound().ToException();
        await Send.OkAsync(Resource.Present(record, caller), ct);
    }
}

public abstract class CreateEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<TRequest, TResponse>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Post(Resource.Route);
    }

    public override async Task HandleAsync(TRequest request, CancellationToken ct)
    {
        await Resolve<Authenticator>().Caller();
        Crud.CheckV7(request.Id);
        var caller = await this.Caller(Resource.Action("create"));
        var context = this.Context(caller);
        var sql = context.Sql;
        if (Resource.ClientIds && request.Id is { } sent && await sql.Exists<TEntity>($"t.id = {sent}", ct))
        {
            // Sent again: what was created the first time, as it is now
            var stored = await Crud.Find(Resource, sql, caller, sent, ct) ?? throw Problem.NotFound().ToException();
            await Send.OkAsync(Resource.Present(stored, caller), ct);
            return;
        }
        TEntity record;
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            record = await Crud.Insert(Resource, context, request, request.Id ?? Ids.New());
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        var answer = await Crud.Stored(Resource, sql, record.Id, ct);
        HttpContext.Response.Headers.Location = Origin.Url(HttpContext.Request).TrimEnd('/') + "/" + record.Id;
        await Send.ResponseAsync(Resource.Present(answer, caller), 201, ct);
    }
}

public abstract class PutEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<TRequest, TResponse>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Put(Resource.Route + "/{recordId}");
    }

    public override async Task HandleAsync(TRequest request, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var id = Ids.FromPath(Route<string>("recordId", isRequired: false));
        if (!Ids.IsV7(id))
        {
            throw Problem.BadRequest(Ids.NotV7Message(id)).ToException();
        }
        caller.Company();
        var context = this.Context(caller);
        var sql = context.Sql;
        var created = false;
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            var existing = await Crud.Find(Resource, sql, caller, id, ct);
            // Not seen: a new record, unless it exists and the caller may not see it (404)
            if (existing is null && Resource.Scope(caller) is not null && await sql.Exists<TEntity>($"t.id = {id}", ct))
            {
                caller.Require(Resource.Action("update"));
                throw Problem.NotFound().ToException();
            }
            if (existing is null)
            {
                caller.Require(Resource.Action("create"));
                await Crud.Insert(Resource, context, request, id);
                created = true;
            }
            else
            {
                caller.Require(Resource.Action("update"));
                // The record as stored, apart from the one the request changes
                var original = await Crud.Stored(Resource, sql, id, ct);
                var before = Crud.Json(Resource.Snapshot(original));
                Resource.Apply(request, existing, context);
                await Resource.Validate(context, request, existing, original);
                var snapshot = Resource.Snapshot(existing);
                await context.Db.SaveChangesAsync(ct);
                await sql.Save(existing, original, ct);
                await Resource.SaveChildren(sql, existing, original, ct);
                if (Crud.Json(snapshot) != before)
                {
                    context.Trail.Record(Resource.Entity, id, RevType.Update, snapshot);
                }
            }
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        if (!created)
        {
            await Send.NoContentAsync(ct);
            return;
        }
        var answer = await Crud.Stored(Resource, sql, id, ct);
        HttpContext.Response.Headers.Location = Origin.Url(HttpContext.Request);
        await Send.ResponseAsync(Resource.Present(answer, caller), 201, ct);
    }
}

public abstract class DeleteEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<RecordPath>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Delete(Resource.Route + "/{recordId}");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(Resource.Action("delete"), path.RecordId);
        var context = this.Context(caller);
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            var record = await Crud.Find(Resource, context.Sql, caller, id, ct) ?? throw Problem.NotFound().ToException();
            await Resource.BeforeDelete(context, record);
            var snapshot = Resource.Snapshot(record);
            // What the hook wrote through the context goes first (the rows that refer to the record)
            await context.Db.SaveChangesAsync(ct);
            await context.Sql.Delete(record, ct);
            context.Trail.Record(Resource.Entity, id, RevType.Delete, snapshot);
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        await Send.NoContentAsync(ct);
    }
}

public abstract class RevisionsEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<RecordPath, List<RevisionResponse>>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Get(Resource.Route + "/{recordId}/revisions");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(Resource.Action("audit"), path.RecordId);
        var sql = Resolve<Sql>();
        // The history of a record the caller does not see is not theirs to read
        var latest = await sql.Scalar<string>($"select r.data from audit_record r where r.tenant_id = {sql.TenantId} and r.entity_type = {Resource.Entity} and r.entity_id = {id} order by r.revision_id desc limit 1", ct);
        if (latest is null ? await Crud.Find(Resource, sql, caller, id, ct) is null : !Crud.Sees(Resource, caller, latest))
        {
            throw Problem.NotFound().ToException();
        }
        var list = await Crud.Revisions(sql, Resource, caller,
            Crud.History(sql, Resource.Entity, $"r.entity_id = {id}").Push(" order by r.revision_id"), ct);
        await Send.OkAsync(list.OrderBy(r => r.Revision).ToList(), ct);
    }
}

public abstract class RestoreEndpoint<TResource, TEntity, TRequest, TResponse> : Endpoint<RecordPath, TResponse>
    where TResource : CrudResource<TEntity, TRequest, TResponse>, new()
    where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class
{
    protected static readonly TResource Resource = new();

    public override void Configure()
    {
        Post(Resource.Route + "/{recordId}/restore");
    }

    public override async Task HandleAsync(RecordPath path, CancellationToken ct)
    {
        var (caller, id) = await this.CallerAndId(Resource.Trash, path.RecordId);
        var context = this.Context(caller);
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            var sql = context.Sql;
            if (await sql.Exists<TEntity>($"t.id = {id}", ct))
            {
                throw new ConflictException();
            }
            var data = await sql.Scalar<string>($"select r.data from audit_record r where r.tenant_id = {sql.TenantId} and r.entity_type = {Resource.Entity} and r.entity_id = {id} and {new Raw(Crud.IsDeleted)} limit 1", ct)
                ?? throw Problem.NotFound().ToException();
            if (!Crud.Sees(Resource, caller, data))
            {
                throw Problem.NotFound().ToException();
            }
            await Crud.Insert(Resource, context, Resource.FromSnapshot(JsonNode.Parse(data)!), id);
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        var answer = await Crud.Stored(Resource, context.Sql, id, ct);
        await Send.OkAsync(Resource.Present(answer, caller), ct);
    }
}
