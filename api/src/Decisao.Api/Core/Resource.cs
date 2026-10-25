using System.Collections;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Decisao.Api.Core;

/// <summary>A change to a record: who made it, when, and the record as it was after it</summary>
public sealed record RevisionOf<T>(long Revision, DateTimeOffset Timestamp, Guid? UserId, string Type, T Data);

/// <summary>The history of one type of record in the company (CustomHistory)</summary>
public sealed class History<T>(AppDb db) where T : class
{
    private readonly string type = typeof(T).Name;

    private static string TypeName(short revType) => revType switch
    {
        AppDb.Create => "create",
        AppDb.Modify => "update",
        _ => "delete",
    };

    // Oldest first; empty when the record never existed
    public async Task<List<RevisionOf<T>>> Revisions(Guid id)
    {
        var rows = await db.Set<AuditRecord>().AsNoTracking().Include(r => r.Revision)
            .Where(r => r.EntityType == type && r.EntityId == id).OrderBy(r => r.RevisionId).ToListAsync();
        return rows.Select(ToRevision).ToList();
    }

    // Records whose last revision is a delete: deleted and not restored since; newest first
    private IQueryable<AuditRecord> Deleted() => db.Set<AuditRecord>().AsNoTracking()
        .Where(r => r.EntityType == type && r.RevType == AppDb.Delete && r.RevisionId == db.Set<AuditRecord>()
            .Where(x => x.EntityType == type && x.EntityId == r.EntityId).Max(x => x.RevisionId));

    public async Task<(List<RevisionOf<T>> Items, long Total)> Trash(int page, int size)
    {
        var rows = await Deleted().Include(r => r.Revision).OrderByDescending(r => r.RevisionId)
            .Skip(page * size).Take(size).ToListAsync();
        return (rows.Select(ToRevision).ToList(), await Deleted().LongCountAsync());
    }

    // The record as it was deleted, to be added again with the same id
    public async Task<T?> DeletedSnapshot(Guid id)
    {
        var row = await Deleted().Where(r => r.EntityId == id).FirstOrDefaultAsync();
        return row is null ? null : JsonSerializer.Deserialize<T>(row.Data, Json.Snapshot);
    }

    private RevisionOf<T> ToRevision(AuditRecord row) => new(row.RevisionId,
        DateTimeOffset.FromUnixTimeMilliseconds(row.Revision!.Timestamp), row.Revision.UserId, TypeName(row.RevType),
        JsonSerializer.Deserialize<T>(row.Data, Json.Snapshot)!);
}

/// <summary>
/// The CRUD of a record of the company (CustomBaseResource), with the endpoints of the
/// Java API: GET /, GET /count, GET /{id}, POST /, PUT /{id} (upsert), DELETE /{id},
/// GET /{id}/revisions, GET /trash and POST /{id}/restore.
///
/// Every endpoint checks a permission (04 §1): {p}.read for the reads, {p}.create,
/// {p}.update and {p}.delete for the writes (a PUT that creates needs .create), {p}.trash
/// for the trash and the restore, and {p}.audit for the revisions. The body is checked
/// before the permission, as Bean Validation runs first in the Java API.
///
/// Writes run in their own transaction; a constraint violation answers 409 without a body,
/// and AfterWrite runs once the change is committed. Children (the items of a document)
/// are kept with their record: a PUT updates those with an id, creates those without one
/// and deletes those missing.
/// </summary>
public abstract class Resource<T> : ApiEndpoint where T : TenantModel
{
    // The base of the permissions: brands -> brands.read, ...
    protected abstract string Permission { get; }

    // Called before a create (existing is null) or an update; throw a Problem to refuse it
    protected virtual Task Validate(T entity, T? existing) => Task.CompletedTask;

    protected virtual Task BeforeDelete(T existing) => Task.CompletedTask;

    // After any committed write (create, update, delete, restore)
    protected virtual Task AfterWrite() => Task.CompletedTask;

    // Inside the transaction, right after a record is created or restored (e.g. its children)
    protected virtual Task AfterCreate(T entity) => Task.CompletedTask;

    /// <summary>
    /// The permission of an action (".read", ".create", ".update", ".delete", ".trash",
    /// ".audit"); documents guarded by one permission (stock.transfer) answer it for every action
    /// </summary>
    protected virtual string PermissionFor(string action) => Permission + action;

    // The permission of the trash and the restore, for catalogs without a .trash one
    protected virtual string TrashPermission => PermissionFor(".trash");

    // The fields ?q= searches (any of them containing the text)
    protected virtual IReadOnlyList<string> SearchFields => [];

