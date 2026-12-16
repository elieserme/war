using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Security;
using Decisao.Api.Domain.Common;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Crud;

/// <summary>What a hook of a resource works with: the context of the write and the caller</summary>
public sealed record CrudContext(AppDbContext Db, AuditTrail Trail, Caller Caller, IServiceProvider Services)
{
    /// <summary>The SQL of the request, on the connection and transaction of <see cref="Db"/></summary>
    public Sql Sql => Services.GetRequiredService<Sql>();
}

/// <summary>
/// A register served by the generic CRUD (docs/02-api.md §8.1, core.Spec of the Go API): list,
/// count, trash, one, create, put (upsert), delete, revisions and restore of an entity of a
/// company. The resource maps the request onto the entity and the entity onto the answer;
/// the history keeps the answer of each change (its snapshot).
/// </summary>
public abstract class CrudResource<TEntity, TRequest, TResponse>
    where TEntity : AuditedEntity, new()
    where TRequest : class, IHasId
    where TResponse : class
{
    /// <summary>The path of the resource (/v1/colors)</summary>
    public abstract string Route { get; }

    /// <summary>The entity_type of the history (Color)</summary>
    public abstract string Entity { get; }

    /// <summary>The prefix of the permissions (colors → colors.read, colors.create...)</summary>
    public abstract string Permission { get; }

    /// <summary>One permission for every action (instead of the prefix)</summary>
    public virtual string? Guard => null;

    public virtual string? TrashPermission => null;

    public string Action(string action) => Guard ?? Permission + "." + action;

    public string Trash => TrashPermission is not null && Guard is null ? TrashPermission : Action("trash");

    /// <summary>The fields lists filter and sort on, besides id and the stamps</summary>
    protected abstract IEnumerable<ResourceField<TEntity>> ListFields { get; }

    /// <summary>The fields of ?q=</summary>
    public virtual IReadOnlyList<string> Search => [];

    /// <summary>Parameters of the list that are not filters (taken by <see cref="FilterList"/>)</summary>
    public virtual IReadOnlyCollection<string> Extra => [];

    private IReadOnlyList<ResourceField<TEntity>>? fields;

    /// <summary>The fields the caller filters and sorts on: the guarded ones only with their permission</summary>
    public IReadOnlyList<ResourceField<TEntity>> FieldsFor(Caller caller) =>
        Fields.All(f => f.Guard is null || caller.Can(f.Guard)) ? Fields : Fields.Where(f => f.Guard is null || caller.Can(f.Guard)).ToList();

    public IReadOnlyList<ResourceField<TEntity>> Fields => fields ??=
    [
        ResourceField<TEntity>.Of("id", e => e.Id),
        .. ListFields,
        ResourceField<TEntity>.Of("createdAt", e => e.CreatedAt),
        ResourceField<TEntity>.Of("createdBy", e => e.CreatedBy),
        ResourceField<TEntity>.Of("updatedAt", e => e.UpdatedAt),
        ResourceField<TEntity>.Of("updatedBy", e => e.UpdatedBy),
    ];

    /// <summary>The query of the records, with the children the answer shows</summary>
    public virtual IQueryable<TEntity> Query(AppDbContext db) => db.Set<TEntity>();

    /// <summary>Reads the children the answer shows of the records</summary>
    public virtual Task Load(Sql sql, IReadOnlyList<TEntity> records, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Writes the children of the record as <see cref="Apply"/> left them (stored: as they were; null when new)</summary>
    public virtual Task SaveChildren(Sql sql, TEntity record, TEntity? stored, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The filters of a list besides the fields (the Extra parameters), as " and ..." on t</summary>
    public virtual Task FilterList(Sql sql, SqlText where, QueryParams parameters, Caller caller) => Task.CompletedTask;

    /// <summary>The records a caller sees (the own ones, for a seller); null for every record</summary>
    public virtual Expression<Func<TEntity, bool>>? Visible(Caller caller) => null;

    /// <summary><see cref="Visible"/> in SQL: what it appends (" and ..." on t); null for every record</summary>
    public virtual Action<SqlText>? Scope(Caller caller) => null;

    /// <summary>
    /// The clients make the ids (what is made offline): a POST of an id already there answers the
    /// record as it is now (200), so a request sent again after a lost answer creates nothing twice
    /// </summary>
    public virtual bool ClientIds => false;

    /// <summary>The answer of the API</summary>
    public abstract TResponse ToResponse(TEntity entity);

    /// <summary>The record as the history keeps it (the hidden fields too)</summary>
    public virtual object Snapshot(TEntity entity) => ToResponse(entity);

    /// <summary>
    /// <see cref="Visible"/> for a snapshot of the history (a deleted record is only there): a
    /// resource that limits what a caller sees says it here as well
    /// </summary>
    public virtual bool SeesSnapshot(Caller caller, JsonNode data) => true;

    /// <summary>Whether the field of the snapshot is one of the ids</summary>
    protected static bool Holds(JsonNode data, string field, params IEnumerable<Guid> ids) =>
        Guid.TryParse((string?)data[field], out var id) && ids.Contains(id);

    /// <summary>The answer of a revision of the history</summary>
    public virtual object FromHistory(JsonNode data) => data.Deserialize(JsonConventions.Info<TResponse>())!;

    /// <summary>The view of a record for the caller (a resource may hide fields without a permission)</summary>
    public virtual TResponse Present(TEntity entity, Caller caller) => ToResponse(entity);

    /// <summary>The view of a snapshot of the history for the caller</summary>
    public virtual object PresentHistory(JsonNode data, Caller caller) => FromHistory(data);

    /// <summary>The request a deleted record is added back from</summary>
    public virtual TRequest FromSnapshot(JsonNode data) => data.Deserialize(JsonConventions.Info<TRequest>())!;

    /// <summary>Writes the request onto the entity (new or stored): the fields the client sets and the children</summary>
    public abstract void Apply(TRequest request, TEntity entity, CrudContext context);

    /// <summary>The checks of the database before a write (references, uniqueness of the rules); existing on an update</summary>
    public virtual Task Validate(CrudContext context, TEntity record, TEntity? existing) => Task.CompletedTask;

    /// <summary>The checks of a write that need the request too (fields the record does not keep)</summary>
    public virtual Task Validate(CrudContext context, TRequest request, TEntity record, TEntity? existing) =>
        Validate(context, record, existing);

    public virtual Task AfterCreate(CrudContext context, TEntity record) => Task.CompletedTask;

    public virtual Task BeforeDelete(CrudContext context, TEntity record) => Task.CompletedTask;

    /// <summary>After a committed write (caches)</summary>
    public virtual void AfterWrite(IServiceProvider services)
    {
    }
}

/// <summary>A request that may carry the id of the record (UUID v7)</summary>
public interface IHasId
{
    Guid? Id { get; }
}
