using Decisao.Core.Api.Infrastructure.Security;
using System.Collections.Concurrent;
using Decisao.Core.Api.Features.Sync;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Infrastructure.Data;

public enum AuditRevType : short
{
    Create = 0,
    Update = 1,
    Delete = 2
}

/// <summary>
/// Per-tenant concurrency limiter for write transactions (matching Go's core.WriteSlots).
/// </summary>
public sealed class TenantWriteSlots
{
    private readonly int _limit;
    private readonly TimeSpan _wait;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _slots = new(StringComparer.Ordinal);

    public TenantWriteSlots(int limit, TimeSpan wait)
    {
        _limit = Math.Max(limit, 1);
        _wait = wait;
    }

    public async Task<IDisposable> AcquireAsync(string tenantId, CancellationToken ct)
    {
        var sem = _slots.GetOrAdd(tenantId, _ => new SemaphoreSlim(_limit, _limit));
        if (!await sem.WaitAsync(_wait, ct))
            throw ProblemException.Unavailable();
        return new Releaser(sem);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                sem.Release();
        }
    }
}

public sealed class DbSession
{
    public NpgsqlDataSource DataSource { get; }
    private readonly TenantWriteSlots _writeSlots;

    public DbSession(NpgsqlDataSource dataSource, AppSettings settings)
    {
        DataSource = dataSource;
        _writeSlots = new TenantWriteSlots(settings.TenantWriteMaxConcurrent, settings.DatabaseAcquisitionTimeout);
    }

