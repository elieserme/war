using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Primitives;

namespace Decisao.Api.Core;

/// <summary>
/// The generic filters of the lists (CustomBaseResource):
/// - ?name=RED (equals) or ?name:op=value, op one of eq, ne, contains, ncontains,
///   startswith, endswith, in (repeat the parameter per value), null and nnull (both ignore
///   the value and treat "" as null). Text comparisons ignore case.
/// - Boolean, UUID, number and date fields take eq, ne, in, null and nnull, and numbers
///   and dates also gt, gte, lt and lte (?salePrice:gte=10).
/// - ?q=text searches the given fields, ignoring case; ?sort=name,-rgb orders.
/// </summary>
public static class Filters
{
    public static readonly HashSet<string> Reserved = ["page", "size", "sort", "q"];

    // Not '\\': some databases read a backslash inside a string literal as an escape
    public const string Escape = "!";

    private static readonly MethodInfo Like = typeof(DbFunctionsExtensions).GetMethod(nameof(DbFunctionsExtensions.Like),
        [typeof(DbFunctions), typeof(string), typeof(string), typeof(string)])!;

    private static readonly MethodInfo ToLower = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;

    public static string EscapeLike(string value) => value.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");

    /// <summary>The properties a filter or sort may name: the mapped fields, by their JSON name</summary>
    public static PropertyInfo? Field<T>(AppDb db, string name)
    {
        var entity = db.Model.FindEntityType(typeof(T));
        if (entity is null || name.Length == 0)
        {
            return null;
        }
        var property = entity.GetProperties().FirstOrDefault(p => p.PropertyInfo is not null
            && p.Name != nameof(ITenantEntity.TenantId)
            && string.Equals(char.ToLowerInvariant(p.Name[0]) + p.Name[1..], name, StringComparison.Ordinal));
        return property?.PropertyInfo;
    }

    public static IQueryable<T> Apply<T>(IQueryable<T> query, AppDb db, IQueryCollection parameters,
        ISet<string> extra, IReadOnlyList<string> searchFields)
    {
        var item = Expression.Parameter(typeof(T), "e");
        foreach (var (key, values) in parameters)
        {
            if (Reserved.Contains(key) || extra.Contains(key))
            {
                continue;
            }
            var parts = key.Split(':', 2);
            var op = parts.Length == 2 ? parts[1] : "eq";
            var field = Field<T>(db, parts[0]);
            if (field is null || IsCollection(field.PropertyType))
            {
                throw Invalid(key);
            }
            var path = Expression.Property(item, field);
            var predicates = field.PropertyType == typeof(string)
                ? Text(path, op, values, key)
                : Value(path, field.PropertyType, op, values, key);
            foreach (var predicate in predicates)
            {
                query = query.Where(Expression.Lambda<Func<T, bool>>(predicate, item));
            }
        }
        var q = parameters["q"].ToString();
        if (!string.IsNullOrWhiteSpace(q) && searchFields.Count > 0)
        {
            var pattern = "%" + EscapeLike(q.Trim().ToLowerInvariant()) + "%";
            Expression? any = null;
            foreach (var name in searchFields)
            {
                var path = Expression.Property(item, typeof(T).GetProperty(name, BindingFlags.Public | BindingFlags.Instance
                    | BindingFlags.IgnoreCase)!);
                var like = LikeOf(path, pattern);
                any = any is null ? like : Expression.OrElse(any, like);
            }
            query = query.Where(Expression.Lambda<Func<T, bool>>(any!, item));
        }
        return query;
    }

    // ?sort=name,-rgb or ?sort=name&sort=-rgb, then the id so pages never repeat a row
    public static IQueryable<T> Sort<T>(IQueryable<T> query, AppDb db, StringValues sort) where T : class
    {
        IOrderedQueryable<T>? ordered = null;
        var item = Expression.Parameter(typeof(T), "e");
        foreach (var param in sort)
        {
            foreach (var part in (param ?? "").Split(','))
            {
                var name = part.Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                var descending = name.StartsWith('-');
                if (descending)
                {
                    name = name[1..];
                }
                var field = Field<T>(db, name);
                if (field is null || IsCollection(field.PropertyType))
                {
                    throw Problem.BadRequest($"Ordenação inválida: '{param}'.");
                }
                ordered = Order(ordered ?? (IQueryable<T>)query, item, field, descending, ordered is not null);
            }
        }
        var id = typeof(T).GetProperty("Id");
        return id is null ? ordered ?? query : Order(ordered ?? query, item, id, false, ordered is not null);
    }

    private static IOrderedQueryable<T> Order<T>(IQueryable<T> query, ParameterExpression item, PropertyInfo field,
        bool descending, bool then)
    {
        var lambda = Expression.Lambda(Expression.Property(item, field), item);
        var method = (then, descending) switch
        {
            (false, false) => nameof(Queryable.OrderBy),
            (false, true) => nameof(Queryable.OrderByDescending),
            (true, false) => nameof(Queryable.ThenBy),
            (true, true) => nameof(Queryable.ThenByDescending),
        };
        return (IOrderedQueryable<T>)query.Provider.CreateQuery<T>(Expression.Call(typeof(Queryable), method,
            [typeof(T), field.PropertyType], query.Expression, Expression.Quote(lambda)));
    }

