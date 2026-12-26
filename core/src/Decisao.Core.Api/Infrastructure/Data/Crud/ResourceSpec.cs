using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public interface IResourceHooks
{
    bool CanSerializeRowIndependently => false;
    Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct) => Task.CompletedTask;
    Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct) => Task.CompletedTask;
    Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct) => Task.CompletedTask;
    void AfterCommit(CallerContext caller, CrudRecord record, IServiceProvider services) { }
    void Filter(IQueryCollection query, SqlQueryBuilder where, ITenantContext caller) { }
    void Scope(CallerContext caller, SqlQueryBuilder where) { }
    bool CanSee(CallerContext caller, CrudRecord record) => true;
    Task PreloadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CallerContext caller, List<CrudRecord> records, CancellationToken ct) => Task.CompletedTask;
    bool ShouldMaskChildField(CallerContext caller, CrudRecord record, ChildSpec child, FieldSpec field) => false;
    void Present(CallerContext caller, CrudRecord record, JsonObject view) { }
    void Present(CallerContext caller, CrudRecord record, JsonObject view, IServiceProvider services) => Present(caller, record, view);
    void WriteExtraProperties(CallerContext caller, CrudRecord record, Utf8JsonWriter writer, IServiceProvider? services) { }
    void WriteChildExtraProperties(ChildSpec child, ChildRow row, Utf8JsonWriter writer) { }
}

public sealed class NoResourceHooks : IResourceHooks
{
    public static readonly NoResourceHooks Instance = new();
    public bool CanSerializeRowIndependently => true;
}

public sealed class ResourceSpec
{
    public required string Entity { get; init; }
    public required string Table { get; init; }
    public required string Permission { get; init; }
    public bool RowSecurity { get; init; }
    public string? Guard { get; init; }
    public string? TrashPermission { get; init; }
    public required IReadOnlyList<FieldSpec> Fields { get; init; }
    public IReadOnlyList<ChildSpec> Children { get; init; } = [];
    public IReadOnlyList<string> SearchJsonFields { get; init; } = [];
    public IReadOnlySet<string>? ExtraFilterParams { get; init; }
    public bool ClientIds { get; init; }
    public string? StoreJsonField { get; init; }
    public bool SerializePresentedRecord { get; init; }
    public IResourceHooks Hooks { get; init; } = NoResourceHooks.Instance;

    private Dictionary<string, int>? _index;
    private string? _selectColumns;
    private string? _selectById;

    internal string SelectById => _selectById ??=
        $"select {SelectColumnList} from {Table} where tenant_id = $1 and company_uuid = $2 and id = $3 and deleted_at is null";
    private IReadOnlyList<string>? _searchSqlColumns;
    private IReadOnlyList<FilterColumn>? _allFilterColumns;
    private bool? _hasRestrictedFields;

    public string SelectColumnList
    {
        get
        {
            if (_selectColumns is not null) return _selectColumns;
            var sb = new StringBuilder("id");
            for (var i = 0; i < Fields.Count; i++)
                sb.Append(", ").Append(Fields[i].SqlColumn);
            return _selectColumns = sb.ToString();
        }
    }

    public int FieldIndex(string jsonName)
    {
        _index ??= Fields
            .Select((f, i) => (f.JsonName, i))
            .ToDictionary(x => x.JsonName, x => x.i, StringComparer.Ordinal);
        return _index.TryGetValue(jsonName, out var i) ? i : -1;
    }

    public string ActionPermission(string action) =>
        !string.IsNullOrEmpty(Guard) ? Guard : $"{Permission}.{action}";

    public string EffectiveTrashPermission() =>
        !string.IsNullOrEmpty(TrashPermission) && string.IsNullOrEmpty(Guard)
            ? TrashPermission
            : ActionPermission("trash");

    public IReadOnlyList<FilterColumn> FilterColumnsFor(CallerContext caller)
    {
        _hasRestrictedFields ??= Fields.Any(f => !string.IsNullOrEmpty(f.ReadPermission));
        if (caller.Access.Owner || !_hasRestrictedFields.Value)
        {
            if (_allFilterColumns is not null) return _allFilterColumns;
            var all = new List<FilterColumn>(Fields.Count + 5)
            {
                new("id", "id", ColumnKind.Uuid, Nullable: false)
            };
            for (var i = 0; i < Fields.Count; i++)
            {
                var f = Fields[i];
                if (f.Mode == FieldMode.Hidden) continue;
                all.Add(new FilterColumn(f.JsonName, f.SqlColumn, f.Kind, Nullable: !f.Required, Exact: f.ExactFilter));
            }
            all.Add(new("createdAt", "created_at", ColumnKind.Instant, Nullable: true));
            all.Add(new("createdBy", "created_by", ColumnKind.Uuid, Nullable: true));
            all.Add(new("updatedAt", "updated_at", ColumnKind.Instant, Nullable: true));
            all.Add(new("updatedBy", "updated_by", ColumnKind.Uuid, Nullable: true));
            return _allFilterColumns = all;
        }

        var cols = new List<FilterColumn>(Fields.Count + 5)
        {
            new("id", "id", ColumnKind.Uuid, Nullable: false)
        };
        for (var i = 0; i < Fields.Count; i++)
        {
            var f = Fields[i];
            if (f.Mode == FieldMode.Hidden) continue;
            if (!string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission)) continue;
            cols.Add(new FilterColumn(f.JsonName, f.SqlColumn, f.Kind, Nullable: !f.Required, Exact: f.ExactFilter));
        }
        cols.Add(new("createdAt", "created_at", ColumnKind.Instant, Nullable: true));
        cols.Add(new("createdBy", "created_by", ColumnKind.Uuid, Nullable: true));
        cols.Add(new("updatedAt", "updated_at", ColumnKind.Instant, Nullable: true));
        cols.Add(new("updatedBy", "updated_by", ColumnKind.Uuid, Nullable: true));
        return cols;
    }

    public IReadOnlyList<string> SearchSqlColumns() =>
        _searchSqlColumns ??= SearchJsonFields
            .Select(name =>
            {
                var idx = FieldIndex(name);
                return idx >= 0 ? Fields[idx].SqlColumn : name;
            })
            .ToArray();
}