    // Parameters of Extra, skipped by the generic filters
    protected virtual ISet<string> ExtraParams => new HashSet<string>();

    // Extra conditions of the list, from parameters the generic filters do not know
    protected virtual Task<IQueryable<T>> Extra(IQueryable<T> query) => Task.FromResult(query);

    // Called on every record answered, detached, to hide what the user may not see
    protected virtual Task Present(T entity) => Task.CompletedTask;

    protected Task RequireAction(string action) => Require(PermissionFor(action));

    protected IQueryable<T> Records => Db.Set<T>();

    public static void Map<TResource>(IEndpointRouteBuilder app, string path) where TResource : Resource<T>, new()
    {
        var group = app.MapGroup(path).WithTags(typeof(T).Name);
        // The bodies and answers are declared for the OpenAPI document (ApiDocs): the handlers read
        // and write them through HttpContext, where the generator cannot see them
        group.On<TResource>("GET", "/", r => r.List()).ProducesPage<T>();
        group.On<TResource>("GET", "/count", r => r.Count()).Produces<long>();
        group.On<TResource>("GET", "/trash", r => r.Trash()).ProducesPage<RevisionOf<T>>();
        group.On<TResource>("GET", "/{id}", r => r.Get()).Produces<T>()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status404NotFound, "application/problem+json");
        group.On<TResource>("POST", "/", r => r.Add()).AcceptsJson<T>().Produces<T>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status409Conflict);
        group.On<TResource>("PUT", "/{id}", r => r.Update()).AcceptsJson<T>()
            .Produces(StatusCodes.Status204NoContent).Produces<T>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status409Conflict);
        group.On<TResource>("DELETE", "/{id}", r => r.Delete()).Produces(StatusCodes.Status204NoContent)
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces(StatusCodes.Status409Conflict);
        group.On<TResource>("GET", "/{id}/revisions", r => r.Revisions()).Produces<List<RevisionOf<T>>>()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status404NotFound, "application/problem+json");
        group.On<TResource>("POST", "/{id}/restore", r => r.Restore()).Produces<T>()
            .Produces<ProblemMiddleware.ProblemBody>(StatusCodes.Status404NotFound, "application/problem+json")
            .Produces(StatusCodes.Status409Conflict);
        new TResource().Routes(group);
    }

    // The endpoints of the resource beyond the CRUD
    protected virtual void Routes(RouteGroupBuilder group)
    {
    }

    public virtual async Task<IResult> List()
    {
        await RequireAction(".read");
        var (page, size) = Pages.Of(Http.Request);
        var query = Filters.Apply(Records.AsNoTracking(), Db, Http.Request.Query, ExtraParams, SearchFields);
        query = await Extra(query);
        var total = await query.LongCountAsync();
        var items = await Filters.Sort(query, Db, Http.Request.Query["sort"]).Skip(page * size).Take(size).ToListAsync();
        return Pages.Response(Http, await Presented(items), page, size, total);
    }

    public virtual async Task<IResult> Count()
    {
        await RequireAction(".read");
        return Core.Http.Json(await Records.LongCountAsync());
    }

    public virtual async Task<IResult> Get()
    {
        var id = PathId();
        await RequireAction(".read");
        return Core.Http.Json(await Presented(await Find(id) ?? throw Problem.NotFound()));
    }

    /// <summary>The record, as answered (detached and presented); 404 when it does not exist</summary>
    public async Task<T> Answer(Guid id)
    {
        Db.ChangeTracker.Clear();
        return await Presented(await Find(id) ?? throw Problem.NotFound());
    }

    public Task<T?> Find(Guid id) => Records.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id);

    public virtual async Task<IResult> Add()
    {
        var entity = (await Required<T>("entity"))!;
        CheckIds(entity);
        await RequireAction(".create");
        await InTransaction(async () =>
        {
            await Validate(entity, null);
            AssignIds(entity);
            Db.Add(entity);
            await AfterCreate(entity);
        });
        await AfterWrite();
        Db.ChangeTracker.Clear();
        var location = $"{Http.Request.Scheme}://{Http.Request.Host}{Http.Request.PathBase}{Http.Request.Path.Value!.TrimEnd('/')}/{entity.Id}";
        return Core.Http.Created(Http, await Presented(entity), location);
    }

    public virtual async Task<IResult> Update()
    {
        var id = PathId();
        if (!Ids.IsV7(id))
        {
            throw Problem.BadRequest("Invalid UUID version: expected version 7, got version " + id.ToString()[14]);
        }
        var entity = (await Required<T>("entity"))!;
        entity.Id = id;
        CheckIds(entity);
        var created = await InTransaction(async () =>
        {
            var existing = await Records.FirstOrDefaultAsync(e => e.Id == id);
            if (existing is not null)
            {
                await RequireAction(".update");
                var before = Detached(existing);
                await Validate(entity, before);
                Merge(existing, entity);
                return false;
            }
            await RequireAction(".create");
            await Validate(entity, null);
            Db.Add(entity);
            await AfterCreate(entity);
            return true;
        });
        await AfterWrite();
        Db.ChangeTracker.Clear();
        return created ? Core.Http.Created(Http, await Presented(entity)) : Core.Http.NoContent();
    }

    public virtual async Task<IResult> Delete()
    {
        var id = PathId();
        await RequireAction(".delete");
        await InTransaction(async () =>
        {
            var entity = await Records.FirstOrDefaultAsync(e => e.Id == id) ?? throw Problem.NotFound();
            await BeforeDelete(entity);
            Db.Remove(entity);
        });
        await AfterWrite();
        return Core.Http.NoContent();
    }

    public virtual async Task<IResult> Revisions()
    {
        var id = PathId();
        await RequireAction(".audit");
        var revisions = await new History<T>(Db).Revisions(id);
        // A record made without history (the seed of the signup) has none yet; 404 is for an id
        // that never existed in the company
        if (revisions.Count == 0 && !await Records.AnyAsync(r => r.Id == id))
        {
            throw Problem.NotFound();
        }
        return Core.Http.Json(revisions);
    }

    public virtual async Task<IResult> Trash()
    {
        await Require(TrashPermission);
        var (page, size) = Pages.Of(Http.Request);
        var (items, total) = await new History<T>(Db).Trash(page, size);
        return Pages.Response(Http, items, page, size, total);
    }

    public virtual async Task<IResult> Restore()
    {
        var id = PathId();
        await Require(TrashPermission);
        var restored = await InTransaction(async () =>
        {
            if (await Records.AnyAsync(e => e.Id == id))
            {
                throw new ConflictWithoutBody();
            }
            var entity = await new History<T>(Db).DeletedSnapshot(id) ?? throw Problem.NotFound();
            await Validate(entity, null);
            Db.Add(entity);
            await AfterCreate(entity);
            return entity;
        });
        await AfterWrite();
        Db.ChangeTracker.Clear();
        return Core.Http.Json(await Presented(restored));
    }

    protected async Task<T> Presented(T entity)
    {
        if (entity is IPresentable presentable)
        {
            presentable.Prepare();
        }
        await Present(entity);
        return entity;
    }

    protected async Task<List<T>> Presented(List<T> entities)
    {
        foreach (var entity in entities)
        {
            await Presented(entity);
        }
        return entities;
    }

    // An id given in the body must be a UUID v7, as the Java models check
    // New records and their children get their uuid v7 before being tracked
    private static void AssignIds(object entity)
    {
        if (entity is Model { Id: var id } model && id == Guid.Empty)
        {
            model.Id = Ids.New();
        }
        foreach (var property in entity.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0
            && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType) && p.PropertyType != typeof(string)))
        {
            if (property.GetValue(entity) is System.Collections.IEnumerable children)
            {
                foreach (var child in children)
                {
                    if (child is ChildModel { Id: var childId } each && childId == Guid.Empty)
                    {
                        each.Id = Ids.New();
                    }
                }
            }
        }
    }

    private static void CheckIds(T entity)
    {
        if (entity.Id != Guid.Empty && !Ids.IsV7(entity.Id))
        {
            throw Problem.BadRequest("JSON inválido: Invalid UUID version: expected version 7, got version "
                + entity.Id.ToString()[14]);
        }
    }

    // A copy of the record as it is, for the checks that compare with it
    private T Detached(T existing) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(existing, Json.Snapshot), Json.Snapshot)!
        .Also(copy => CopyHidden(existing, copy));

    private static void CopyHidden(object from, object to)
    {
        foreach (var property in from.GetType().GetProperties().Where(p => p.CanWrite && p.CanRead
            && p.GetIndexParameters().Length == 0
            && (p.IsDefined(typeof(NotAuditedAttribute), true) || p.IsDefined(typeof(WriteOnlyApiAttribute), true))))
        {
            property.SetValue(to, property.GetValue(from));
        }
    }

    /// <summary>
    /// Copies the record given to the tracked one: every field but the company and the
    /// audit columns, and the children merged by id
    /// </summary>
    protected void Merge(object existing, object incoming) => Merger.Merge(Db, existing, incoming);
}

