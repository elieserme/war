using System.Data.Common;
using Npgsql;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// The map of an entity onto its table, written by the tests from the model of the database
/// (Tables.g.cs): its columns in the order <see cref="Read"/> reads them (the key first), the
/// statements of its writes with positional parameters, and their binders. No reflection: it
/// works the same under Native AOT.
/// </summary>
public abstract class Table<T> where T : class
{
    /// <summary>The map of the entity</summary>
    public static readonly Table<T> Map = (Table<T>)Tables.Find(typeof(T));

    public abstract string Name { get; }

    /// <summary>A company table: tenant_id leads its key</summary>
    public abstract bool HasTenant { get; }

    /// <summary>The columns, in the order of <see cref="Read"/></summary>
    public abstract string Columns { get; }

    /// <summary>The column of each property</summary>
    public abstract IReadOnlyDictionary<string, string> Members { get; }

    /// <summary>The properties whose column takes null</summary>
    public abstract IReadOnlySet<string> Nullable { get; }

    /// <summary>insert of every column but the generated ones ($1... in the order of <see cref="BindInsert"/>)</summary>
    public abstract string Insert { get; }

    /// <summary>update of every column but the key and created_*, by the key (<see cref="BindUpdate"/>)</summary>
    public abstract string Update { get; }

    /// <summary>delete by the key (<see cref="BindKey"/>)</summary>
    public abstract string Delete { get; }

    /// <summary>The row whose columns start at <paramref name="start"/></summary>
    public abstract T Read(DbDataReader reader, int start);

    public abstract void BindInsert(NpgsqlParameterCollection parameters, T entity);

    public abstract void BindUpdate(NpgsqlParameterCollection parameters, T entity);

    public abstract void BindKey(NpgsqlParameterCollection parameters, T entity);

    /// <summary>A copy of the row (its columns; the lists copied too), to tell later what changed</summary>
    public abstract T Copy(T entity);

    /// <summary>Whether the two rows have the same values, but for the stamps (nothing to update)</summary>
    public abstract bool Same(T a, T b);

    protected static bool Same<TItem>(IEnumerable<TItem>? a, IEnumerable<TItem>? b) =>
        a is null || b is null ? a is null && b is null : a.SequenceEqual(b);

    /// <summary>The columns the database made on the insert (identities), from its returning</summary>
    public virtual void Generated(DbDataReader reader, T entity)
    {
    }

    public bool HasGenerated => Insert.Contains(" returning ", StringComparison.Ordinal);

    /// <summary>The columns with the alias of the table (t.id, t.name...)</summary>
    public string Select(string alias) => selects.GetOrAdd(alias, a => string.Join(", ", Columns.Split(", ").Select(c => a + "." + c)));

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> selects = new();

    /// <summary>How many columns Select reads (where the columns of the next table start)</summary>
    public int Width => width ??= Columns.Split(", ").Length;

    private int? width;

    /// <summary>The column of a property</summary>
    public string Column(string member) =>
        Members.TryGetValue(member, out var column) ? column : throw new ArgumentException($"{typeof(T).Name}.{member}: not a column");
}
