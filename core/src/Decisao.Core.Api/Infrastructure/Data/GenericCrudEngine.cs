using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Infrastructure.Data;

public enum FieldMode
{
    ReadWrite,
    ReadOnly,
    Derived,
    Hidden
}

public sealed record FieldSpec(
    string JsonName,
    string SqlColumn,
    ColumnKind Kind,
    FieldMode Mode = FieldMode.ReadWrite,
    bool Required = false,
    bool NotBlank = false,
    int? MaxLength = null,
    decimal? MinValue = null,
    decimal? MaxValue = null,
    int DecimalScale = 2,
    string? Pattern = null,
    string? PatternMessage = null,
    object? DefaultValue = null,
    bool DefaultToday = false,
    Func<string, string?>? Transform = null,
    bool ExactFilter = false,
    string? ReadPermission = null,
    bool AllowBlankElements = false)
{
    private Regex? _compiledPattern;
    private JsonEncodedText? _encodedJsonName;

    public JsonEncodedText EncodedJsonName => _encodedJsonName ??= JsonEncodedText.Encode(JsonName);

    public bool MatchesPattern(string value)
    {
        if (Pattern is null) return true;
        _compiledPattern ??= new Regex($"^(?:{Pattern})$", RegexOptions.Compiled);
        return _compiledPattern.IsMatch(value);
    }
}

public sealed record ChildSpec(
    string JsonName,
    string Table,
    string ParentColumn,
    string OrderBySql,
    IReadOnlyList<FieldSpec> Fields)
{
    private JsonEncodedText? _encodedJsonName;
    private string? _selectManySql;
    private string? _selectSingleSql;

    public JsonEncodedText EncodedJsonName => _encodedJsonName ??= JsonEncodedText.Encode(JsonName);

    public string SelectManySql => _selectManySql ??= BuildSelectSql($"and {ParentColumn} = any($2)");
    public string SelectSingleSql => _selectSingleSql ??= BuildSelectSql($"and {ParentColumn} = $2");

    private string BuildSelectSql(string parentPredicate)
    {
        var sb = new StringBuilder("select id, ").Append(ParentColumn);
        for (var i = 0; i < Fields.Count; i++)
            sb.Append(", ").Append(Fields[i].SqlColumn);
        sb.Append(" from ").Append(Table)
          .Append(" where tenant_id = public.core_tenant($1) ")
          .Append(parentPredicate)
          .Append(" order by ").Append(OrderBySql);
        return sb.ToString();
    }
}

public sealed class CrudRecord
{
    public ResourceSpec Spec { get; }
    public Guid? Id { get; set; }
    public object?[] Values { get; }
    public List<ChildRow>[] Children { get; }
    private HashSet<string>? _providedFields;
    public HashSet<string> ProvidedFields => _providedFields ??= new(StringComparer.Ordinal);
    public JsonObject? RawBody { get; set; }
    public object? Preloaded { get; set; }
    public IServiceProvider? Services { get; set; }

    public CrudRecord(ResourceSpec spec)
    {
        Spec = spec;
        Values = new object?[spec.Fields.Count];
        if (spec.Children.Count == 0)
        {
            Children = [];
        }
        else
        {
            Children = new List<ChildRow>[spec.Children.Count];
            for (var i = 0; i < Children.Length; i++)
                Children[i] = [];
        }
    }

    public object? Get(string jsonName)
    {
        var idx = Spec.FieldIndex(jsonName);
        return idx >= 0 ? Values[idx] : null;
    }

    public void Set(string jsonName, object? value)
    {
        var idx = Spec.FieldIndex(jsonName);
        if (idx >= 0) Values[idx] = value;
    }

    public string? GetString(string jsonName) => Get(jsonName) as string;
    public bool GetBool(string jsonName) => Get(jsonName) is true;
    public Guid? GetGuid(string jsonName) => Get(jsonName) is Guid g ? g : null;
    public decimal GetDecimal(string jsonName) => Get(jsonName) is decimal d ? d : 0m;
    public decimal? GetNullableDecimal(string jsonName) => Get(jsonName) is decimal d ? d : null;
    public DateTimeOffset? GetInstant(string jsonName) => Get(jsonName) is DateTimeOffset dt ? dt : null;

    public CrudRecord Clone()
    {
        var copy = new CrudRecord(Spec) { Id = Id };
        Array.Copy(Values, copy.Values, Values.Length);
        for (var c = 0; c < Children.Length; c++)
        {
            foreach (var row in Children[c])
            {
                var rCopy = new ChildRow(row.Values.Length) { Id = row.Id };
                Array.Copy(row.Values, rCopy.Values, row.Values.Length);
                copy.Children[c].Add(rCopy);
            }
        }
        return copy;
    }
}

public sealed class ChildRow
{
    public Guid? Id { get; set; }
    public object?[] Values { get; }

    public ChildRow(int fieldCount)
    {
        Values = new object?[fieldCount];
    }

    public object? Get(ChildSpec spec, string jsonName)
    {
        for (var i = 0; i < spec.Fields.Count; i++)
            if (spec.Fields[i].JsonName == jsonName) return Values[i];
        return null;
    }

    public void Set(ChildSpec spec, string jsonName, object? value)
    {
        for (var i = 0; i < spec.Fields.Count; i++)
            if (spec.Fields[i].JsonName == jsonName) { Values[i] = value; return; }
    }
}

public interface IResourceHooks
{
    Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct) => Task.CompletedTask;
    Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct) => Task.CompletedTask;
    Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct) => Task.CompletedTask;
    void AfterCommit(CallerContext caller, CrudRecord record, IServiceProvider services) { }
    void Filter(IQueryCollection query, SqlQueryBuilder where, string tenantId) { }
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
}

public sealed class ResourceSpec
{
    public required string Entity { get; init; }
    public required string Table { get; init; }
    public required string Permission { get; init; }
    public string? Guard { get; init; }
    public string? TrashPermission { get; init; }
    public required IReadOnlyList<FieldSpec> Fields { get; init; }
    public IReadOnlyList<ChildSpec> Children { get; init; } = [];
    public IReadOnlyList<string> SearchJsonFields { get; init; } = [];
    public IReadOnlySet<string>? ExtraFilterParams { get; init; }
    public bool SoftDelete => Table is "color" or "brand";
    public bool ClientIds { get; init; }
    public string? StoreJsonField { get; init; }
    public IResourceHooks Hooks { get; init; } = NoResourceHooks.Instance;