public static class Merger
{
    private static readonly HashSet<string> Kept =
    [
        nameof(ITenantEntity.TenantId), nameof(IStamped.CreatedAt), nameof(IStamped.CreatedBy),
        nameof(IStamped.UpdatedAt), nameof(IStamped.UpdatedBy),
    ];

    public static void Merge(AppDb db, object existing, object incoming)
    {
        var entry = db.Entry(existing);
        foreach (var property in entry.Properties)
        {
            if (Kept.Contains(property.Metadata.Name) || property.Metadata.IsPrimaryKey()
                || property.Metadata.IsShadowProperty() || property.Metadata.PropertyInfo is null)
            {
                continue;
            }
            var value = property.Metadata.PropertyInfo.GetValue(incoming);
            if (!Equals(property.CurrentValue, value) || property.Metadata.GetValueComparer() is { } comparer
                    && !comparer.Equals(property.CurrentValue, value))
            {
                property.CurrentValue = value;
            }
        }
        foreach (var collection in entry.Collections)
        {
            if (collection.Metadata is not INavigation)
            {
                continue;
            }
            var current = (IList)collection.CurrentValue!;
            var wanted = ((IEnumerable?)collection.Metadata.PropertyInfo!.GetValue(incoming))?.Cast<object>().ToList() ?? [];
            var byId = current.Cast<object>().ToDictionary(KeyOf);
            var kept = new List<object>();
            foreach (var item in wanted)
            {
                var id = KeyOf(item);
                if (id != Guid.Empty && byId.Remove(id, out var found))
                {
                    Merge(db, found, item);
                    kept.Add(found);
                }
                else
                {
                    if (id == Guid.Empty)
                    {
                        item.GetType().GetProperty("Id")!.SetValue(item, Ids.New());
                    }
                    kept.Add(item);
                }
            }
            foreach (var removed in byId.Values)
            {
                db.Remove(removed);
            }
            current.Clear();
            foreach (var item in kept)
            {
                current.Add(item);
                if (db.Entry(item).State == EntityState.Detached)
                {
                    db.Entry(item).State = EntityState.Added;
                }
            }
        }
    }

