using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
/// The filters, the search and the order of a list (docs/02-api.md §8.1) over an IQueryable:
/// field[:op]=value with eq ne contains ncontains startswith endswith in null nnull gt gte lt
/// lte, the text ones without case; q over the searched fields, without accents; sort=a,-b
/// then the id
/// </summary>
public static class ListQuery
{
    private static readonly string[] Reserved = ["page", "size", "sort", "q", "format"];

    private static readonly MethodInfo Like = typeof(DbFunctionsExtensions).GetMethod(nameof(DbFunctionsExtensions.Like),
        [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)])!;

    private static readonly MethodInfo ToLower = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;

    private static readonly MethodInfo SearchText = typeof(AppDbContext).GetMethod(nameof(AppDbContext.SearchText))!;

    public static IQueryable<T> Filter<T>(IQueryable<T> query, IReadOnlyList<ResourceField<T>> fields, QueryParams query_,
        IReadOnlyCollection<string> extra, IReadOnlyList<string> search)
    {
        var parameter = Expression.Parameter(typeof(T), "e");
        var groups = new List<(string Key, List<string> Values)>();
        foreach (var (key, value) in query_.Pairs)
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
            var body = Body(field, parameter);
            var condition = field.Kind == FieldKind.Text
                ? TextFilter(body, op, values, key)
                : ValueFilter(field, body, op, values, key);
            query = query.Where(Expression.Lambda<Func<T, bool>>(condition, parameter));
        }
        var text = query_.Get("q")?.Trim();
        if (!string.IsNullOrEmpty(text) && search.Count > 0)
        {
            var pattern = Value("%" + EscapeLike(text) + "%");
            Expression? any = null;
            foreach (var name in search)
            {
                var body = Body(fields.First(f => f.Name == name), parameter);
                var like = Expression.Call(Like, Expression.Constant(EF.Functions),
                    Expression.Call(SearchText, body), Expression.Call(SearchText, pattern), Expression.Constant("!"));
                any = any is null ? like : Expression.OrElse(any, like);
            }
            query = query.Where(Expression.Lambda<Func<T, bool>>(any!, parameter));
        }
        return query;
    }

    /// <summary>sort=a,-b: the fields asked, then the id</summary>
    public static IQueryable<T> Order<T>(IQueryable<T> query, IReadOnlyList<ResourceField<T>> fields, QueryParams query_,
        string id = "id")
    {
        var parameter = Expression.Parameter(typeof(T), "e");
        var first = true;
        var keys = new List<(ResourceField<T> Field, bool Descending)>();
        foreach (var sort in query_.Values("sort"))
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
                keys.Add((field, descending));
            }
        }
        keys.Add((fields.First(f => f.Name == id), false));
        foreach (var (field, descending) in keys)
        {
            var body = Body(field, parameter);
            var method = (first ? "OrderBy" : "ThenBy") + (descending ? "Descending" : "");
            query = query.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), method, [typeof(T), body.Type],
                query.Expression, Expression.Quote(Expression.Lambda(body, parameter))));
            first = false;
        }
        return query;
    }

    public static string EscapeLike(string v) => v.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    private static ProblemException InvalidFilter(string key) => Problem.BadRequest($"Filtro inválido: '{key}'.").ToException();

    private static ProblemException BadValue(string key, string value) =>
        Problem.BadRequest($"Valor inválido no filtro '{key}': '{value}'.").ToException();

    private static Expression Body<T>(ResourceField<T> field, ParameterExpression parameter) =>
        new Rebind(field.Selector.Parameters[0], parameter).Visit(field.Selector.Body);

    /// <summary>A value as a parameter of the statement (not a literal)</summary>
    private static Expression Value<TValue>(TValue value) =>
        Expression.Property(Expression.Constant(new Box<TValue>(value)), nameof(Box<TValue>.Value));

    private static Expression TextFilter(Expression column, string op, List<string> values, string key)
    {
        var isNull = Expression.Equal(column, Expression.Constant(null, typeof(string)));
        var lower = Expression.Call(column, ToLower);
        switch (op)
        {
            case "null":
                return Expression.OrElse(isNull, Expression.Equal(column, Expression.Constant("")));
            case "nnull":
                return Expression.AndAlso(Expression.Not(isNull), Expression.NotEqual(column, Expression.Constant("")));
            case "in":
            {
                var list = values.Select(v => v.ToLowerInvariant()).ToList();
                return Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)], Value(list), lower);
            }
            case "eq" or "ne" or "contains" or "ncontains" or "startswith" or "endswith":
                break;
            default:
                throw InvalidFilter(key);
        }
        Expression? all = null;
        foreach (var value in values)
        {
            var v = value.ToLowerInvariant();
            var escaped = EscapeLike(v);
            Expression LikeOf(string pattern) =>
                Expression.Call(Like, Expression.Constant(EF.Functions), lower, Value(pattern), Expression.Constant("!"));
            Expression condition = op switch
            {
                "eq" => Expression.Equal(lower, Value(v)),
                "ne" => Expression.OrElse(isNull, Expression.NotEqual(lower, Value(v))),
                "contains" => LikeOf("%" + escaped + "%"),
                "ncontains" => Expression.OrElse(isNull, Expression.Not(LikeOf("%" + escaped + "%"))),
                "startswith" => LikeOf(escaped + "%"),
                _ => LikeOf("%" + escaped),
            };
            all = all is null ? condition : Expression.AndAlso(all, condition);
        }
        return all ?? Expression.Constant(true);
    }

    private static Expression ValueFilter<T>(ResourceField<T> field, Expression column, string op, List<string> values, string key)
    {
        var ordered = field.Kind is not (FieldKind.Bool or FieldKind.Uuid);
        switch (op)
        {
            case "null":
                return field.Nullable ? Expression.Equal(column, Expression.Constant(null, column.Type)) : Expression.Constant(false);
            case "nnull":
                return field.Nullable ? Expression.NotEqual(column, Expression.Constant(null, column.Type)) : Expression.Constant(true);
            case "in":
            {
                Expression? any = null;
                foreach (var v in values)
                {
                    var eq = Expression.Equal(column, Parsed(field, column.Type, v, key));
                    any = any is null ? eq : Expression.OrElse(any, eq);
                }
                return any ?? Expression.Constant(false);
            }
            case "eq" or "ne":
                break;
            case "gt" or "gte" or "lt" or "lte" when ordered:
                break;
            default:
                throw InvalidFilter(key);
        }
        Expression? all = null;
        foreach (var text in values)
        {
            var value = Parsed(field, column.Type, text, key);
            Expression condition = op switch
            {
                "eq" => Expression.Equal(column, value),
                "ne" when field.Nullable => Expression.OrElse(Expression.Equal(column, Expression.Constant(null, column.Type)),
                    Expression.NotEqual(column, value)),
                "ne" => Expression.NotEqual(column, value),
                "gt" => Expression.GreaterThan(column, value),
                "gte" => Expression.GreaterThanOrEqual(column, value),
                "lt" => Expression.LessThan(column, value),
                _ => Expression.LessThanOrEqual(column, value),
            };
            all = all is null ? condition : Expression.AndAlso(all, condition);
        }
        return all ?? Expression.Constant(true);
    }

    private static Expression Parsed<T>(ResourceField<T> field, Type type, string text, string key)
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
                    var target = Nullable.GetUnderlyingType(type) ?? type;
                    try
                    {
                        value = Convert.ChangeType(n, target, CultureInfo.InvariantCulture);
                    }
                    catch (OverflowException)
                    {
                    }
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
        if (value is null)
        {
            throw BadValue(key, text);
        }
        var box = Activator.CreateInstance(typeof(Box<>).MakeGenericType(value.GetType()), value)!;
        Expression parameter = Expression.Property(Expression.Constant(box), "Value");
        return parameter.Type == type ? parameter : Expression.Convert(parameter, type);
    }

    private sealed class Rebind(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}

/// <summary>A value EF reads as a parameter</summary>
public sealed class Box<T>(T value)
{
    public T Value { get; } = value;
}
