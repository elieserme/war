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

    public static string Json(object value) => JsonSerializer.Serialize(value, value.GetType(), JsonConventions.Options);

    public static Task<List<RevisionResponse>> Revisions<TEntity, TRequest, TResponse>(AppDbContext db,
        CrudResource<TEntity, TRequest, TResponse> resource, Caller caller, IQueryable<AuditRecord> records, CancellationToken ct)
        where TEntity : AuditedEntity, new() where TRequest : class, IHasId where TResponse : class =>
        Revisions(db, data => resource.PresentHistory(data, caller), records, ct);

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

    /// <summary>The records whose last revision is a delete</summary>
    public static IQueryable<AuditRecord> Deleted(AppDbContext db, string entity) =>
        db.AuditRecords.Where(r => r.EntityType == entity && r.RevType == 2
            && r.RevisionId == db.AuditRecords.Where(x => x.EntityType == r.EntityType && x.EntityId == r.EntityId).Max(x => x.RevisionId));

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
        context.Db.Set<TEntity>().Add(record);
        await context.Db.SaveChangesAsync();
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

    public override void Configure()
    {
        Get(Resource.Route);
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await this.Caller(Resource.Action("read"));
        var parameters = QueryParams.Of(HttpContext.Request);
        var (page, size) = parameters.Paging();
        var db = Resolve<AppDbContext>();
        // One query for the page with its children (EF pages the roots before joining them), and
        // the count, which leaves the includes out
        var query = Crud.Seen(Resource, db, caller).AsNoTracking();
        query = ListQuery.Filter(query, Resource.Fields, parameters, Resource.Extra, Resource.Search);
        query = await Resource.FilterList(db, query, parameters, caller);
        var total = await query.LongCountAsync(ct);
        var records = await ListQuery.Order(query, Resource.Fields, parameters).Skip(page * size).Take(size).ToListAsync(ct);
        Origin.Page(HttpContext, parameters, page, size, total);
        await Send.OkAsync(records.Select(e => Resource.Present(e, caller)).ToList(), ct);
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
        await this.Caller(Resource.Action("read"));
        await Send.OkAsync(await Resolve<AppDbContext>().Set<TEntity>().LongCountAsync(ct), ct);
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
        var db = Resolve<AppDbContext>();
        var deleted = Crud.Deleted(db, Resource.Entity);
        var total = await deleted.LongCountAsync(ct);
        var list = await Crud.Revisions(db, Resource, caller,
            deleted.OrderByDescending(r => r.RevisionId).Skip(page * size).Take(size), ct);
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
        var record = await Crud.Find(Resource, Resolve<AppDbContext>(), caller, id, ct) ?? throw Problem.NotFound().ToException();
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
        TEntity record;
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            record = await Crud.Insert(Resource, context, request, request.Id ?? Ids.New());
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        var answer = await Resource.Query(context.Db).AsNoTracking().FirstAsync(e => e.Id == record.Id, ct);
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
        var db = context.Db;
        var created = false;
        await using (var write = await Resolve<Writes>().Begin(caller.CompanyId, caller.UserId, ct))
        {
            var existing = await Crud.Find(Resource, db, caller, id, ct);
            // Not seen: a new record, unless it exists and the caller may not see it (404)
            if (existing is null && Resource.Visible(caller) is not null && await db.Set<TEntity>().AnyAsync(e => e.Id == id, ct))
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
                var before = Crud.Json(Resource.Snapshot(existing));
                var original = (TEntity)db.Entry(existing).OriginalValues.ToObject();
                Resource.Apply(request, existing, context);
                await Resource.Validate(context, request, existing, original);
                var snapshot = Resource.Snapshot(existing);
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
        var answer = await Resource.Query(db).AsNoTracking().FirstAsync(e => e.Id == id, ct);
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
            var record = await Crud.Find(Resource, context.Db, caller, id, ct) ?? throw Problem.NotFound().ToException();
            await Resource.BeforeDelete(context, record);
            var snapshot = Resource.Snapshot(record);
            context.Db.Set<TEntity>().Remove(record);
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
        var db = Resolve<AppDbContext>();
        var list = await Crud.Revisions(db, Resource, caller,
            db.AuditRecords.Where(r => r.EntityType == Resource.Entity && r.EntityId == id).OrderBy(r => r.RevisionId), ct);
        if (list.Count == 0 && !await db.Set<TEntity>().AnyAsync(e => e.Id == id, ct))
        {
            throw Problem.NotFound().ToException();
        }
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
            if (await context.Db.Set<TEntity>().AnyAsync(e => e.Id == id, ct))
            {
                throw new ConflictException();
            }
            var data = await Crud.Deleted(context.Db, Resource.Entity).Where(r => r.EntityId == id).Select(r => r.Data)
                .FirstOrDefaultAsync(ct) ?? throw Problem.NotFound().ToException();
            await Crud.Insert(Resource, context, Resource.FromSnapshot(JsonNode.Parse(data)!), id);
            await write.Commit(ct);
        }
        Resource.AfterWrite(HttpContext.RequestServices);
        var answer = await Resource.Query(context.Db).AsNoTracking().FirstAsync(e => e.Id == id, ct);
        await Send.OkAsync(Resource.Present(answer, caller), ct);
    }
}
