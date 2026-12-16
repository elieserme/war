using System.Data.Common;
using System.Text;
using Decisao.Api.Common;
using Decisao.Api.Common.Settings;
using Decisao.Api.Domain.Common;
using Npgsql;

namespace Decisao.Api.Infrastructure.Persistence;

/// <summary>
/// A statement and its arguments, as positional parameters ($1...): the values interpolated
/// in a <see cref="FormattableString"/> become parameters, never text of the SQL; a
/// <see cref="Raw"/> value is SQL (a column, a fragment made by the API).
/// </summary>
public sealed class SqlText
{
    private readonly StringBuilder text = new();

    public List<object?> Args { get; } = [];

    public SqlText()
    {
    }

    public SqlText(string sql) => text.Append(sql);

    public SqlText(FormattableString sql) => Append(sql);

    public override string ToString() => text.ToString();

    public int Length => text.Length;

    /// <summary>SQL written by the API (no value of the request)</summary>
    public SqlText Push(string sql)
    {
        text.Append(sql);
        return this;
    }

    /// <summary>The placeholder of a value, added with it</summary>
    public SqlText Value(object? value)
    {
        Args.Add(value);
        text.Append('$').Append(Args.Count);
        return this;
    }

    /// <summary>The placeholder of a value, added (to be pushed, once or more)</summary>
    public string Param(object? value)
    {
        Args.Add(value);
        return "$" + Args.Count;
    }

    /// <summary>The SQL with its interpolated values as parameters</summary>
    public SqlText Append(FormattableString sql)
    {
        var format = sql.Format;
        var args = sql.GetArguments();
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c == '{')
            {
                if (i + 1 < format.Length && format[i + 1] == '{')
                {
                    text.Append('{');
                    i++;
                    continue;
                }
                var end = format.IndexOf('}', i);
                var spec = format.AsSpan(i + 1, end - i - 1);
                var cut = spec.IndexOfAny(',', ':');
                var index = int.Parse(cut < 0 ? spec : spec[..cut]);
                if (args[index] is Raw raw)
                {
                    text.Append(raw.Sql);
                }
                else
                {
                    Value(args[index]);
                }
                i = end;
                continue;
            }
            if (c == '}' && i + 1 < format.Length && format[i + 1] == '}')
            {
                i++;
            }
            text.Append(c);
        }
        return this;
    }

    /// <summary>Runs the action on the text (to chain a helper)</summary>
    public SqlText Also(Action<SqlText> action)
    {
        action(this);
        return this;
    }

    /// <summary>" and " + the condition (when there is one already)</summary>
    public SqlText And(FormattableString condition)
    {
        text.Append(" and ");
        return Append(condition);
    }
}

/// <summary>SQL in an interpolated statement (a column, a fragment made by the API)</summary>
public readonly record struct Raw(string Sql);

/// <summary>
/// The SQL of a scope (a request, a job): its connection, taken from the pool only while a
/// statement, a transaction or an Open needs it, and its transaction (the write). A read of a company table through the maps
/// (<see cref="List{T}"/>, <see cref="First{T}"/>...) is always of the company of the request,
/// and the writes set the company and the stamps of the rows. Every statement goes through the guard of TENANT_SQL_CHECK and marks the synced tables
/// it writes.
/// </summary>
public sealed class Sql(TenantContext tenant, AppSettings settings, NpgsqlDataSource source) : IAsyncDisposable, IDisposable
{
    private NpgsqlConnection? connection;
    private int holds;

    public string TenantId => tenant.TenantId;

    public TenantContext Tenant => tenant;

    /// <summary>The transaction of the scope (of the write), if one is open</summary>
    public NpgsqlTransaction? Transaction { get; private set; }

    /// <summary>
    /// The connection of the scope, open while something holds it: a statement, a transaction,
    /// an <see cref="Open"/> (a job that keeps its session). Out of those it goes back to the pool.
    /// </summary>
    private async ValueTask<Hold> Use(CancellationToken ct)
    {
        connection ??= source.CreateConnection();
        if (holds == 0 && connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
        }
        holds++;
        return new Hold(this, connection);
    }