    private Dictionary<string, int>? _index;
    private string? _selectColumns;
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

/// <summary>
/// Zero-reflection Native AOT generic CRUD engine for multi-tenant tables (tenant_id + id UUIDv7).
/// </summary>
public static class GenericCrudEngine
{
    public static RouteGroupBuilder MapCrudResource(this IEndpointRouteBuilder routes, string prefix, ResourceSpec spec, string tag)
    {
        var group = routes.MapGroup(prefix).WithTags(tag);

        group.MapGet("", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var paging = PageRequest.Parse(ctx.Request.Query);
            var queryParams = ExtractQueryParams(ctx.Request.Query);
            var filterCols = spec.FilterColumnsFor(caller);

            var where = new SqlQueryBuilder(" where tenant_id = ").BindTenant(caller);
            where.Push(" and deleted_at is null");
            ApplyStoreScope(caller, spec, where);
            spec.Hooks.Scope(caller, where);
            where.ApplyFilters(filterCols, queryParams, spec.SearchSqlColumns(), spec.ExtraFilterParams);
            spec.Hooks.Filter(ctx.Request.Query, where, caller.CompanyId);
            var orderBy = SqlQueryBuilder.BuildOrderBy(filterCols, queryParams, "id");

            var (records, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var selectCols = spec.SelectColumnList;
                var whereSql = where.Sql;
                var pageSql = $"select {selectCols} from {spec.Table}{whereSql}{orderBy} offset {paging.Offset} limit {paging.Size}";

                if (spec.Children.Count == 0)
                {
                    await using var batch = new NpgsqlBatch(conn);
                    var countBatchCmd = new NpgsqlBatchCommand($"select count(*) from {spec.Table}{whereSql}");
                    var pageBatchCmd = new NpgsqlBatchCommand(pageSql);
                    for (var i = 0; i < where.Parameters.Count; i++)
                    {
                        var v = where.Parameters[i] ?? DBNull.Value;
                        countBatchCmd.Parameters.AddWithValue(v);
                        pageBatchCmd.Parameters.AddWithValue(v);
                    }
                    batch.BatchCommands.Add(countBatchCmd);
                    batch.BatchCommands.Add(pageBatchCmd);

                    await using var reader = await batch.ExecuteReaderAsync(token);
                    var count = await reader.ReadAsync(token) ? reader.GetInt64(0) : 0L;
                    await reader.NextResultAsync(token);

                    var list = new List<CrudRecord>((int)Math.Min(paging.Size, 64));
                    while (await reader.ReadAsync(token))
                        list.Add(ReadRecordRow(reader, spec));
                    await reader.CloseAsync();
                    if (list.Count > 0)
                        await spec.Hooks.PreloadAsync(conn, null, caller, list, token);
                    return (list, count);
                }

                await using var pageCmd = new NpgsqlCommand(pageSql, conn);
                for (var i = 0; i < where.Parameters.Count; i++)
                    pageCmd.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);

                var rows = await ReadRecordsAsync(pageCmd, spec, token);

                var needCount = rows.Count == paging.Size || (rows.Count == 0 && paging.Offset > 0);
                var needChildren = rows.Count > 0;

                if (!needCount && !needChildren)
                    return (rows, (long)paging.Offset + rows.Count);

                if (needCount && needChildren)
                {
                    await using var batch = new NpgsqlBatch(conn);
                    var countCmd = new NpgsqlBatchCommand($"select count(*) from {spec.Table}{whereSql}");
                    for (var i = 0; i < where.Parameters.Count; i++)
                        countCmd.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);
                    batch.BatchCommands.Add(countCmd);

                    var ids = new Guid[rows.Count];
                    var byId = new Dictionary<Guid, CrudRecord>(rows.Count);
                    for (var i = 0; i < rows.Count; i++)
                    {
                        var id = rows[i].Id!.Value;
                        ids[i] = id;
                        byId[id] = rows[i];
                    }

                    for (var c = 0; c < spec.Children.Count; c++)
                    {
                        var childCmd = new NpgsqlBatchCommand(spec.Children[c].SelectManySql);
                        childCmd.Parameters.AddWithValue(caller.CompanyId);
                        childCmd.Parameters.AddWithValue(ids);
                        batch.BatchCommands.Add(childCmd);
                    }

                    long count;
                    await using (var reader = await batch.ExecuteReaderAsync(token))
                    {
                        count = await reader.ReadAsync(token) ? reader.GetInt64(0) : 0L;

                        for (var c = 0; c < spec.Children.Count; c++)
                        {
                            await reader.NextResultAsync(token);
                            await ReadChildrenFromReaderAsync(reader, spec.Children[c], c, byId, token);
                        }
                    }
                    await spec.Hooks.PreloadAsync(conn, null, caller, rows, token);
                    return (rows, count);
                }

                if (needCount)
                {
                    await using var countCmd = new NpgsqlCommand($"select count(*) from {spec.Table}{whereSql}", conn);
                    for (var i = 0; i < where.Parameters.Count; i++)
                        countCmd.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);
                    var count = (long)(await countCmd.ExecuteScalarAsync(token))!;
                    return (rows, count);
                }

