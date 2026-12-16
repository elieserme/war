using System.Globalization;
using System.Text;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public enum ColumnKind
{
    Text,
    Bool,
    Uuid,
    SmallInt,
    Int,
    BigInt,
    Decimal,
    Date,
    Instant,
    Json,
    TextList
}

public sealed record FilterColumn(string JsonName, string SqlColumn, ColumnKind Kind, bool Nullable = true, bool Exact = false);

/// <summary>
/// Parameterized SQL query builder matching Go's core.Query + core.ApplyFilters + core.OrderBy.
/// All column identifiers come exclusively from statically declared FilterColumn allowlists.
/// </summary>
public sealed class SqlQueryBuilder
{
    private static readonly HashSet<string> ReservedParams = new(StringComparer.Ordinal)
    {
        "page", "size", "sort", "q", "format"
    };

    private readonly StringBuilder _sql;
    private readonly List<object?> _parameters = [];

    public SqlQueryBuilder(string initialSql = "")
    {
        _sql = new StringBuilder(initialSql);
    }

    public SqlQueryBuilder Push(string fragment)
    {
        _sql.Append(fragment);
        return this;
    }

    public SqlQueryBuilder Bind(object? value)
    {
        _parameters.Add(value ?? DBNull.Value);
        _sql.Append('$').Append(_parameters.Count);
        return this;
    }

    public string Sql => _sql.ToString();
    public IReadOnlyList<object?> Parameters => _parameters;

    public NpgsqlCommand BuildCommand(NpgsqlConnection conn, NpgsqlTransaction? tx = null)
    {
        var cmd = new NpgsqlCommand(_sql.ToString(), conn, tx);
        foreach (var p in _parameters)
            cmd.Parameters.AddWithValue(p ?? DBNull.Value);
        return cmd;
    }

    public static string EscapeLike(string value) =>
        value.Replace("!", "!!", StringComparison.Ordinal)
             .Replace("%", "!%", StringComparison.Ordinal)
             .Replace("_", "!_", StringComparison.Ordinal);

    public static string SearchPattern(string text) => $"%{EscapeLike(text.Trim())}%";

    public void ApplyFilters(
        IReadOnlyList<FilterColumn> columns,
        IReadOnlyList<(string Key, string Value)> queryParams,
        IReadOnlyList<string> searchSqlColumns,
        IReadOnlySet<string>? extraAllowed = null)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var order = new List<string>();
        string? searchText = null;

        foreach (var (k, v) in queryParams)
        {
            if (k == "q" && searchText is null && !string.IsNullOrWhiteSpace(v))
                searchText = v;

            if (ReservedParams.Contains(k) || (extraAllowed is not null && extraAllowed.Contains(k)))
                continue;

            if (!grouped.TryGetValue(k, out var list))
            {
                list = [];
                grouped[k] = list;
                order.Add(k);
            }
            list.Add(v);
        }

        foreach (var key in order)
        {
            var colon = key.IndexOf(':');
            var name = colon >= 0 ? key[..colon] : key;
            var op = colon >= 0 ? key[(colon + 1)..] : "eq";

            var col = columns.FirstOrDefault(c => c.JsonName == name && c.Kind is not (ColumnKind.Json or ColumnKind.TextList));
            if (col is null)
                throw ProblemException.BadRequest($"Filtro inválido: '{key}'.");

            var values = grouped[key];
            if (col.Kind == ColumnKind.Text)
                ApplyTextFilter(col, op, values, key);
            else
                ApplyValueFilter(col, op, values, key);
        }

