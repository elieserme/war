using System.Globalization;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Crud;

/// <summary>The query string of a request, in order and with repeated keys, as the Go API reads it</summary>
public sealed class QueryParams(IReadOnlyList<KeyValuePair<string, string>> pairs)
{
    public IReadOnlyList<KeyValuePair<string, string>> Pairs { get; } = pairs;

    public static QueryParams Of(HttpRequest request)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var part in (request.QueryString.Value ?? "").TrimStart('?').Split('&'))
        {
            if (part.Length == 0)
            {
                continue;
            }
            var cut = part.IndexOf('=');
            var key = cut < 0 ? part : part[..cut];
            var value = cut < 0 ? "" : part[(cut + 1)..];
            try
            {
                list.Add(new(Unescape(key), Unescape(value)));
            }
            catch (UriFormatException)
            {
            }
        }
        return new QueryParams(list);
    }

    private static string Unescape(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    public string? Get(string name) => Pairs.FirstOrDefault(p => p.Key == name).Value;

    public IEnumerable<string> Values(string name) => Pairs.Where(p => p.Key == name).Select(p => p.Value);

    /// <summary>A UUID parameter; 400 when it is not one</summary>
    public Guid? Uuid(string name)
    {
        var text = Get(name);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        return Ids.TryParse(text.Trim(), out var id) ? id : throw InvalidFilter(name);
    }

    /// <summary>A yyyy-MM-dd parameter; 400 when it is not one</summary>
    public DateOnly? Date(string name)
    {
        var text = Get(name);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw InvalidFilter(name);
    }

    /// <summary>true (in any case) or not</summary>
    public bool Flag(string name) => string.Equals(Get(name), "true", StringComparison.OrdinalIgnoreCase);

    private static ProblemException InvalidFilter(string name) => Problem.BadRequest($"Valor inválido no filtro '{name}'.").ToException();

    /// <summary>page from 0, size 20 by default (no maximum); 400 for anything else</summary>
    /// <summary>The most a page takes</summary>
    public const int MaxPageSize = 500;

    public (int Page, int Size) Paging()
    {
        int Read(string name, int fallback)
        {
            var text = Get(name);
            if (string.IsNullOrEmpty(text))
            {
                return fallback;
            }
            return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
                ? n
                : throw Problem.BadRequest("page ou size inválido.").ToException();
        }
        var page = Read("page", 0);
        var size = Read("size", 20);
        if (page < 0 || size < 1 || size > MaxPageSize)
        {
            throw Problem.BadRequest("page ou size inválido.").ToException();
        }
        return (page, size);
    }
}

/// <summary>
/// The filters, the search and the order of a list (docs/02-api.md §8.1), as SQL on the table
/// of the entity (alias t): field[:op]=value with eq ne contains ncontains startswith endswith
/// in null nnull gt gte lt lte, the text ones without case; q over the searched fields, without
/// accents; sort=a,-b then the id. The values are parameters of the statement.
/// </summary>
public static class ListQuery
{
    private static readonly string[] Reserved = ["page", "size", "sort", "q", "format"];

    /// <summary>The conditions of the query string, each as " and (...)"</summary>
    public static void Filter<T>(SqlText sql, IReadOnlyList<ResourceField<T>> fields, QueryParams query,
        IReadOnlyCollection<string> extra, IReadOnlyList<string> search) where T : class
    {
        var groups = new List<(string Key, List<string> Values)>();
        foreach (var (key, value) in query.Pairs)
        {
            var index = groups.FindIndex(g => g.Key == key);
            if (index < 0)
            {
                groups.Add((key, []));
                index = groups.Count - 1;
            }
            groups[index].Values.Add(value);
        }
        foreach (var (key, values) in groups)
        {
            if (Reserved.Contains(key) || extra.Contains(key))
            {
                continue;
            }
            var cut = key.IndexOf(':');
            var name = cut < 0 ? key : key[..cut];
            var op = cut < 0 ? "eq" : key[(cut + 1)..];
            var field = fields.FirstOrDefault(f => f.Name == name) ?? throw InvalidFilter(key);
            sql.Push(" and (");
            if (field.Kind == FieldKind.Text)
            {
                TextFilter(sql, "t." + field.Column, op, values, key);
            }
            else
            {
                ValueFilter(sql, field, "t." + field.Column, op, values, key);
            }
            sql.Push(")");
        }
        var text = query.Get("q")?.Trim();
        if (!string.IsNullOrEmpty(text) && search.Count > 0)
        {
            var pattern = sql.Param("%" + EscapeLike(text) + "%");
            sql.Push(" and (");
            var first = true;
            foreach (var name in search)
            {
                sql.Push((first ? "" : " or ") + Searched("t." + fields.First(f => f.Name == name).Column, pattern));
                first = false;
            }
            sql.Push(")");
        }
    }

    /// <summary>The column, without case nor accents, like the pattern (also without them)</summary>
    public static string Searched(string column, string pattern) =>
        $"public.search_text({column}) like public.search_text({pattern}) escape '!'";