                await LoadChildrenAsync(conn, caller.CompanyId, rows, token);
                await spec.Hooks.PreloadAsync(conn, null, caller, rows, token);
                return (rows, (long)paging.Offset + rows.Count);
            }, ct);

            PaginationHeaders.Apply(ctx, paging, total);
            return WriteRecordsResult(caller, records, ctx.RequestServices);
        }).WithSummary($"List {spec.Entity}");

        group.MapGet("/count", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var where = new SqlQueryBuilder($"select count(*) from {spec.Table} where tenant_id = ").BindTenant(caller);
            where.Push(" and deleted_at is null");
            ApplyStoreScope(caller, spec, where);
            spec.Hooks.Scope(caller, where);

            var total = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                await using var cmd = where.BuildCommand(conn);
                return (long)(await cmd.ExecuteScalarAsync(token))!;
            }, ct);

            return Results.Text(total.ToString(CultureInfo.InvariantCulture), "application/json");
        }).WithSummary($"Count {spec.Entity}");

        group.MapGet("/export", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var queryParams = ExtractQueryParams(ctx.Request.Query);
            var filterCols = spec.FilterColumnsFor(caller);

            var where = new SqlQueryBuilder(" where tenant_id = ").BindTenant(caller);
            where.Push(" and deleted_at is null");
            ApplyStoreScope(caller, spec, where);
            spec.Hooks.Scope(caller, where);
            where.ApplyFilters(filterCols, queryParams, spec.SearchSqlColumns(), spec.ExtraFilterParams);
            spec.Hooks.Filter(ctx.Request.Query, where, caller.CompanyId);
            var orderBy = SqlQueryBuilder.BuildOrderBy(filterCols, queryParams, "id");

            var records = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var sql = $"select {spec.SelectColumnList} from {spec.Table}{where.Sql}{orderBy} limit 10000";
                await using var cmd = new NpgsqlCommand(sql, conn);
                for (var i = 0; i < where.Parameters.Count; i++)
                    cmd.Parameters.AddWithValue(where.Parameters[i] ?? DBNull.Value);
                return await ReadRecordsAsync(cmd, spec, token);
            }, ct);

            var format = (ctx.Request.Query["format"].FirstOrDefault() ?? "csv").Trim().ToLowerInvariant();
            if (format is not ("csv" or "json"))
                throw ProblemException.Invalid("format", "Use csv ou json.");
            if (format == "json")
            {
                ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{spec.Table}-{DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddHours(-3).DateTime):yyyy-MM-dd}.json\"";
                return WriteRecordsResult(caller, records, ctx.RequestServices);
            }

            var sb = new StringBuilder(Math.Max(512, records.Count * 128));
            var visibleFields = new List<(int Index, FieldSpec Field)>(spec.Fields.Count);
            sb.Append("id");
            for (var i = 0; i < spec.Fields.Count; i++)
            {
                var f = spec.Fields[i];
                if (f.Mode == FieldMode.Hidden) continue;
                if (!caller.Access.Owner && !string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission)) continue;
                visibleFields.Add((i, f));
                sb.Append(';').Append(f.JsonName);
            }
            sb.Append("\r\n");

            static string CsvEscape(string? raw)
            {
                if (string.IsNullOrEmpty(raw)) return string.Empty;
                if (raw[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
                    raw = "'" + raw;
                if (raw.IndexOfAny([';', '"', '\r', '\n']) < 0) return raw;
                return "\"" + raw.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            }

            foreach (var r in records)
            {
                sb.Append(r.Id?.ToString() ?? string.Empty);
                foreach (var (fi, f) in visibleFields)
                {
                    sb.Append(';');
                    var val = r.Values[fi];
                    if (val is null) continue;
                    var str = f.Kind switch
                    {
                        ColumnKind.Date => ((DateOnly)val).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        ColumnKind.Instant => ((DateTimeOffset)val).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                        ColumnKind.Decimal => Math.Round((decimal)val, f.DecimalScale, MidpointRounding.AwayFromZero).ToString($"F{f.DecimalScale}", CultureInfo.InvariantCulture).Replace(".", ",", StringComparison.Ordinal),
                        ColumnKind.Bool => (bool)val ? "true" : "false",
                        ColumnKind.TextList => string.Join(",", (string[])val),
                        _ => Convert.ToString(val, CultureInfo.InvariantCulture)
                    };
                    sb.Append(CsvEscape(str));
                }
                sb.Append("\r\n");
            }

            var payload = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            var exportDate = DateOnly.FromDateTime(DateTimeOffset.UtcNow.AddHours(-3).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return Results.File(payload, "text/csv; charset=utf-8", $"{spec.Table}-{exportDate}.csv");
        }).WithSummary($"Export {spec.Entity} as CSV or JSON");

        group.MapGet("/trash", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.EffectiveTrashPermission(), ct);
            var paging = PageRequest.Parse(ctx.Request.Query);

            var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                const string baseCte = """
                    with latest as (
                        select distinct on (ar.entity_id)
                            ar.revision_id, ar.rev_type, ar.entity_id, ar.data, rev."timestamp", rev.user_id
                        from public.audit_record ar
                        join public.audit_revision rev on rev.tenant_id = ar.tenant_id and rev.id = ar.revision_id
                        where ar.tenant_id = $1 and ar.entity_type = $2
                        order by ar.entity_id, ar.revision_id desc
                    )
                    """;

                await using var listCmd = new NpgsqlCommand(
                    baseCte + " select revision_id, rev_type, \"timestamp\", user_id, data from latest where rev_type = 2 order by revision_id desc, entity_id desc",
                    conn);
                listCmd.Parameters.AddWithValue(caller.TenantId);
                listCmd.Parameters.AddWithValue(spec.Entity);

                var visible = new List<JsonObject>();
                await using (var reader = await listCmd.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        var dataJson = reader.GetString(4);
                        var parsed = JsonNode.Parse(dataJson) as JsonObject;
                        if (parsed is not null)
                        {
                            var rec = HydrateFromSnapshot(spec, parsed);
                            if (!CanCallerSee(caller, spec, rec)) continue;
                            visible.Add(new JsonObject
                            {
                                ["revision"] = reader.GetInt64(0),
                                ["type"] = "delete",
                                ["timestamp"] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                                ["userId"] = reader.IsDBNull(3) ? null : reader.GetGuid(3).ToString(),
                                ["data"] = PresentRecord(caller, rec, ctx.RequestServices)
                            });
                        }
                    }
                }

                var arr = new JsonArray();
                foreach (var obj in visible.Skip((int)paging.Offset).Take((int)paging.Size))
                    arr.Add((JsonNode)obj);
                return (arr, (long)visible.Count);
            }, ct);

            PaginationHeaders.Apply(ctx, paging, total);
            return Results.Text(items.ToJsonString(), "application/json");
        }).WithSummary($"List deleted {spec.Entity} records");

        group.MapGet("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("read"), ct);
            var uuid = ParsePathGuid(id);

            var record = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var found = await FindRecordAsync(conn, null, caller.CompanyId, spec, uuid, forUpdate: false, token);
                if (found is not null)
                    await spec.Hooks.PreloadAsync(conn, null, caller, [found], token);
                return found;
            }, ct);

            if (record is null || !CanCallerSee(caller, spec, record))
                throw ProblemException.NotFound();

            return WriteRecordResult(caller, record, ctx.RequestServices);
        }).WithSummary($"Get {spec.Entity} by id");

        group.MapGet("/{id}/revisions", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("audit"), ct);
            var uuid = ParsePathGuid(id);

            var arr = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                await using var cmd = new NpgsqlCommand("""
                    select ar.revision_id, ar.rev_type, rev."timestamp", rev.user_id, ar.data
                    from public.audit_record ar
                    join public.audit_revision rev on rev.tenant_id = ar.tenant_id and rev.id = ar.revision_id
                    where ar.tenant_id = $1 and ar.entity_type = $2 and ar.entity_id = $3
                    order by ar.revision_id asc
                    """, conn);
                cmd.Parameters.AddWithValue(caller.TenantId);
                cmd.Parameters.AddWithValue(spec.Entity);
                cmd.Parameters.AddWithValue(uuid);

                var list = new JsonArray();
                CrudRecord? latestRec = null;
                await using (var reader = await cmd.ExecuteReaderAsync(token))
                {
                    while (await reader.ReadAsync(token))
                    {
                        var revType = reader.GetInt16(1) switch
                        {
                            0 => "create",
                            1 => "update",
                            2 => "delete",
                            _ => "unknown"
                        };
                        var dataJson = reader.GetString(4);
                        JsonNode? presented;
                        if (JsonNode.Parse(dataJson) is JsonObject parsedObj)
                        {
                            latestRec = HydrateFromSnapshot(spec, parsedObj);
                            presented = PresentRecord(caller, latestRec, ctx.RequestServices);
                        }
                        else
                        {
                            presented = JsonNode.Parse(dataJson);
                        }
                        list.Add((JsonNode)new JsonObject
                        {
                            ["revision"] = reader.GetInt64(0),
                            ["type"] = revType,
                            ["timestamp"] = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(2)).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                            ["userId"] = reader.IsDBNull(3) ? null : reader.GetGuid(3).ToString(),
                            ["data"] = presented
                        });
                    }
                }
                if (list.Count == 0)
                {
                    var current = await FindRecordAsync(conn, null, caller.CompanyId, spec, uuid, false, token);
                    if (current is null || !CanCallerSee(caller, spec, current))
                        throw ProblemException.NotFound();
                }
                else if (latestRec is not null && !CanCallerSee(caller, spec, latestRec))
                {
                    throw ProblemException.NotFound();
                }
                return list;
            }, ct);

            return Results.Text(arr.ToJsonString(), "application/json");
        }).WithSummary($"Get {spec.Entity} audit revisions");

        group.MapPost("", async (HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            var body = await ReadJsonObjectAsync(ctx, ct);
            var record = ParseAndValidateRecord(spec, body);
            record.RawBody = body;
            record.Services = ctx.RequestServices;

            if (record.Id.HasValue && !DocumentValidator.IsUuidV7(record.Id.Value))
                throw ProblemException.BadRequest("JSON inválido: " + DocumentValidator.NotUuidV7Message(record.Id.Value));

            caller.Require(spec.ActionPermission("create"));
            EnforceRecordStoreScope(caller, spec, record);

            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);

            if (spec.ClientIds && record.Id.HasValue)
            {
                var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, record.Id.Value, false, ct);
                if (existing is not null)
                {
                    if (!CanCallerSee(caller, spec, existing))
                        throw ProblemException.NotFound();
                    await spec.Hooks.PreloadAsync(tx.Connection, tx.Transaction, caller, [existing], ct);
                    return Results.Text(PresentRecord(caller, existing, ctx.RequestServices).ToJsonString(), "application/json");
                }
            }

            await spec.Hooks.ValidateAsync(tx, caller, record, null, ct);
            await InsertRecordAsync(tx, record, ct);
            await spec.Hooks.AfterCreateAsync(tx, caller, record, ct);
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, record, ctx.RequestServices);

            var saved = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var found = await FindRecordAsync(conn, null, caller.CompanyId, spec, record.Id!.Value, false, token);
                if (found is not null)
                    await spec.Hooks.PreloadAsync(conn, null, caller, [found], token);
                return found;
            }, ct);

            var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path.Value?.TrimEnd('/')}/{record.Id!.Value}";
            ctx.Response.Headers.Location = location;
            ctx.Response.StatusCode = StatusCodes.Status201Created;
            return Results.Text(PresentRecord(caller, saved ?? record, ctx.RequestServices).ToJsonString(), "application/json", statusCode: StatusCodes.Status201Created);
        }).WithSummary($"Create {spec.Entity}");

        group.MapPut("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            var uuid = ParsePathGuid(id);
            if (!DocumentValidator.IsUuidV7(uuid))
                throw ProblemException.BadRequest(DocumentValidator.NotUuidV7Message(uuid));

            var body = await ReadJsonObjectAsync(ctx, ct);
            var record = ParseAndValidateRecord(spec, body);
            record.RawBody = body;
            record.Services = ctx.RequestServices;
            record.Id = uuid;

            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);

            var created = existing is null;
            if (created)
            {
                caller.Require(spec.ActionPermission("create"));
                EnforceRecordStoreScope(caller, spec, record);
                await spec.Hooks.ValidateAsync(tx, caller, record, null, ct);
                await InsertRecordAsync(tx, record, ct);
                await spec.Hooks.AfterCreateAsync(tx, caller, record, ct);
            }
            else
            {
                caller.Require(spec.ActionPermission("update"));
                if (!CanCallerSee(caller, spec, existing!))
                    throw ProblemException.NotFound();
                KeepNonWritableFields(existing!, record);
                EnforceRecordStoreScope(caller, spec, record);
                await spec.Hooks.ValidateAsync(tx, caller, record, existing, ct);
                await UpdateRecordAsync(tx, existing!, record, ct);
            }

            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, record, ctx.RequestServices);

            if (!created)
                return Results.NoContent();

            var saved = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var found = await FindRecordAsync(conn, null, caller.CompanyId, spec, uuid, false, token);
                if (found is not null)
                    await spec.Hooks.PreloadAsync(conn, null, caller, [found], token);
                return found;
            }, ct);

            var location = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.Path}";
            ctx.Response.Headers.Location = location;
            return Results.Text(PresentRecord(caller, saved ?? record, ctx.RequestServices).ToJsonString(), "application/json", statusCode: StatusCodes.Status201Created);
        }).WithSummary($"Upsert {spec.Entity}");

        group.MapDelete("/{id}", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.ActionPermission("delete"), ct);
            var uuid = ParsePathGuid(id);

            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);
            if (existing is null || !CanCallerSee(caller, spec, existing))
                throw ProblemException.NotFound();

            await spec.Hooks.BeforeDeleteAsync(tx, caller, existing, ct);
            if (spec.SoftDelete)
                await CatalogRecovery.SetDeletedAsync(tx, caller, existing, true, ct);
            else
                await DeleteRecordAsync(tx, existing, ct);
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, existing, ctx.RequestServices);

            return Results.NoContent();
        }).WithSummary($"Delete {spec.Entity}");

        group.MapPost("/{id}/restore", async (HttpContext ctx, string id, DbSession db, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, spec.EffectiveTrashPermission(), ct);
            var uuid = ParsePathGuid(id);

            await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
            var existing = await FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, spec, uuid, forUpdate: true, ct);
            if (existing is not null)
                throw new DbConflictException();

            await using var cmd = tx.CreateCommand("""
                select rev_type, data
                from public.audit_record
                where tenant_id = $1 and entity_type = $2 and entity_id = $3
                order by revision_id desc
                limit 1
                """);
            cmd.Parameters.AddWithValue(caller.TenantId);
            cmd.Parameters.AddWithValue(spec.Entity);
            cmd.Parameters.AddWithValue(uuid);

            string? snapshotJson = null;
            short revType = -1;
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                {
                    revType = reader.GetInt16(0);
                    snapshotJson = reader.GetString(1);
                }
            }

            if (snapshotJson is null || revType != 2)
                throw ProblemException.NotFound();

            var node = JsonNode.Parse(snapshotJson)?.AsObject()
                ?? throw ProblemException.Internal();

            var restored = ParseAndValidateRecord(spec, node, restoreMode: true);
            restored.Id = uuid;
            if (!CanCallerSee(caller, spec, restored))
                throw ProblemException.NotFound();
            await spec.Hooks.ValidateAsync(tx, caller, restored, null, ct);
            if (spec.SoftDelete)
                await CatalogRecovery.SetDeletedAsync(tx, caller, restored, false, ct);
            else
                await InsertRecordAsync(tx, restored, ct);
            await spec.Hooks.AfterCreateAsync(tx, caller, restored, ct);
            await tx.CommitAsync(ct);
            spec.Hooks.AfterCommit(caller, restored, ctx.RequestServices);

            var saved = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var found = await FindRecordAsync(conn, null, caller.CompanyId, spec, uuid, false, token);
                if (found is not null)
                    await spec.Hooks.PreloadAsync(conn, null, caller, [found], token);
                return found;
            }, ct);

            return Results.Text(PresentRecord(caller, saved ?? restored, ctx.RequestServices).ToJsonString(), "application/json");
        }).WithSummary($"Restore deleted {spec.Entity}");

        return group;
    }

    public static async Task<bool> ExistsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string tenantId, ResourceSpec spec, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"select exists (select 1 from {spec.Table} where tenant_id = public.core_tenant($1) and id = $2 and deleted_at is null for share)", conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(id);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    public static async Task<CrudRecord?> FindRecordAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        ResourceSpec spec,
        Guid id,
        bool forUpdate,
        CancellationToken ct)
    {
        var cols = spec.SelectColumnList;
        var sql = $"select {cols} from {spec.Table} where tenant_id = public.core_tenant($1) and id = $2 and deleted_at is null" + (forUpdate ? " for update" : string.Empty);

        if (!forUpdate && spec.Children.Count > 0)
        {
            await using var batch = new NpgsqlBatch(conn, tx);
            var parentCmd = new NpgsqlBatchCommand(sql);
            parentCmd.Parameters.AddWithValue(tenantId);
            parentCmd.Parameters.AddWithValue(id);
            batch.BatchCommands.Add(parentCmd);

            for (var c = 0; c < spec.Children.Count; c++)
            {
                var childCmd = new NpgsqlBatchCommand(spec.Children[c].SelectSingleSql);
                childCmd.Parameters.AddWithValue(tenantId);
                childCmd.Parameters.AddWithValue(id);
                batch.BatchCommands.Add(childCmd);
            }

            await using var reader = await batch.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return null;

            var rec = ReadRecordRow(reader, spec);
            for (var c = 0; c < spec.Children.Count; c++)
            {
                await reader.NextResultAsync(ct);
                var child = spec.Children[c];
                while (await reader.ReadAsync(ct))
                {
                    var row = new ChildRow(child.Fields.Count) { Id = reader.GetGuid(0) };
                    for (var i = 0; i < child.Fields.Count; i++)
                        row.Values[i] = ReadTypedValue(reader, i + 2, child.Fields[i]);
                    rec.Children[c].Add(row);
                }
            }
            return rec;
        }

        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue(tenantId);
        cmd.Parameters.AddWithValue(id);

        var rows = await ReadRecordsAsync(cmd, spec, ct);
        if (rows.Count == 0) return null;
        await LoadChildrenAsync(conn, tenantId, rows, ct, tx);
        return rows[0];
    }

    public static async Task InsertRecordAsync(DbWriteTx tx, CrudRecord record, CancellationToken ct)
    {
        var spec = record.Spec;
        record.Id ??= Guid.CreateVersion7();

        var cols = new List<string>(spec.Fields.Count + 6)
        {
            "tenant_id", "id", "created_at", "created_by", "updated_at", "updated_by"
        };
        foreach (var f in spec.Fields) cols.Add(f.SqlColumn);

        var placeholders = string.Join(", ", Enumerable.Range(1, cols.Count).Select(i => i == 1 ? "public.core_tenant($1)" : $"${i}"));
        await using var cmd = tx.CreateCommand($"insert into {spec.Table} ({string.Join(", ", cols)}) values ({placeholders})");
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(record.Id.Value);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        for (var i = 0; i < spec.Fields.Count; i++)
            AddTypedParameter(cmd, spec.Fields[i], record.Values[i]);

        try
        {
            await cmd.ExecuteNonQueryAsync(ct);
            for (var c = 0; c < spec.Children.Count; c++)
                await InsertChildrenAsync(tx, spec.Children[c], record.Id.Value, record.Children[c], ct);

            await tx.AuditAsync(spec.Entity, record.Id.Value, AuditRevType.Create, BuildSnapshotJson(record), ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    public static async Task UpdateRecordAsync(DbWriteTx tx, CrudRecord existing, CrudRecord record, CancellationToken ct)
    {
        var spec = record.Spec;
        var id = existing.Id!.Value;
        record.Id = id;

        var sets = new List<string>(spec.Fields.Count + 2) { "updated_at = $1", "updated_by = $2" };
        for (var i = 0; i < spec.Fields.Count; i++)
            sets.Add($"{spec.Fields[i].SqlColumn} = ${i + 3}");

        var tenantParam = spec.Fields.Count + 3;
        var idParam = spec.Fields.Count + 4;

        await using var cmd = tx.CreateCommand(
            $"update {spec.Table} set {string.Join(", ", sets)} where tenant_id = public.core_tenant(${tenantParam}) and id = ${idParam}");
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
        for (var i = 0; i < spec.Fields.Count; i++)
            AddTypedParameter(cmd, spec.Fields[i], record.Values[i]);
        cmd.Parameters.AddWithValue(tx.TenantId);
        cmd.Parameters.AddWithValue(id);

        try
        {
            await cmd.ExecuteNonQueryAsync(ct);

            for (var c = 0; c < spec.Children.Count; c++)
                await MergeChildrenAsync(tx, spec.Children[c], id, existing.Children[c], record.Children[c], ct);

            var beforeJson = BuildSnapshotJson(existing);
            var afterJson = BuildSnapshotJson(record);
            if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
                await tx.AuditAsync(spec.Entity, id, AuditRevType.Update, afterJson, ct, beforeJson);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    public static async Task DeleteRecordAsync(DbWriteTx tx, CrudRecord existing, CancellationToken ct)
    {
        var spec = existing.Spec;
        var id = existing.Id!.Value;
        try
        {
            for (var c = 0; c < spec.Children.Count; c++)
            {
                var child = spec.Children[c];
                await using var delChild = tx.CreateCommand($"delete from {child.Table} where tenant_id = public.core_tenant($1) and {child.ParentColumn} = $2");
                delChild.Parameters.AddWithValue(tx.TenantId);
                delChild.Parameters.AddWithValue(id);
                await delChild.ExecuteNonQueryAsync(ct);
            }

            await using var delCmd = tx.CreateCommand($"delete from {spec.Table} where tenant_id = public.core_tenant($1) and id = $2");
            delCmd.Parameters.AddWithValue(tx.TenantId);
            delCmd.Parameters.AddWithValue(id);
            await delCmd.ExecuteNonQueryAsync(ct);

            await tx.AuditAsync(spec.Entity, id, AuditRevType.Delete, BuildSnapshotJson(existing), ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    private static async Task InsertChildrenAsync(DbWriteTx tx, ChildSpec child, Guid parentId, List<ChildRow> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            row.Id ??= Guid.CreateVersion7();
            var cols = new List<string>(child.Fields.Count + 7)
            {
                "tenant_id", "id", child.ParentColumn, "created_at", "created_by", "updated_at", "updated_by"
            };
            foreach (var f in child.Fields) cols.Add(f.SqlColumn);
            var placeholders = string.Join(", ", Enumerable.Range(1, cols.Count).Select(i => i == 1 ? "public.core_tenant($1)" : $"${i}"));

            await using var cmd = tx.CreateCommand($"insert into {child.Table} ({string.Join(", ", cols)}) values ({placeholders})");
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(row.Id.Value);
            cmd.Parameters.AddWithValue(parentId);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            for (var i = 0; i < child.Fields.Count; i++)
                AddTypedParameter(cmd, child.Fields[i], row.Values[i]);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task MergeChildrenAsync(DbWriteTx tx, ChildSpec child, Guid parentId, List<ChildRow> existing, List<ChildRow> incoming, CancellationToken ct)
    {
        var keptIds = incoming.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToHashSet();
        var toDelete = existing.Where(e => e.Id.HasValue && !keptIds.Contains(e.Id.Value)).Select(e => e.Id!.Value).ToArray();
        if (toDelete.Length > 0)
        {
            await using var del = tx.CreateCommand($"delete from {child.Table} where tenant_id = public.core_tenant($1) and id = any($2)");
            del.Parameters.AddWithValue(tx.TenantId);
            del.Parameters.AddWithValue(toDelete);
            await del.ExecuteNonQueryAsync(ct);
        }

        var existingMap = existing.Where(e => e.Id.HasValue).ToDictionary(e => e.Id!.Value);
        var toInsert = new List<ChildRow>();

        foreach (var row in incoming)
        {
            if (row.Id.HasValue && existingMap.ContainsKey(row.Id.Value))
            {
                var sets = new List<string>(child.Fields.Count + 2) { "updated_at = $1", "updated_by = $2" };
                for (var i = 0; i < child.Fields.Count; i++)
                    sets.Add($"{child.Fields[i].SqlColumn} = ${i + 3}");
                var tenantP = child.Fields.Count + 3;
                var idP = child.Fields.Count + 4;
                await using var upd = tx.CreateCommand($"update {child.Table} set {string.Join(", ", sets)} where tenant_id = public.core_tenant(${tenantP}) and id = ${idP}");
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
                for (var i = 0; i < child.Fields.Count; i++)
                    AddTypedParameter(upd, child.Fields[i], row.Values[i]);
                upd.Parameters.AddWithValue(tx.TenantId);
                upd.Parameters.AddWithValue(row.Id.Value);
                await upd.ExecuteNonQueryAsync(ct);
            }
            else
            {
                toInsert.Add(row);
            }
        }

        if (toInsert.Count > 0)
            await InsertChildrenAsync(tx, child, parentId, toInsert, ct);
    }

    private static CrudRecord ReadRecordRow(NpgsqlDataReader reader, ResourceSpec spec)
    {
        var rec = new CrudRecord(spec) { Id = reader.GetGuid(0) };
        for (var i = 0; i < spec.Fields.Count; i++)
            rec.Values[i] = ReadTypedValue(reader, i + 1, spec.Fields[i]);
        return rec;
    }

    public static async Task<List<CrudRecord>> ReadRecordsAsync(NpgsqlCommand cmd, ResourceSpec spec, CancellationToken ct)
    {
        var list = new List<CrudRecord>(20);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadRecordRow(reader, spec));
        return list;
    }

    private static async Task ReadChildrenFromReaderAsync(
        NpgsqlDataReader reader,
        ChildSpec child,
        int childIndex,
        Dictionary<Guid, CrudRecord> byId,
        CancellationToken ct)
    {
        while (await reader.ReadAsync(ct))
        {
            var row = new ChildRow(child.Fields.Count) { Id = reader.GetGuid(0) };
            var parentId = reader.GetGuid(1);
            for (var i = 0; i < child.Fields.Count; i++)
                row.Values[i] = ReadTypedValue(reader, i + 2, child.Fields[i]);

            if (byId.TryGetValue(parentId, out var parent))
                parent.Children[childIndex].Add(row);
        }
    }

    public static async Task LoadChildrenAsync(NpgsqlConnection conn, string tenantId, List<CrudRecord> records, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        if (records.Count == 0) return;
        var spec = records[0].Spec;
        if (spec.Children.Count == 0) return;

        var ids = new Guid[records.Count];
        var byId = new Dictionary<Guid, CrudRecord>(records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            var id = records[i].Id!.Value;
            ids[i] = id;
            byId[id] = records[i];
        }

        if (spec.Children.Count == 1)
        {
            var child = spec.Children[0];
            await using var cmd = new NpgsqlCommand(child.SelectManySql, conn, tx);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(ids);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            await ReadChildrenFromReaderAsync(reader, child, 0, byId, ct);
            return;
        }

        await using var batch = new NpgsqlBatch(conn, tx);
        for (var c = 0; c < spec.Children.Count; c++)
        {
            var cmd = new NpgsqlBatchCommand(spec.Children[c].SelectManySql);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(ids);
            batch.BatchCommands.Add(cmd);
        }

        await using var batchReader = await batch.ExecuteReaderAsync(ct);
        for (var c = 0; c < spec.Children.Count; c++)
        {
            if (c > 0) await batchReader.NextResultAsync(ct);
            await ReadChildrenFromReaderAsync(batchReader, spec.Children[c], c, byId, ct);
        }
    }

    private static readonly JsonEncodedText IdPropertyName = JsonEncodedText.Encode("id");

    public static IResult WriteRecordsResult(CallerContext caller, List<CrudRecord> records, IServiceProvider? services = null)
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(256, records.Count * 512));
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            for (var i = 0; i < records.Count; i++)
                WriteRecordJson(writer, caller, records[i], services);
            writer.WriteEndArray();
        }
        return Results.Bytes(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    public static IResult WriteRecordResult(CallerContext caller, CrudRecord record, IServiceProvider? services = null, int statusCode = StatusCodes.Status200OK)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new Utf8JsonWriter(buffer))
            WriteRecordJson(writer, caller, record, services);
        return statusCode == StatusCodes.Status200OK
            ? Results.Bytes(buffer.WrittenMemory, "application/json; charset=utf-8")
            : new RawJsonResult(buffer.WrittenMemory, statusCode);
    }

    private sealed class RawJsonResult(ReadOnlyMemory<byte> payload, int statusCode) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.ContentType = "application/json; charset=utf-8";
            httpContext.Response.ContentLength = payload.Length;
            return httpContext.Response.Body.WriteAsync(payload, httpContext.RequestAborted).AsTask();
        }
    }

    public static void WriteRecordJson(Utf8JsonWriter writer, CallerContext caller, CrudRecord record, IServiceProvider? services = null)
    {
        writer.WriteStartObject();
        if (record.Id.HasValue)
            writer.WriteString(IdPropertyName, record.Id.Value);
        else
            writer.WriteNull(IdPropertyName);

        var spec = record.Spec;
        var isOwner = caller.Access.Owner;
        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (f.Mode == FieldMode.Hidden) continue;
            if (!isOwner && !string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission))
            {
                writer.WriteNull(f.EncodedJsonName);
                continue;
            }
            WriteTypedProperty(writer, f, record.Values[i]);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            writer.WriteStartArray(child.EncodedJsonName);
            var childRows = record.Children[c];
            for (var r = 0; r < childRows.Count; r++)
            {
                var row = childRows[r];
                writer.WriteStartObject();
                if (row.Id.HasValue)
                    writer.WriteString(IdPropertyName, row.Id.Value);
                else
                    writer.WriteNull(IdPropertyName);

                for (var i = 0; i < child.Fields.Count; i++)
                {
                    var cf = child.Fields[i];
                    if (cf.Mode == FieldMode.Hidden) continue;
                    if ((!isOwner && !string.IsNullOrEmpty(cf.ReadPermission) && !caller.Can(cf.ReadPermission)) ||
                        spec.Hooks.ShouldMaskChildField(caller, record, child, cf))
                    {
                        writer.WriteNull(cf.EncodedJsonName);
                        continue;
                    }
                    WriteTypedProperty(writer, cf, row.Values[i]);
                }
                spec.Hooks.WriteChildExtraProperties(child, row, writer);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        spec.Hooks.WriteExtraProperties(caller, record, writer, services);
        writer.WriteEndObject();
    }

    private static void WriteTypedProperty(Utf8JsonWriter writer, FieldSpec f, object? value)
    {
        if (value is null)
        {
            writer.WriteNull(f.EncodedJsonName);
            return;
        }

        switch (f.Kind)
        {
            case ColumnKind.Text:
                writer.WriteString(f.EncodedJsonName, (string)value);
                break;
            case ColumnKind.Bool:
                writer.WriteBoolean(f.EncodedJsonName, (bool)value);
                break;
            case ColumnKind.Uuid:
                writer.WriteString(f.EncodedJsonName, (Guid)value);
                break;
            case ColumnKind.SmallInt:
                writer.WriteNumber(f.EncodedJsonName, (short)value);
                break;
            case ColumnKind.Int:
                writer.WriteNumber(f.EncodedJsonName, (int)value);
                break;
            case ColumnKind.BigInt:
                writer.WriteNumber(f.EncodedJsonName, (long)value);
                break;
            case ColumnKind.Decimal:
                writer.WriteString(
                    f.EncodedJsonName,
                    Math.Round((decimal)value, f.DecimalScale, MidpointRounding.AwayFromZero)
                        .ToString($"F{f.DecimalScale}", CultureInfo.InvariantCulture));
                break;
            case ColumnKind.Date:
            {
                Span<char> buf = stackalloc char[10];
                ((DateOnly)value).TryFormat(buf, out var written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                writer.WriteString(f.EncodedJsonName, buf[..written]);
                break;
            }
            case ColumnKind.Instant:
            {
                Span<char> buf = stackalloc char[24];
                ((DateTimeOffset)value).UtcDateTime.TryFormat(buf, out var written, "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                writer.WriteString(f.EncodedJsonName, buf[..written]);
                break;
            }
            case ColumnKind.Json:
                writer.WritePropertyName(f.EncodedJsonName);
                writer.WriteRawValue((string)value, skipInputValidation: true);
                break;
            case ColumnKind.TextList:
            {
                var items = (string[])value;
                writer.WriteStartArray(f.EncodedJsonName);
                for (var i = 0; i < items.Length; i++)
                    writer.WriteStringValue(items[i]);
                writer.WriteEndArray();
                break;
            }
            default:
                writer.WriteString(f.EncodedJsonName, value.ToString());
                break;
        }
    }

    public static JsonObject PresentRecord(CallerContext caller, CrudRecord record, IServiceProvider? services = null)
    {
        var obj = new JsonObject { ["id"] = record.Id?.ToString() };
        var spec = record.Spec;
        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (f.Mode == FieldMode.Hidden) continue;
            if (!string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission))
            {
                obj[f.JsonName] = null;
                continue;
            }
            obj[f.JsonName] = ToJsonNode(f, record.Values[i]);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            var arr = new JsonArray();
            foreach (var row in record.Children[c])
            {
                var childObj = new JsonObject { ["id"] = row.Id?.ToString() };
                for (var i = 0; i < child.Fields.Count; i++)
                {
                    var cf = child.Fields[i];
                    if (cf.Mode == FieldMode.Hidden) continue;
                    if ((!string.IsNullOrEmpty(cf.ReadPermission) && !caller.Can(cf.ReadPermission)) ||
                        spec.Hooks.ShouldMaskChildField(caller, record, child, cf))
                    {
                        childObj[cf.JsonName] = null;
                        continue;
                    }
                    childObj[cf.JsonName] = ToJsonNode(cf, row.Values[i]);
                }
                arr.Add((JsonNode)childObj);
            }
            obj[child.JsonName] = arr;
        }

        if (services is not null)
            spec.Hooks.Present(caller, record, obj, services);
        else
            spec.Hooks.Present(caller, record, obj);
        return obj;
    }

    public static string BuildSnapshotJson(CrudRecord record)
    {
        var obj = new JsonObject { ["id"] = record.Id?.ToString() };
        for (var i = 0; i < record.Spec.Fields.Count; i++)
            obj[record.Spec.Fields[i].JsonName] = ToJsonNode(record.Spec.Fields[i], record.Values[i]);

        for (var c = 0; c < record.Spec.Children.Count; c++)
        {
            var child = record.Spec.Children[c];
            var arr = new JsonArray();
            foreach (var row in record.Children[c])
            {
                var co = new JsonObject { ["id"] = row.Id?.ToString() };
                for (var i = 0; i < child.Fields.Count; i++)
                    co[child.Fields[i].JsonName] = ToJsonNode(child.Fields[i], row.Values[i]);
                arr.Add((JsonNode)co);
            }
            obj[child.JsonName] = arr;
        }

        return obj.ToJsonString();
    }

    private static JsonNode? PresentSnapshot(ResourceSpec spec, CallerContext caller, string snapshotJson, IServiceProvider? services)
    {
        var parsed = JsonNode.Parse(snapshotJson);
        if (parsed is not JsonObject obj)
            return parsed;

        var rec = HydrateFromSnapshot(spec, obj);
        return PresentRecord(caller, rec, services);
    }

    private static CrudRecord HydrateFromSnapshot(ResourceSpec spec, JsonObject obj)
    {
        var record = new CrudRecord(spec);
        var ignoredErrors = new ValidationErrors();
        if (obj.TryGetPropertyValue("id", out var idNode) && idNode is JsonValue idVal &&
            idVal.TryGetValue<string>(out var idStr) && Guid.TryParse(idStr, out var gid))
        {
            record.Id = gid;
        }

        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (obj.TryGetPropertyValue(f.JsonName, out var node))
            {
                try { record.Values[i] = ParseFieldValue(f, node, f.JsonName, ignoredErrors, allowNullPrimitive: true); }
                catch { record.Values[i] = ResolveDefault(f); }
            }
            else
            {
                record.Values[i] = ResolveDefault(f);
            }
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            if (!obj.TryGetPropertyValue(child.JsonName, out var childNode) || childNode is not JsonArray arr)
                continue;
            for (var r = 0; r < arr.Count; r++)
            {
                if (arr[r] is not JsonObject itemObj) continue;
                var row = new ChildRow(child.Fields.Count);
                if (itemObj.TryGetPropertyValue("id", out var cidNode) && cidNode is JsonValue cjv &&
                    cjv.TryGetValue<string>(out var cidStr) && Guid.TryParse(cidStr, out var cid))
                {
                    row.Id = cid;
                }
                for (var fi = 0; fi < child.Fields.Count; fi++)
                {
                    var cf = child.Fields[fi];
                    if (itemObj.TryGetPropertyValue(cf.JsonName, out var fn))
                    {
                        try { row.Values[fi] = ParseFieldValue(cf, fn, cf.JsonName, ignoredErrors, allowNullPrimitive: true); }
                        catch { row.Values[fi] = ResolveDefault(cf); }
                    }
                    else
                    {
                        row.Values[fi] = ResolveDefault(cf);
                    }
                }
                record.Children[c].Add(row);
            }
        }

        return record;
    }

    private static CrudRecord ParseAndValidateRecord(ResourceSpec spec, JsonObject body, bool restoreMode = false)
    {
        var record = new CrudRecord(spec);
        var errors = new ValidationErrors();

        if (body.TryGetPropertyValue("id", out var idNode) && idNode is not null)
        {
            if (idNode is not JsonValue jv || !jv.TryGetValue<string>(out var idStr) || !Guid.TryParse(idStr, out var parsedId))
                throw ProblemException.BadRequest("JSON inválido: o valor de 'id' deve ser um UUID.");
            record.Id = parsedId;
        }

        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (!restoreMode && f.Mode != FieldMode.ReadWrite)
            {
                record.Values[i] = ResolveDefault(f);
                continue;
            }

            if (body.TryGetPropertyValue(f.JsonName, out var node))
            {
                record.ProvidedFields.Add(f.JsonName);
                record.Values[i] = ParseFieldValue(f, node, f.JsonName, errors);
            }
            else
            {
                record.Values[i] = ResolveDefault(f);
            }

            ValidateFieldValue(f, record.Values[i], f.JsonName, errors);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            if (!body.TryGetPropertyValue(child.JsonName, out var childNode) || childNode is null)
                continue;

            record.ProvidedFields.Add(child.JsonName);

            if (childNode is not JsonArray arr)
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{child.JsonName}' deve ser uma lista.");

            for (var r = 0; r < arr.Count; r++)
            {
                if (arr[r] is not JsonObject itemObj)
                    throw ProblemException.BadRequest($"JSON inválido: item {r} de '{child.JsonName}' deve ser um objeto.");

                var row = new ChildRow(child.Fields.Count);
                if (itemObj.TryGetPropertyValue("id", out var cidNode) && cidNode is not null)
                {
                    if (cidNode is not JsonValue cjv || !cjv.TryGetValue<string>(out var cidStr) || !Guid.TryParse(cidStr, out var parsedCid))
                        throw ProblemException.BadRequest($"JSON inválido: '{child.JsonName}[{r}].id' deve ser um UUID.");
                    row.Id = parsedCid;
                }

                for (var fi = 0; fi < child.Fields.Count; fi++)
                {
                    var cf = child.Fields[fi];
                    var path = $"{child.JsonName}[{r}].{cf.JsonName}";
                    if (itemObj.TryGetPropertyValue(cf.JsonName, out var fn))
                        row.Values[fi] = ParseFieldValue(cf, fn, path, errors);
                    else
                        row.Values[fi] = ResolveDefault(cf);

                    ValidateFieldValue(cf, row.Values[fi], path, errors);
                }
                record.Children[c].Add(row);
            }
        }

        errors.ThrowIfAny();
        return record;
    }

    private static object? ResolveDefault(FieldSpec f)
    {
        if (f.DefaultToday && f.Kind == ColumnKind.Date)
            return DateOnly.FromDateTime(DateTime.UtcNow);
        return f.DefaultValue;
    }

    private static object? ParseFieldValue(FieldSpec f, JsonNode? node, string path, ValidationErrors errors, bool allowNullPrimitive = false)
    {
        if (node is null)
        {
            if (!allowNullPrimitive && f.DefaultValue is not null &&
                f.Kind is ColumnKind.SmallInt or ColumnKind.Int or ColumnKind.BigInt or ColumnKind.Bool)
            {
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' não pode ser nulo.");
            }
            return null;
        }

        switch (f.Kind)
        {
            case ColumnKind.Text:
                if (node is not JsonValue tv || !tv.TryGetValue<string>(out var s))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um texto.");
                return f.Transform is not null ? f.Transform(s) : s;

            case ColumnKind.Bool:
                if (node is not JsonValue bv || !bv.TryGetValue<bool>(out var b))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser true ou false.");
                return b;

            case ColumnKind.Uuid:
                if (node is not JsonValue uv || !uv.TryGetValue<string>(out var us) || !Guid.TryParse(us, out var g))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um UUID.");
                return g;

            case ColumnKind.SmallInt:
                if (node is not JsonValue sv || !sv.TryGetValue<short>(out var sh))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return sh;

            case ColumnKind.Int:
                if (node is not JsonValue iv || !iv.TryGetValue<int>(out var i))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return i;

            case ColumnKind.BigInt:
                if (node is not JsonValue lv || !lv.TryGetValue<long>(out var l))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número inteiro.");
                return l;

            case ColumnKind.Decimal:
                if (node is JsonValue dv)
                {
                    if (dv.TryGetValue<decimal>(out var dec)) return Math.Round(dec, f.DecimalScale, MidpointRounding.AwayFromZero);
                    if (dv.TryGetValue<string>(out var ds) && decimal.TryParse(ds, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec))
                        return Math.Round(parsedDec, f.DecimalScale, MidpointRounding.AwayFromZero);
                }
                throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um número.");

            case ColumnKind.Date:
                if (node is not JsonValue dtv || !dtv.TryGetValue<string>(out var dtStr) ||
                    !DateOnly.TryParseExact(dtStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dOnly))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser uma data (aaaa-mm-dd).");
                return dOnly;

            case ColumnKind.Instant:
                if (node is not JsonValue insV || !insV.TryGetValue<string>(out var insStr) ||
                    !DateTimeOffset.TryParse(insStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser um instante (ISO 8601).");
                return dto;

            case ColumnKind.Json:
                return node.ToJsonString();

            case ColumnKind.TextList:
                if (node is not JsonArray strArr)
                    throw ProblemException.BadRequest($"JSON inválido: o valor de '{path}' deve ser uma lista.");
                var list = new List<string>(strArr.Count);
                for (var idx = 0; idx < strArr.Count; idx++)
                {
                    if (strArr[idx] is not JsonValue sv2 || !sv2.TryGetValue<string>(out var item))
                        throw ProblemException.BadRequest($"JSON inválido: '{path}[{idx}]' deve ser um texto.");
                    var trimmed = item.Trim();
                    if (trimmed.Length == 0)
                    {
                        if (!f.AllowBlankElements)
                            errors.Add($"{path}[{idx}].<list element>", "não deve estar em branco");
                    }
                    else if (f.MaxLength.HasValue && trimmed.Length > f.MaxLength.Value)
                        errors.Add($"{path}[{idx}].<list element>", $"deve ter no máximo {f.MaxLength.Value} caracteres");
                    list.Add(trimmed);
                }
                return list.ToArray();

            default:
                errors.Add(path, "Tipo não suportado.");
                return null;
        }
    }

    private static void ValidateFieldValue(FieldSpec f, object? value, string path, ValidationErrors errors)
    {
        if (value is null)
        {
            if (f.Required || f.NotBlank)
                errors.Add(path, "não deve ser nulo");
            return;
        }

        if (value is string s)
        {
            if (f.NotBlank && string.IsNullOrWhiteSpace(s))
                errors.Add(path, "não deve estar em branco");
            if (f.MaxLength.HasValue && s.Length > f.MaxLength.Value)
                errors.Add(path, $"deve ter no máximo {f.MaxLength.Value} caracteres");
            if (!string.IsNullOrEmpty(s) && !f.MatchesPattern(s))
                errors.Add(path, f.PatternMessage ?? "formato inválido");
        }
        else if (value is short or int or long or decimal)
        {
            var num = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (f.MinValue.HasValue && num < f.MinValue.Value)
                errors.Add(path, $"deve ser maior ou igual a {f.MinValue.Value}");
            if (f.MaxValue.HasValue && num > f.MaxValue.Value)
                errors.Add(path, $"deve ser menor ou igual a {f.MaxValue.Value}");
        }
    }

    private static void KeepNonWritableFields(CrudRecord existing, CrudRecord incoming)
    {
        for (var i = 0; i < existing.Spec.Fields.Count; i++)
        {
            if (existing.Spec.Fields[i].Mode != FieldMode.ReadWrite)
                incoming.Values[i] = existing.Values[i];
        }
    }

    private static object? ReadTypedValue(NpgsqlDataReader reader, int ordinal, FieldSpec f)
    {
        if (reader.IsDBNull(ordinal)) return null;
        return f.Kind switch
        {
            ColumnKind.Text => reader.GetString(ordinal),
            ColumnKind.Bool => reader.GetBoolean(ordinal),
            ColumnKind.Uuid => reader.GetGuid(ordinal),
            ColumnKind.SmallInt => reader.GetInt16(ordinal),
            ColumnKind.Int => reader.GetInt32(ordinal),
            ColumnKind.BigInt => reader.GetInt64(ordinal),
            ColumnKind.Decimal => reader.GetDecimal(ordinal),
            ColumnKind.Date => reader.GetFieldValue<DateOnly>(ordinal),
            ColumnKind.Instant => reader.GetFieldValue<DateTimeOffset>(ordinal),
            ColumnKind.Json => reader.GetString(ordinal),
            ColumnKind.TextList => reader.GetFieldValue<string[]>(ordinal),
            _ => reader.GetValue(ordinal)
        };
    }

    private static void AddTypedParameter(NpgsqlCommand cmd, FieldSpec f, object? value)
    {
        if (value is null)
        {
            cmd.Parameters.AddWithValue(DBNull.Value);
            return;
        }

        if (f.Kind == ColumnKind.Json)
        {
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = value });
            return;
        }

        cmd.Parameters.AddWithValue(value);
    }

    private static JsonNode? ToJsonNode(FieldSpec f, object? value)
    {
        if (value is null) return null;
        return f.Kind switch
        {
            ColumnKind.Text => JsonValue.Create((string)value),
            ColumnKind.Bool => JsonValue.Create((bool)value),
            ColumnKind.Uuid => JsonValue.Create(((Guid)value).ToString()),
            ColumnKind.SmallInt => JsonValue.Create((short)value),
            ColumnKind.Int => JsonValue.Create((int)value),
            ColumnKind.BigInt => JsonValue.Create((long)value),
            ColumnKind.Decimal => JsonValue.Create(
                Math.Round((decimal)value, f.DecimalScale, MidpointRounding.AwayFromZero)
                    .ToString($"F{f.DecimalScale}", CultureInfo.InvariantCulture)),
            ColumnKind.Date => JsonValue.Create(((DateOnly)value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ColumnKind.Instant => JsonValue.Create(((DateTimeOffset)value).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)),
            ColumnKind.Json => JsonNode.Parse((string)value),
            ColumnKind.TextList => BuildTextArray((string[])value),
            _ => JsonValue.Create(value.ToString())
        };
    }

    private static JsonArray BuildTextArray(string[] items)
    {
        var arr = new JsonArray();
        foreach (var item in items)
            arr.Add((JsonNode)JsonValue.Create(item)!);
        return arr;
    }

    public static void RequireEditableStatus(CrudRecord existing, params string[] editableStatuses)
    {
        var status = existing.GetString("status") ?? string.Empty;
        if (!editableStatuses.Contains(status, StringComparer.Ordinal))
            throw ProblemException.Conflict("invalid_status", $"Um documento em {status} não pode ser alterado nem excluído.");
    }

    public static ProblemException InvalidDocumentStatus(string status, string action) =>
        ProblemException.Conflict("invalid_status", $"Não é possível {action} um documento em {status}.");

    private static string BuildSelectColumnList(ResourceSpec spec)
    {
        var sb = new StringBuilder("id");
        foreach (var f in spec.Fields)
            sb.Append(", ").Append(f.SqlColumn);
        return sb.ToString();
    }

    private static List<(string Key, string Value)> ExtractQueryParams(IQueryCollection query)
    {
        var list = new List<(string, string)>();
        foreach (var (k, vals) in query)
        {
            foreach (var v in vals)
                list.Add((k, v ?? string.Empty));
        }
        return list;
    }

    private static void ApplyStoreScope(CallerContext caller, ResourceSpec spec, SqlQueryBuilder where)
    {
        if (string.IsNullOrEmpty(spec.StoreJsonField) || !caller.HasStoreRestriction) return;
        var idx = spec.FieldIndex(spec.StoreJsonField);
        if (idx < 0) return;
        where.Push($" and {spec.Fields[idx].SqlColumn} = any(").Bind(caller.Access.StoreIds).Push(")");
    }

    private static bool CanCallerSee(CallerContext caller, ResourceSpec spec, CrudRecord record)
    {
        if (!string.IsNullOrEmpty(spec.StoreJsonField) && caller.HasStoreRestriction)
        {
            var storeId = record.GetGuid(spec.StoreJsonField);
            if (!storeId.HasValue || !caller.Access.StoreIds.Contains(storeId.Value))
                return false;
        }
        return spec.Hooks.CanSee(caller, record);
    }

    private static void EnforceRecordStoreScope(CallerContext caller, ResourceSpec spec, CrudRecord record)
    {
        if (string.IsNullOrEmpty(spec.StoreJsonField) || !caller.HasStoreRestriction) return;
        caller.RequireStoreAccess(record.GetGuid(spec.StoreJsonField));
    }

    private static Guid ParsePathGuid(string raw)
    {
        if (!Guid.TryParse(raw, out var id))
            throw ProblemException.BadRequest("Parâmetro inválido no caminho.");
        return id;
    }

    private static async Task<JsonObject> ReadJsonObjectAsync(HttpContext ctx, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 && !contentType.StartsWith("application/json", StringComparison.Ordinal) && !contentType.Contains("+json", StringComparison.Ordinal))
            throw ProblemException.UnsupportedMediaType();

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
            throw ProblemException.Invalid("entity", "não deve ser nulo");

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw ProblemException.BadRequest($"JSON inválido: {ex.Message}");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }
}