    private async ValueTask Done()
    {
        if (--holds == 0 && connection is not null)
        {
            await connection.CloseAsync();
        }
    }

    /// <summary>The connection held until the hold is disposed</summary>
    public readonly struct Hold(Sql sql, NpgsqlConnection connection) : IAsyncDisposable
    {
        public NpgsqlConnection Connection => connection;

        public ValueTask DisposeAsync() => sql.Done();
    }

    /// <summary>Keeps the connection (and its session) until <see cref="Close"/></summary>
    public async Task Open(CancellationToken ct = default) => await Use(ct);

    public ValueTask Close() => Done();

    /// <summary>The connection, held until the hold is disposed (a command of its own: a batch, a copy)</summary>
    public ValueTask<Hold> Connection(CancellationToken ct = default) => Use(ct);

    /// <summary>A transaction of the scope; the statements of the scope run in it until it ends</summary>
    public async Task<SqlTransaction> Begin(System.Data.IsolationLevel level = System.Data.IsolationLevel.ReadCommitted,
        CancellationToken ct = default)
    {
        if (Transaction is not null)
        {
            throw new InvalidOperationException("a transaction is already open");
        }
        var hold = await Use(ct);
        try
        {
            Transaction = await hold.Connection.BeginTransactionAsync(level, ct);
        }
        catch
        {
            await hold.DisposeAsync();
            throw;
        }
        return new SqlTransaction(this, Transaction);
    }

    internal async ValueTask Ended(NpgsqlTransaction tx)
    {
        if (Transaction == tx)
        {
            Transaction = null;
            await tx.DisposeAsync();
            await Done();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Transaction is { } tx)
        {
            Transaction = null;
            await tx.DisposeAsync();
        }
        holds = 0;
        if (connection is not null)
        {
            await connection.DisposeAsync();
            connection = null;
        }
    }

    /// <summary>For a scope disposed synchronously (the DI of a scope without async)</summary>
    public void Dispose()
    {
        Transaction?.Dispose();
        Transaction = null;
        holds = 0;
        connection?.Dispose();
        connection = null;
    }

    private static NpgsqlCommand Command(Hold hold, string text, IReadOnlyList<object?> args, NpgsqlTransaction? tx)
    {
        var command = new NpgsqlCommand(text, hold.Connection, tx);
        foreach (var arg in args)
        {
            command.Parameters.Add(Parameter(arg));
        }
        return command;
    }

    private static NpgsqlParameter Parameter(object? value) => new() { Value = value ?? DBNull.Value };

    private void Check(string text)
    {
        if (settings.TenantSqlCheck)
        {
            TenantSqlGuard.Verify(text);
        }
        if (tenant.HasTenant && Transaction is not null)
        {
            Sync.SyncedTables.Note(text, tenant.Touched);
        }
    }

    /// <summary>The rows of a statement, each read by <paramref name="read"/></summary>
    public async Task<List<TRow>> Rows<TRow>(SqlText sql, Func<DbDataReader, TRow> read, CancellationToken ct = default)
    {
        Check(sql.ToString());
        await using var hold = await Use(ct);
        await using var command = Command(hold, sql.ToString(), sql.Args, Transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<TRow>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(read(reader));
        }
        return rows;
    }

    public Task<List<TRow>> Rows<TRow>(FormattableString sql, Func<DbDataReader, TRow> read, CancellationToken ct = default) =>
        Rows(new SqlText(sql), read, ct);

