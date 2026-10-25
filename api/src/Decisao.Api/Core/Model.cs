using System.ComponentModel.DataAnnotations.Schema;

namespace Decisao.Api.Core;

public static class Clock
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    // Microseconds, as the database keeps them, so a value answered before and after a read is the same
    public static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % 10, TimeSpan.Zero);
    }

    public static DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).DateTime);
}

public static class Ids
{
    private static readonly Lock Gate = new();
    private static Guid last;

    // Monotonic in the process, as children are ordered by id (the @OrderBy("id") of the
    // Java API): within a millisecond Guid.CreateVersion7 is random, so the next one is the
    // last plus one in the random bits
    public static Guid New()
    {
        lock (Gate)
        {
            var id = Guid.CreateVersion7();
            if (id.CompareTo(last) <= 0)
            {
                var bytes = last.ToByteArray(bigEndian: true);
                // Bytes 9 to 15 are random; byte 8 keeps the variant
                for (var i = 15; i > 8 && ++bytes[i] == 0; i--)
                {
                }
                id = new Guid(bytes, bigEndian: true);
            }
            last = id;
            return id;
        }
    }

    // RFC 9562 version 7 and variant 10, as the Java API requires of the ids it is given
    public static bool IsV7(Guid id)
    {
        var text = id.ToString("N");
        return text[12] == '7' && "89ab".Contains(text[16]);
    }
}

/// <summary>A row of a company: tenant_id is the company, filtered by AppDb</summary>
public interface ITenantEntity
{
    string TenantId { get; set; }
}

/// <summary>Audit columns of every model (CustomBaseModel): not answered and not in the history</summary>
public interface IStamped
{
    DateTimeOffset? CreatedAt { get; set; }
    Guid? CreatedBy { get; set; }
    DateTimeOffset? UpdatedAt { get; set; }
    Guid? UpdatedBy { get; set; }
}

/// <summary>Kept in the history (Envers): /revisions, /trash and /restore</summary>
public interface IAudited;

/// <summary>Called before a record is answered, e.g. to make the URLs of its images</summary>
public interface IPresentable
{
    void Prepare();
}

public abstract class Model : IStamped, IAudited
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public Guid Id { get; set; }

    [Hidden, NotAudited]
    public DateTimeOffset? CreatedAt { get; set; }

    [Hidden, NotAudited]
    public Guid? CreatedBy { get; set; }

    [Hidden, NotAudited]
    public DateTimeOffset? UpdatedAt { get; set; }

    [Hidden, NotAudited]
    public Guid? UpdatedBy { get; set; }
}

public abstract class TenantModel : Model, ITenantEntity
{
    [Hidden, NotAudited]
    public string TenantId { get; set; } = "";
}

/// <summary>A row of a collection of a record (the items of an order): audited with its record</summary>
public abstract class ChildModel : IStamped, ITenantEntity
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public Guid Id { get; set; }

    [Hidden, NotAudited]
    public string TenantId { get; set; } = "";

    [Hidden, NotAudited]
    public DateTimeOffset? CreatedAt { get; set; }

    [Hidden, NotAudited]
    public Guid? CreatedBy { get; set; }

    [Hidden, NotAudited]
    public DateTimeOffset? UpdatedAt { get; set; }

    [Hidden, NotAudited]
    public Guid? UpdatedBy { get; set; }
}

/// <summary>Records in a tree by a parentId (categories)</summary>
public sealed record Node<T>(T Data, List<Node<T>> Children);

public static class Tree
{
    // Keeps the order of the records among siblings; an unknown parent makes a root
    public static List<Node<T>> Of<T>(IEnumerable<T> records, Func<T, Guid> id, Func<T, Guid?> parentId)
    {
        var nodes = new Dictionary<Guid, Node<T>>();
        var order = new List<Node<T>>();
        foreach (var each in records)
        {
            var node = new Node<T>(each, []);
            nodes[id(each)] = node;
            order.Add(node);
        }
        var roots = new List<Node<T>>();
        foreach (var node in order)
        {
            var parent = parentId(node.Data);
            if (parent is { } p && nodes.TryGetValue(p, out var found))
            {
                found.Children.Add(node);
            }
            else
            {
                roots.Add(node);
            }
        }
        return roots;
    }

    /// <summary>
    /// Refuses a parent that is the record itself or one of its descendants, and a record
    /// deeper than maxDepth levels (1 = a root). parentOf answers the parent of an id.
    /// </summary>
    public static async Task CheckNoCycle(Guid id, Guid? parentId, Func<Guid, Task<Guid?>> parentOf, int maxDepth)
    {
        var depth = 1;
        for (var each = parentId; each is { } current; each = await parentOf(current))
        {
            if (current == id)
            {
                throw Problem.Validation("parentId", "A categoria não pode ficar abaixo dela mesma.");
            }
            if (++depth > maxDepth)
            {
                throw Problem.Validation("parentId", $"Máximo de {maxDepth} níveis.");
            }
        }
    }
}

/// <summary>A value kept as jsonb</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class JsonbAttribute : Attribute;

[AttributeUsage(AttributeTargets.Property)]
public sealed class TransientAttribute : NotMappedAttribute;