    /// <summary>sort=a,-b: " order by " the fields asked, then the id</summary>
    public static void Order<T>(SqlText sql, IReadOnlyList<ResourceField<T>> fields, QueryParams query, string id = "id")
        where T : class
    {
        var keys = new List<string>();
        foreach (var sort in query.Values("sort"))
        {
            foreach (var part in sort.Split(','))
            {
                var name = part.Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                var descending = name.StartsWith('-');
                name = name.TrimStart('-');
                var field = fields.FirstOrDefault(f => f.Name == name)
                    ?? throw Problem.BadRequest($"Ordenação inválida: '{sort}'.").ToException();
                keys.Add("t." + field.Column + (descending ? " desc" : ""));
            }
        }
        keys.Add("t." + fields.First(f => f.Name == id).Column);
        sql.Push(" order by " + string.Join(", ", keys));
    }

    public static string EscapeLike(string v) => v.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    private static ProblemException InvalidFilter(string key) => Problem.BadRequest($"Filtro inválido: '{key}'.").ToException();

    private static ProblemException BadValue(string key, string value) =>
        Problem.BadRequest($"Valor inválido no filtro '{key}': '{value}'.").ToException();

    private static void TextFilter(SqlText sql, string column, string op, List<string> values, string key)
    {
        var lower = "lower(" + column + ")";
        switch (op)
        {
            case "null":
                sql.Push($"{column} is null or {column} = ''");
                return;
            case "nnull":
                sql.Push($"{column} is not null and {column} <> ''");
                return;
            case "in":
                sql.Push(lower + " = any(").Value(values.Select(v => v.ToLowerInvariant()).ToArray()).Push(")");
                return;
            case "eq" or "ne" or "contains" or "ncontains" or "startswith" or "endswith":
                break;
            default:
                throw InvalidFilter(key);
        }
        if (values.Count == 0)
        {
            sql.Push("true");
            return;
        }
        var first = true;
        foreach (var value in values)
        {
            var v = value.ToLowerInvariant();
            var escaped = EscapeLike(v);
            sql.Push(first ? "(" : " and (");
            first = false;
            switch (op)
            {
                case "eq":
                    sql.Push(lower + " = ").Value(v);
                    break;
                case "ne":
                    sql.Push($"{column} is null or {lower} <> ").Value(v);
                    break;
                case "contains":
                    sql.Push(lower + " like ").Value("%" + escaped + "%").Push(" escape '!'");
                    break;
                case "ncontains":
                    sql.Push($"{column} is null or not ({lower} like ").Value("%" + escaped + "%").Push(" escape '!')");
                    break;
                case "startswith":
                    sql.Push(lower + " like ").Value(escaped + "%").Push(" escape '!'");
                    break;
                default:
                    sql.Push(lower + " like ").Value("%" + escaped).Push(" escape '!'");
                    break;
            }
            sql.Push(")");
        }
    }

    private static void ValueFilter<T>(SqlText sql, ResourceField<T> field, string column, string op, List<string> values, string key)
        where T : class
    {
        var ordered = field.Kind is not (FieldKind.Bool or FieldKind.Uuid);
        switch (op)
        {
            case "null":
                sql.Push(field.Nullable ? column + " is null" : "false");
                return;
            case "nnull":
                sql.Push(field.Nullable ? column + " is not null" : "true");
                return;
            case "in":
            {
                if (values.Count == 0)
                {
                    sql.Push("false");
                    return;
                }
                var parsed = values.Select(v => Parsed(field, v, key)).ToList();
                for (var i = 0; i < parsed.Count; i++)
                {
                    sql.Push((i == 0 ? "" : " or ") + column + " = ").Value(parsed[i]);
                }
                return;
            }
            case "eq" or "ne":
                break;
            case "gt" or "gte" or "lt" or "lte" when ordered:
                break;
            default:
                throw InvalidFilter(key);
        }
        if (values.Count == 0)
        {
            sql.Push("true");
            return;
        }
        var first = true;
        foreach (var text in values)
        {
            var value = Parsed(field, text, key);
            sql.Push(first ? "(" : " and (");
            first = false;
            sql.Push(op switch
            {
                "eq" => column + " = ",
                "ne" when field.Nullable => $"{column} is null or {column} <> ",
                "ne" => column + " <> ",
                "gt" => column + " > ",
                "gte" => column + " >= ",
                "lt" => column + " < ",
                _ => column + " <= ",
            }).Value(value).Push(")");
        }
    }

    private static object Parsed<T>(ResourceField<T> field, string text, string key) where T : class
    {
        object? value = null;
        switch (field.Kind)
        {
            case FieldKind.Bool:
                value = text.ToLowerInvariant() switch { "true" => true, "false" => false, _ => null };
                break;
            case FieldKind.Uuid:
                value = Guid.TryParse(text, out var id) ? id : null;
                break;
            case FieldKind.Integer:
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                {
                    value = field.Type == typeof(short) ? n is >= short.MinValue and <= short.MaxValue ? (short)n : null
                        : field.Type == typeof(int) ? n is >= int.MinValue and <= int.MaxValue ? (int)n : null
                        : n;
                }
                break;
            case FieldKind.Decimal:
                value = JsonConventions.ParseDecimal(text);
                break;
            case FieldKind.Date:
                value = DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
                break;
            case FieldKind.Instant:
                value = text.EndsWith('Z') ? JsonConventions.ParseInstant(text) : null;
                break;
        }
        return value ?? throw BadValue(key, text);
    }
}