    /// <summary>The first column of the first row; default without a row or with null</summary>
    public async Task<TValue?> Scalar<TValue>(SqlText sql, CancellationToken ct = default)
    {
        Check(sql.ToString());
        await using var hold = await Use(ct);
        await using var command = Command(hold, sql.ToString(), sql.Args, Transaction);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) && !reader.IsDBNull(0) ? reader.GetFieldValue<TValue>(0) : default;
    }

    public Task<TValue?> Scalar<TValue>(FormattableString sql, CancellationToken ct = default) => Scalar<TValue>(new SqlText(sql), ct);

    /// <summary>A statement that answers no rows; the number of rows it changed</summary>
    public async Task<int> Execute(SqlText sql, CancellationToken ct = default)
    {
        Check(sql.ToString());
        await using var hold = await Use(ct);
        await using var command = Command(hold, sql.ToString(), sql.Args, Transaction);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public Task<int> Execute(FormattableString sql, CancellationToken ct = default) => Execute(new SqlText(sql), ct);

    /// <summary>
    /// select of the columns of the table (alias t), of the company of the request for a company
    /// table, where the condition (if any) holds
    /// </summary>
    public SqlText From<T>(FormattableString? where = null) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select " + map.Select("t") + " from " + map.Name + " t where ");
        Scope(sql, map);
        if (where is not null)
        {
            sql.Push(" and (").Append(where).Push(")");
        }
        return sql;
    }

    /// <summary>
    /// select of the columns of a company table (alias t) of the company given, not the one of
    /// the request (the jobs, the notes of the platform)
    /// </summary>
    public SqlText Of<T>(string tenant, FormattableString? where = null) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select " + map.Select("t") + " from " + map.Name + " t where t.tenant_id = ").Value(tenant);
        if (where is not null)
        {
            sql.Push(" and (").Append(where).Push(")");
        }
        return sql;
    }

    /// <summary>The first row of the company given, in the order</summary>
    public async Task<T?> FirstOf<T>(string tenant, FormattableString where, string? order = null, CancellationToken ct = default)
        where T : class
    {
        var sql = Of<T>(tenant, where);
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        sql.Push(" limit 1");
        return (await List<T>(sql, ct)) is [var first] ? first : null;
    }

    /// <summary>The rows of the company given, in the order</summary>
    public Task<List<T>> ListOf<T>(string tenant, FormattableString? where = null, string? order = null, CancellationToken ct = default)
        where T : class
    {
        var sql = Of<T>(tenant, where);
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        return List<T>(sql, ct);
    }

    /// <summary>The condition of the company of the request on t (true for a global table)</summary>
    public void Scope<T>(SqlText sql, Table<T> map, string alias = "t") where T : class
    {
        if (map.HasTenant)
        {
            sql.Push(alias + ".tenant_id = ").Value(Company());
        }
        else
        {
            sql.Push("true");
        }
    }

    private string Company() =>
        tenant.TenantId.Length > 0 ? tenant.TenantId : throw new InvalidOperationException("a company table read without a company");

    /// <summary>The rows of the table (of the company) read by its map</summary>
    public Task<List<T>> List<T>(SqlText sql, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        return Rows(sql, r => map.Read(r, 0), ct);
    }

    public Task<List<T>> List<T>(FormattableString? where = null, string? order = null, CancellationToken ct = default) where T : class
    {
        var sql = From<T>(where);
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        return List<T>(sql, ct);
    }

    public async Task<T?> First<T>(FormattableString where, string? order = null, CancellationToken ct = default) where T : class
    {
        var sql = From<T>(where);
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        sql.Push(" limit 1");
        return (await List<T>(sql, ct)) is [var first] ? first : null;
    }

    /// <summary>The record of the id (of the company)</summary>
    public Task<T?> Find<T>(Guid id, CancellationToken ct = default) where T : class => First<T>($"t.id = {id}", ct: ct);

    public async Task<bool> Exists<T>(FormattableString where, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select exists (select 1 from " + map.Name + " t where ");
        Scope(sql, map);
        sql.Push(" and (").Append(where).Push("))");
        return await Scalar<bool>(sql, ct);
    }

    public async Task<long> Count<T>(FormattableString? where = null, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select count(*) from " + map.Name + " t where ");
        Scope(sql, map);
        if (where is not null)
        {
            sql.Push(" and (").Append(where).Push(")");
        }
        return await Scalar<long>(sql, ct);
    }

    /// <summary>
    /// The children of the records (their list emptied and filled), read in one statement by the
    /// column that holds the id of the parent, in the order given
    /// </summary>
    public async Task Children<TParent, TChild>(IReadOnlyCollection<TParent> parents, Func<TParent, List<TChild>> list,
        string parentMember, Func<TChild, Guid> parentId, string order, CancellationToken ct = default)
        where TParent : AuditedEntity where TChild : class
    {
        if (parents.Count == 0)
        {
            return;
        }
        var byId = new Dictionary<Guid, List<TChild>>(parents.Count);
        foreach (var parent in parents)
        {
            var children = list(parent);
            children.Clear();
            byId[parent.Id] = children;
        }
        var column = Table<TChild>.Map.Column(parentMember);
        var ids = byId.Keys.ToArray();
        var sql = ids.Length == 1 ? From<TChild>($"t.{new Raw(column)} = {ids[0]}") : From<TChild>($"t.{new Raw(column)} = any({ids})");
        sql.Push(" order by " + order);
        foreach (var child in await List<TChild>(sql, ct))
        {
            byId[parentId(child)].Add(child);
        }
    }

    /// <summary>select ... for update of the row of the company (nothing when there is none), until the commit</summary>
    public Task Lock<T>(Guid id, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        return Execute(new SqlText("select 1 from " + map.Name + " t where ").Also(s => Scope(s, map)).And($"t.id = {id} for update"), ct);
    }

    /// <summary>
    /// The rows of every company (the jobs, the platform): the statement carries the comment
    /// -- all-tenants of the guard
    /// </summary>
    public Task<List<T>> ListAll<T>(FormattableString? where = null, string? order = null, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select " + map.Select("t") + " from " + map.Name + " t where true");
        if (where is not null)
        {
            sql.Push(" and (").Append(where).Push(")");
        }
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        sql.Push(" -- all-tenants");
        return List<T>(sql, ct);
    }

    public async Task<T?> FirstAll<T>(FormattableString where, string? order = null, CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        var sql = new SqlText("select " + map.Select("t") + " from " + map.Name + " t where (").Append(where).Push(")");
        if (order is not null)
        {
            sql.Push(" order by " + order);
        }
        sql.Push(" limit 1 -- all-tenants");
        return (await List<T>(sql, ct)) is [var first] ? first : null;
    }

    // The writes

    private void Stamp<T>(T entity, bool insert, DateTime now) where T : class
    {
        if (entity is ITenantEntity row)
        {
            if (insert && row.TenantId.Length == 0)
            {
                row.TenantId = tenant.TenantId;
            }
            if (row.TenantId.Length == 0 || row.TenantId != tenant.TenantId)
            {
                throw new InvalidOperationException($"{typeof(T).Name} of company '{row.TenantId}' saved for '{tenant.TenantId}'");
            }
        }
        if (entity is IAuditable stamped)
        {
            if (insert)
            {
                stamped.CreatedAt = now;
                stamped.CreatedBy = tenant.ActorId;
            }
            stamped.UpdatedAt = now;
            stamped.UpdatedBy = tenant.ActorId;
        }
    }

    /// <summary>Inserts the rows, with the company and the stamps (one round trip)</summary>
    public async Task InsertMany<T>(IReadOnlyCollection<T> entities, CancellationToken ct = default) where T : class
    {
        if (entities.Count == 0)
        {
            return;
        }
        var map = Table<T>.Map;
        var now = Clock.Now();
        foreach (var entity in entities)
        {
            Stamp(entity, true, now);
        }
        Check(map.Insert);
        await using var hold = await Use(ct);
        await using var batch = new NpgsqlBatch(hold.Connection, Transaction);
        foreach (var entity in entities)
        {
            var command = new NpgsqlBatchCommand(map.Insert);
            map.BindInsert(command.Parameters, entity);
            batch.BatchCommands.Add(command);
        }
        if (!map.HasGenerated)
        {
            await batch.ExecuteNonQueryAsync(ct);
            return;
        }
        await using var reader = await batch.ExecuteReaderAsync(ct);
        foreach (var entity in entities)
        {
            await reader.ReadAsync(ct);
            map.Generated(reader, entity);
            await reader.NextResultAsync(ct);
        }
    }

    public Task Insert<T>(T entity, CancellationToken ct = default) where T : class => InsertMany<T>([entity], ct);

    /// <summary>Updates the rows (every column, by the key), with the stamps</summary>
    public async Task UpdateMany<T>(IReadOnlyCollection<T> entities, CancellationToken ct = default) where T : class
    {
        if (entities.Count == 0)
        {
            return;
        }
        var map = Table<T>.Map;
        var now = Clock.Now();
        foreach (var entity in entities)
        {
            Stamp(entity, false, now);
        }
        Check(map.Update);
        await using var hold = await Use(ct);
        await using var batch = new NpgsqlBatch(hold.Connection, Transaction);
        foreach (var entity in entities)
        {
            var command = new NpgsqlBatchCommand(map.Update);
            map.BindUpdate(command.Parameters, entity);
            batch.BatchCommands.Add(command);
        }
        await batch.ExecuteNonQueryAsync(ct);
    }

    public Task Update<T>(T entity, CancellationToken ct = default) where T : class => UpdateMany<T>([entity], ct);

    public async Task DeleteMany<T>(IReadOnlyCollection<T> entities, CancellationToken ct = default) where T : class
    {
        if (entities.Count == 0)
        {
            return;
        }
        var map = Table<T>.Map;
        foreach (var entity in entities)
        {
            Stamp(entity, false, Clock.Now());
        }
        Check(map.Delete);
        await using var hold = await Use(ct);
        await using var batch = new NpgsqlBatch(hold.Connection, Transaction);
        foreach (var entity in entities)
        {
            var command = new NpgsqlBatchCommand(map.Delete);
            map.BindKey(command.Parameters, entity);
            batch.BatchCommands.Add(command);
        }
        await batch.ExecuteNonQueryAsync(ct);
    }

    public Task Delete<T>(T entity, CancellationToken ct = default) where T : class => DeleteMany<T>([entity], ct);

    /// <summary>A copy of the record as it is now, for <see cref="Save{T}"/></summary>
    public T Copy<T>(T entity) where T : class => Table<T>.Map.Copy(entity);

    /// <summary>
    /// Writes a record that was read before (<paramref name="stored"/>, as it was): nothing when
    /// it has the same values, an update otherwise
    /// </summary>
    public Task Save<T>(T entity, T stored, CancellationToken ct = default) where T : class =>
        Table<T>.Map.Same(entity, stored) ? Task.CompletedTask : Update(entity, ct);

    /// <summary>
    /// Writes the children of a record as the request left them: the stored ones that are not
    /// there leave, the changed ones are updated, the new ones (with the id of the parent set by
    /// <paramref name="adopt"/>) are inserted
    /// </summary>
    public Task SaveChildren<T>(IReadOnlyList<T>? stored, IReadOnlyList<T> children, Action<T> adopt,
        CancellationToken ct = default) where T : AuditedEntity => SaveChildren(stored, children, c => c.Id, adopt, ct);

    /// <summary>SaveChildren of rows that are not audited entities, by their id</summary>
    public async Task SaveChildren<T>(IReadOnlyList<T>? stored, IReadOnlyList<T> children, Func<T, Guid> id, Action<T> adopt,
        CancellationToken ct = default) where T : class
    {
        var map = Table<T>.Map;
        var before = (stored ?? []).ToDictionary(id);
        var kept = children.Select(id).ToHashSet();
        await DeleteMany(before.Values.Where(c => !kept.Contains(id(c))).ToList(), ct);
        var changed = new List<T>();
        var added = new List<T>();
        foreach (var child in children)
        {
            adopt(child);
            if (!before.TryGetValue(id(child), out var old))
            {
                added.Add(child);
            }
            else if (!map.Same(child, old))
            {
                changed.Add(child);
            }
        }
        await UpdateMany(changed, ct);
        await InsertMany(added, ct);
    }
}

/// <summary>A transaction of the scope: rolled back when disposed without a commit</summary>
public sealed class SqlTransaction(Sql sql, NpgsqlTransaction tx) : IAsyncDisposable
{
    public async Task Commit(CancellationToken ct = default)
    {
        await tx.CommitAsync(ct);
        await sql.Ended(tx);
    }

    public async Task Rollback(CancellationToken ct = default)
    {
        await tx.RollbackAsync(ct);
        await sql.Ended(tx);
    }

    public ValueTask DisposeAsync() => sql.Ended(tx);
}