    private static bool IsCollection(Type type) => type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static List<Expression> Text(MemberExpression path, string op, StringValues raw, string key)
    {
        var lower = Expression.Call(path, ToLower);
        var values = raw.Select(v => (v ?? "").ToLowerInvariant()).ToList();
        var isNull = Expression.Equal(path, Expression.Constant(null, typeof(string)));
        var empty = Expression.Equal(path, Expression.Constant(""));
        switch (op)
        {
            case "null":
                return [Expression.OrElse(isNull, empty)];
            case "nnull":
                return [Expression.AndAlso(Expression.Not(isNull), Expression.Not(empty))];
            case "in":
                return [Expression.Call(Param(values), typeof(List<string>).GetMethod(nameof(List<string>.Contains))!, lower)];
        }
        var predicates = new List<Expression>();
        foreach (var value in values)
        {
            var escaped = EscapeLike(value);
            predicates.Add(op switch
            {
                "eq" => Expression.Equal(lower, Param(value)),
                "ne" => Expression.OrElse(isNull, Expression.NotEqual(lower, Param(value))),
                "contains" => LikeOf(path, "%" + escaped + "%"),
                "ncontains" => Expression.OrElse(isNull, Expression.Not(LikeOf(path, "%" + escaped + "%"))),
                "startswith" => LikeOf(path, escaped + "%"),
                "endswith" => LikeOf(path, "%" + escaped),
                _ => throw Invalid(key),
            });
        }
        return predicates;
    }

    private static Expression LikeOf(MemberExpression path, string pattern) => Expression.Call(Like,
        Expression.Constant(EF.Functions), Expression.Call(path, ToLower), Param(pattern), Expression.Constant(Escape));

    // Booleans, UUIDs, numbers and dates: compared by value
    private static List<Expression> Value(MemberExpression path, Type type, string op, StringValues raw, string key)
    {
        var plain = Nullable.GetUnderlyingType(type) ?? type;
        var ordered = plain != typeof(bool) && plain != typeof(Guid);
        var nullable = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
        switch (op)
        {
            case "null":
                return [nullable ? Expression.Equal(path, Expression.Constant(null, type)) : Expression.Constant(false)];
            case "nnull":
                return [nullable ? Expression.NotEqual(path, Expression.Constant(null, type)) : Expression.Constant(true)];
            case "in":
                var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type))!;
                foreach (var value in raw)
                {
                    list.Add(Parse(plain, value ?? "", key));
                }
                return [Expression.Call(ParamOf(list, list.GetType()), list.GetType().GetMethod("Contains")!, path)];
        }
        var predicates = new List<Expression>();
        foreach (var text in raw)
        {
            var value = Expression.Convert(ParamOf(Parse(plain, text ?? "", key), plain), type);
            predicates.Add(op switch
            {
                "eq" => Expression.Equal(path, value),
                "ne" => nullable
                    ? Expression.OrElse(Expression.Equal(path, Expression.Constant(null, type)), Expression.NotEqual(path, value))
                    : Expression.NotEqual(path, value),
                "gt" when ordered => Expression.GreaterThan(path, value),
                "gte" when ordered => Expression.GreaterThanOrEqual(path, value),
                "lt" when ordered => Expression.LessThan(path, value),
                "lte" when ordered => Expression.LessThanOrEqual(path, value),
                _ => throw Invalid(key),
            });
        }
        return predicates;
    }

    private static object Parse(Type type, string value, string key)
    {
        object? parsed = null;
        var invariant = CultureInfo.InvariantCulture;
        if (type == typeof(bool))
        {
            parsed = value.Equals("true", StringComparison.OrdinalIgnoreCase) ? true
                : value.Equals("false", StringComparison.OrdinalIgnoreCase) ? false : null;
        }
        else if (type == typeof(Guid))
        {
            parsed = Guid.TryParse(value, out var id) ? id : null;
        }
        else if (type == typeof(int))
        {
            parsed = int.TryParse(value, NumberStyles.Integer, invariant, out var number) ? number : null;
        }
        else if (type == typeof(short))
        {
            parsed = short.TryParse(value, NumberStyles.Integer, invariant, out var number) ? number : null;
        }
        else if (type == typeof(long))
        {
            parsed = long.TryParse(value, NumberStyles.Integer, invariant, out var number) ? number : null;
        }
        else if (type == typeof(decimal))
        {
            parsed = decimal.TryParse(value, NumberStyles.Float, invariant, out var number) ? number : null;
        }
        else if (type == typeof(DateOnly))
        {
            parsed = DateOnly.TryParseExact(value, "yyyy-MM-dd", invariant, DateTimeStyles.None, out var date) ? date : null;
        }
        else if (type == typeof(DateTimeOffset))
        {
            parsed = value.EndsWith('Z') && DateTimeOffset.TryParse(value, invariant, DateTimeStyles.AssumeUniversal, out var instant)
                ? instant.ToUniversalTime() : null;
        }
        else
        {
            throw Invalid(key);
        }
        return parsed ?? throw Problem.BadRequest($"Valor inválido no filtro '{key}': '{value}'.");
    }

    private static Problem Invalid(string key) => Problem.BadRequest($"Filtro inválido: '{key}'.");

    // A closure, so EF sends the value as a parameter and reuses the plan
    private static Expression Param<TValue>(TValue value) => Expression.Property(Expression.Constant(new Box<TValue>(value)), "Value");

    private static Expression ParamOf(object value, Type type) =>
        Expression.Property(Expression.Constant(Activator.CreateInstance(typeof(Box<>).MakeGenericType(type), value)), "Value");

    private sealed class Box<TValue>(TValue value)
    {
        public TValue Value { get; } = value;
    }
}