    public async Task<T> GlobalAsync<T>(Func<NpgsqlConnection, CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        try
        {
            await using var conn = await DataSource.OpenConnectionAsync(ct);
            return await action(conn, ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
        catch (TimeoutException)
        {
            throw ProblemException.Unavailable();
        }
    }

    public Task<T> ReadGlobalAsync<T>(Func<NpgsqlConnection, CancellationToken, Task<T>> action, CancellationToken ct = default) =>
        GlobalAsync(action, ct);

    public async Task<T> WriteGlobalAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        try
        {
            await using var conn = await DataSource.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            var result = await action(conn, tx, ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
        catch (TimeoutException)
        {
            throw ProblemException.Unavailable();
        }
    }

    public async Task<T> ReadAsync<T>(string tenantId, Func<NpgsqlConnection, CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            throw ProblemException.Unauthorized("unauthorized", "Empresa não identificada.");

        try
        {
            await using var conn = await DataSource.OpenConnectionAsync(ct);
            return await action(conn, ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
        catch (TimeoutException)
        {
            throw ProblemException.Unavailable();
        }
    }

    public Task<DbWriteTx> BeginWriteAsync(ITenantContext caller, CancellationToken ct = default)
    {
        if (caller.TenantId == Guid.Empty || caller.UserId == Guid.Empty || string.IsNullOrWhiteSpace(caller.CompanyId))
            throw ProblemException.Forbidden("membership_inactive", "Vínculo inválido.");
        return BeginWriteAsync(caller.CompanyId, caller.UserId, ct, caller.TenantId);
    }

    public async Task<DbWriteTx> BeginWriteAsync(string tenantId, Guid actorId, CancellationToken ct = default, Guid? scope = null)
    {
        IDisposable? slot = null;
        if (!string.IsNullOrEmpty(tenantId))
            slot = await _writeSlots.AcquireAsync(tenantId, ct);

        NpgsqlConnection? conn = null;
        NpgsqlTransaction? tx = null;
        try
        {
            conn = await DataSource.OpenConnectionAsync(ct);
            tx = await conn.BeginTransactionAsync(ct);
            if (scope.HasValue || actorId != Guid.Empty)
            {
                await using var bind = new NpgsqlCommand("""
                    select set_config('core.tenant_id', coalesce($1::uuid::text, ''), true),
                           set_config('core.actor_id', $2::uuid::text, true)
                    where $1 is null or exists (
                        select 1 from public.company c
                        join public.membership m on m.tenant_id = c.tenant_id
                        where c.tenant_id = $1 and c.id = $3 and c.status = 'active' and c.deleted_at is null
                          and m.user_id = $2 and m.status = 'active' and m.deleted_at is null
                    )
                    """, conn, tx);
                bind.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)scope ?? DBNull.Value);
                bind.Parameters.AddWithValue(actorId);
                bind.Parameters.AddWithValue(tenantId);
                if (await bind.ExecuteScalarAsync(ct) is null)
                    throw ProblemException.Forbidden("membership_inactive", "Vínculo inválido.");
            }
            return new DbWriteTx(conn, tx, slot, tenantId, actorId);
        }
        catch (TimeoutException)
        {
            if (tx is not null) await tx.DisposeAsync();
            if (conn is not null) await conn.DisposeAsync();
            slot?.Dispose();
            throw ProblemException.Unavailable();
        }
        catch
        {
            if (tx is not null) await tx.DisposeAsync();
            if (conn is not null) await conn.DisposeAsync();
            slot?.Dispose();
            throw;
        }
    }

    public static Exception MapPgException(PostgresException pg) =>
        pg.SqlState.StartsWith("23", StringComparison.Ordinal)
            ? new DbConflictException()
            : pg;
}

public sealed class DbWriteTx : IAsyncDisposable
{
    public NpgsqlConnection Connection { get; }
    public NpgsqlTransaction Transaction { get; }
    public string TenantId { get; }
    public Guid ActorId { get; }
    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;
    public bool Auditing { get; set; } = true;

    private readonly IDisposable? _slot;
    private readonly HashSet<string> _touchedEntities = new(StringComparer.Ordinal);
    private long? _revisionId;
    private bool _committed;
    private bool _disposed;

    internal DbWriteTx(NpgsqlConnection conn, NpgsqlTransaction tx, IDisposable? slot, string tenantId, Guid actorId)
    {
        Connection = conn;
        Transaction = tx;
        _slot = slot;
        TenantId = tenantId;
        ActorId = actorId;
    }

    public NpgsqlCommand CreateCommand(string sql)
    {
        if (!string.IsNullOrEmpty(TenantId))
            SyncedTables.Note(sql, _touchedEntities);
        return new NpgsqlCommand(sql, Connection, Transaction);
    }

    public async Task<(long Number, string Code)> NextDocumentNumberAsync(string sequenceKey, CancellationToken ct)
    {
        await using var cmd = CreateCommand("""
            update document_sequence
            set next_value = next_value + 1
            where tenant_id = public.core_tenant($1) and key = $2
            returning next_value - 1, prefix, padding
            """);
        cmd.Parameters.AddWithValue(TenantId);
        cmd.Parameters.AddWithValue(sequenceKey);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException($"Document sequence '{sequenceKey}' not found for tenant '{TenantId}'.");

        var number = reader.GetInt64(0);
        var prefix = reader.GetString(1);
        var padding = Math.Max((int)reader.GetInt16(2), 0);
        var code = prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(padding, '0');
        return (number, code);
    }

    public async Task<long> EnsureRevisionAsync(CancellationToken ct)
    {
        if (_revisionId.HasValue)
            return _revisionId.Value;

        await using var cmd = CreateCommand("""
            insert into public.audit_revision (tenant_id, "timestamp", user_id)
            values (public.core_tenant($1), $2, $3)
            returning id
            """);
        cmd.Parameters.AddWithValue(TenantId);
        cmd.Parameters.AddWithValue(Now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue(ActorId == Guid.Empty ? (object)DBNull.Value : ActorId);
        _revisionId = (long)(await cmd.ExecuteScalarAsync(ct))!;
        return _revisionId.Value;
    }

    public async Task AuditAsync(string entityType, Guid entityId, AuditRevType revType, string jsonSnapshot, CancellationToken ct, string? before = null, bool restored = false)
    {
        if (!Auditing || string.IsNullOrEmpty(TenantId))
            return;

        var revId = await EnsureRevisionAsync(ct);
        await using var cmd = CreateCommand("""
            with logged as (
                insert into public.audit_logs
                    (tenant_id, user_id, entity_name, entity_id, action, old_values, new_values, created_at)
                select tenant_id, user_id, $3, $4::uuid::text,
                       $9,
                       case $5::smallint when 2 then $6::jsonb when 1 then coalesce($7::jsonb, (
                           select a.data from public.audit_record a
                           where a.tenant_id = r.tenant_id and a.entity_type = $3 and a.entity_id = $4
                           order by a.revision_id desc limit 1
                       )) end,
                       case when $5::smallint <> 2 then $6::jsonb end, $8
                from public.audit_revision r
                where r.tenant_id = public.core_tenant($1) and r.id = $2
                returning tenant_id
            )
            insert into public.audit_record (tenant_id, revision_id, entity_type, entity_id, rev_type, data)
            select tenant_id, $2, $3, $4, $5, $6 from logged
            on conflict (tenant_id, revision_id, entity_type, entity_id) do update
              set data = excluded.data,
                  rev_type = case
                    when audit_record.rev_type = 0 and excluded.rev_type = 1 then 0
                    else excluded.rev_type
                  end
            """);
        cmd.Parameters.AddWithValue(TenantId);
        cmd.Parameters.AddWithValue(revId);
        cmd.Parameters.AddWithValue(entityType);
        cmd.Parameters.AddWithValue(entityId);
        cmd.Parameters.AddWithValue((short)revType);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = jsonSnapshot });
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, (object?)before ?? DBNull.Value);
        cmd.Parameters.AddWithValue(Now);
        cmd.Parameters.AddWithValue(restored ? "restore" : revType switch
        {
            AuditRevType.Create => "create",
            AuditRevType.Update => "update",
            _ => "delete"
        });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        try
        {
            if (!string.IsNullOrEmpty(TenantId) && _touchedEntities.Count > 0)
            {
                var payload = TenantId + "|" + string.Join(",", _touchedEntities.Order(StringComparer.Ordinal));
                await using var notify = new NpgsqlCommand("select pg_notify($1, $2)", Connection, Transaction);
                notify.Parameters.AddWithValue(SyncedTables.Channel);
                notify.Parameters.AddWithValue(payload);
                await notify.ExecuteNonQueryAsync(ct);
            }
            await Transaction.CommitAsync(ct);
            _committed = true;
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (!_committed)
                await Transaction.RollbackAsync();
        }
        catch
        {
            // ignore rollback errors on broken connections
        }
        await Transaction.DisposeAsync();
        await Connection.DisposeAsync();
        _slot?.Dispose();
    }
}