        if (!string.IsNullOrWhiteSpace(searchText) && searchSqlColumns.Count > 0)
        {
            var pattern = SearchPattern(searchText);
            Push(" and (");
            for (var i = 0; i < searchSqlColumns.Count; i++)
            {
                if (i > 0) Push(" or ");
                Push($"public.search_text({searchSqlColumns[i]}) like public.search_text(").Bind(pattern).Push(") escape '!'");
            }
            Push(")");
        }
    }

    public static string BuildOrderBy(
        IReadOnlyList<FilterColumn> columns,
        IReadOnlyList<(string Key, string Value)> queryParams,
        string fallbackSql = "id")
    {
        var sortValues = queryParams
            .Where(p => p.Key == "sort" && !string.IsNullOrWhiteSpace(p.Value))
            .SelectMany(p => p.Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

        if (sortValues.Count == 0)
            return $" order by {fallbackSql}";

        var parts = new List<string>(sortValues.Count + 1);
        var hasId = false;
        foreach (var token in sortValues)
        {
            var desc = token.StartsWith('-');
            var name = desc ? token[1..] : token;
            var col = columns.FirstOrDefault(c => c.JsonName == name && c.Kind is not (ColumnKind.Json or ColumnKind.TextList));
            if (col is null)
                throw ProblemException.BadRequest($"Ordenação inválida: '{token}'.");

            if (col.SqlColumn == "id") hasId = true;
            parts.Add(desc ? $"{col.SqlColumn} desc nulls last" : $"{col.SqlColumn} asc nulls last");
        }

        if (!hasId)
            parts.Add("id asc");

        return " order by " + string.Join(", ", parts);
    }

    private void ApplyTextFilter(FilterColumn col, string op, List<string> values, string key)
    {
        var sql = col.SqlColumn;
        var lowered = col.Exact ? sql : $"lower({sql})";

        switch (op)
        {
            case "null":
                Push($" and ({sql} is null or {sql} = '')");
                return;
            case "nnull":
                Push($" and ({sql} is not null and {sql} <> '')");
                return;
            case "in":
                var loweredList = values.Select(v => v.ToLowerInvariant()).ToArray();
                Push($" and {lowered} = any(").Bind(loweredList).Push(")");
                return;
            case "eq":
            case "ne":
            case "contains":
            case "ncontains":
            case "startswith":
            case "endswith":
                break;
            default:
                throw ProblemException.BadRequest($"Filtro inválido: '{key}'.");
        }

        foreach (var value in values)
        {
            var lower = value.ToLowerInvariant();
            var escaped = EscapeLike(lower);
            switch (op)
            {
                case "eq":
                    Push($" and {lowered} = ").Bind(lower);
                    break;
                case "ne":
                    Push($" and ({sql} is null or {lowered} <> ").Bind(lower).Push(")");
                    break;
                case "contains":
                    Push($" and lower({sql}) like ").Bind($"%{escaped}%").Push(" escape '!'");
                    break;
                case "ncontains":
                    Push($" and ({sql} is null or lower({sql}) not like ").Bind($"%{escaped}%").Push(" escape '!')");
                    break;
                case "startswith":
                    Push($" and lower({sql}) like ").Bind($"{escaped}%").Push(" escape '!'");
                    break;
                case "endswith":
                    Push($" and lower({sql}) like ").Bind($"%{escaped}").Push(" escape '!'");
                    break;
            }
        }
    }

    private void ApplyValueFilter(FilterColumn col, string op, List<string> values, string key)
    {
        var sql = col.SqlColumn;
        var ordered = col.Kind is not (ColumnKind.Bool or ColumnKind.Uuid);

        switch (op)
        {
            case "null":
                Push(col.Nullable ? $" and {sql} is null" : " and false");
                return;
            case "nnull":
                Push(col.Nullable ? $" and {sql} is not null" : " and true");
                return;
            case "in":
                Push($" and {sql} in (");
                for (var i = 0; i < values.Count; i++)
                {
                    if (i > 0) Push(", ");
                    Bind(ParseFilterValue(col.Kind, values[i], key));
                }
                Push(")");
                return;
            case "eq":
            case "ne":
                break;
            case "gt":
            case "gte":
            case "lt":
            case "lte":
                if (!ordered)
                    throw ProblemException.BadRequest($"Filtro inválido: '{key}'.");
                break;
            default:
                throw ProblemException.BadRequest($"Filtro inválido: '{key}'.");
        }

        foreach (var value in values)
        {
            var parsed = ParseFilterValue(col.Kind, value, key);
            switch (op)
            {
                case "eq": Push($" and {sql} = ").Bind(parsed); break;
                case "ne": Push($" and ({sql} is null or {sql} <> ").Bind(parsed).Push(")"); break;
                case "gt": Push($" and {sql} > ").Bind(parsed); break;
                case "gte": Push($" and {sql} >= ").Bind(parsed); break;
                case "lt": Push($" and {sql} < ").Bind(parsed); break;
                case "lte": Push($" and {sql} <= ").Bind(parsed); break;
            }
        }
    }

    private static object ParseFilterValue(ColumnKind kind, string value, string key)
    {
        switch (kind)
        {
            case ColumnKind.Bool:
                if (value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
                if (value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
                break;
            case ColumnKind.Uuid:
                if (Guid.TryParse(value, out var g)) return g;
                break;
            case ColumnKind.SmallInt:
                if (short.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
                break;
            case ColumnKind.Int:
                if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
                break;
            case ColumnKind.BigInt:
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
                break;
            case ColumnKind.Decimal:
                if (decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) return d;
                break;
            case ColumnKind.Date:
                if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) return dt;
                break;
            case ColumnKind.Instant:
                if (value.EndsWith('Z') && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
                    return dto;
                break;
        }
        throw ProblemException.BadRequest($"Valor inválido no filtro '{key}': '{value}'.");
    }
}
