using System.Linq.Expressions;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Common.Crud;

public enum FieldKind
{
    Text,
    Uuid,
    Integer,
    Decimal,
    Bool,
    Date,
    Instant,
}

/// <summary>
/// A field of a resource that lists filter (?name:op=value) and sort (?sort=-name) on: its
/// name in the API, its kind (from the type of the property) and the property of the entity
/// </summary>
public sealed class ResourceField<TEntity> where TEntity : class
{
    public string Name { get; }
    public FieldKind Kind { get; }

    /// <summary>The column of the property, in the table of the entity</summary>
    public string Column { get; }

    /// <summary>The type of the property (an int, a long... for the integers)</summary>
    public Type Type { get; }

    public bool Nullable { get; }

    /// <summary>The permission the field needs to filter or sort on (a cost); without it, the field is not there</summary>
    public string? Guard { get; private set; }

    public ResourceField<TEntity> Needs(string permission)
    {
        Guard = permission;
        return this;
    }

    private ResourceField(string name, FieldKind kind, string column, Type type, bool nullable)
    {
        Name = name;
        Kind = kind;
        Column = column;
        Type = type;
        Nullable = nullable;
    }

    public static ResourceField<TEntity> Of<TProperty>(string name, Expression<Func<TEntity, TProperty>> selector)
    {
        var type = typeof(TProperty);
        var underlying = System.Nullable.GetUnderlyingType(type);
        var member = selector.Body is MemberExpression { Member: var property } ? property.Name
            : throw new ArgumentException($"{name}: the field is a property of the entity");
        var map = Table<TEntity>.Map;
        var nullable = underlying is not null || type == typeof(string) && map.Nullable.Contains(member);
        var t = underlying ?? type;
        var kind = t == typeof(string) ? FieldKind.Text
            : t == typeof(Guid) ? FieldKind.Uuid
            : t == typeof(short) || t == typeof(int) || t == typeof(long) ? FieldKind.Integer
            : t == typeof(decimal) ? FieldKind.Decimal
            : t == typeof(bool) ? FieldKind.Bool
            : t == typeof(DateOnly) ? FieldKind.Date
            : t == typeof(DateTime) ? FieldKind.Instant
            : throw new ArgumentException($"{name}: a field of type {t.Name} is not filtered");
        return new ResourceField<TEntity>(name, kind, map.Column(member), t, nullable);
    }
}