    private static Guid KeyOf(object item) => (Guid)item.GetType().GetProperty("Id")!.GetValue(item)!;
}

/// <summary>
/// CRUD of a numbered document with a status (04 §6, §7): the number comes from its
/// sequence on create; the status, the number and the code are read only; only the
/// statuses of EditableStatuses may be changed or deleted. Actions (send, complete,
/// cancel...) run with Transition, on the locked document.
/// </summary>
public abstract class DocumentResource<T> : Resource<T> where T : TenantModel
{
    protected abstract string StatusOf(T entity);

    protected virtual ISet<string> EditableStatuses => new HashSet<string> { "draft" };

    /// <summary>
    /// Copies the fields the API keeps (number, code, status, dates) from existing, or starts
    /// them on a create. A restore brings them in the snapshot (existing is null too): the
    /// number is kept when it is already set.
    /// </summary>
    protected abstract Task KeepReadOnly(T entity, T? existing);

    // Checks and totals of a document being saved, after KeepReadOnly
    protected virtual Task ValidateDocument(T entity, T? existing) => Task.CompletedTask;

    protected sealed override async Task Validate(T entity, T? existing)
    {
        if (existing is not null && !EditableStatuses.Contains(StatusOf(existing)))
        {
            throw Problem.NotEditable(StatusOf(existing));
        }
        await KeepReadOnly(entity, existing);
        await ValidateDocument(entity, existing);
    }

    protected override Task BeforeDelete(T existing)
    {
        if (!EditableStatuses.Contains(StatusOf(existing)))
        {
            throw Problem.NotEditable(StatusOf(existing));
        }
        return Task.CompletedTask;
    }

    // Runs the action on the document, locked until the commit, and answers it as it ends
    protected async Task<IResult> Transition(string permission, Func<T, Task> work)
    {
        var id = PathId();
        await Require(permission);
        await InTransaction(async () =>
        {
            if (!await Db.Lock<T>(id))
            {
                throw Problem.NotFound();
            }
            var entity = await Records.FirstAsync(e => e.Id == id);
            // The children in the order of the Java @OrderBy, as the errors name them by index
            (entity as IPresentable)?.Prepare();
            await work(entity);
        });
        await AfterWrite();
        return Core.Http.Json(await Answer(id));
    }

    protected Task<IResult> Transition(string permission, Action<T> work) => Transition(permission, entity =>
    {
        work(entity);
        return Task.CompletedTask;
    });
}

public static class Functional
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
