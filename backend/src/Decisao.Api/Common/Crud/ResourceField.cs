using System.Linq.Expressions;
using System.Reflection;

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
public sealed class ResourceField<TEntity>
{
    private static readonly NullabilityInfoContext Nullability = new();

    public string Name { get; }
    public FieldKind Kind { get; }
    public LambdaExpression Selector { get; }
    public bool Nullable { get; }

    /// <summary>The permission the field needs to filter or sort on (a cost); without it, the field is not there</summary>
    public string? Guard { get; private set; }

    public ResourceField<TEntity> Needs(string permission)
    {
        Guard = permission;
        return this;
    }

    private ResourceField(string name, FieldKind kind, LambdaExpression selector, bool nullable)
    {
        Name = name;
        Kind = kind;
        Selector = selector;
        Nullable = nullable;
    }

    public static ResourceField<TEntity> Of<TProperty>(string name, Expression<Func<TEntity, TProperty>> selector)
    {
        var type = typeof(TProperty);
        var underlying = System.Nullable.GetUnderlyingType(type);
        var nullable = underlying is not null;
        if (type == typeof(string) && selector.Body is MemberExpression { Member: PropertyInfo property })
        {
            nullable = Nullability.Create(property).ReadState == NullabilityState.Nullable;
        }
        var t = underlying ?? type;
        var kind = t == typeof(string) ? FieldKind.Text
            : t == typeof(Guid) ? FieldKind.Uuid
            : t == typeof(short) || t == typeof(int) || t == typeof(long) ? FieldKind.Integer
            : t == typeof(decimal) ? FieldKind.Decimal
            : t == typeof(bool) ? FieldKind.Bool
            : t == typeof(DateOnly) ? FieldKind.Date
            : t == typeof(DateTime) ? FieldKind.Instant
            : throw new ArgumentException($"{name}: a field of type {t.Name} is not filtered");
        return new ResourceField<TEntity>(name, kind, selector, nullable);
    }
}
