using Decisao.Core.Api.Infrastructure.Security;
using System.Collections.Concurrent;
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
    private readonly IHttpContextAccessor _http;

    public DbSession(NpgsqlDataSource dataSource, AppSettings settings, IHttpContextAccessor http)
    {
        DataSource = dataSource;
        _http = http;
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
            var items = _http.HttpContext?.Items;
            var caller = items?[CallerContext.HttpItemKey] as ITenantContext;
            var actor = caller?.UserId ?? items?["Decisao.PlatformActor"] as Guid?;
            if (actor is Guid id)
            {
                await using var bind = new NpgsqlCommand("""
                    select set_config('core.actor_id', $1::uuid::text, true),
                           set_config('core.company_uuid', coalesce($2::uuid::text, ''), true),
                           set_config('core.tenant_id', coalesce($3::uuid::text, ''), true)
                    """, conn, tx);
                bind.Parameters.AddWithValue(id);
                bind.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.CompanyUuid ?? DBNull.Value);
                bind.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)caller?.TenantId ?? DBNull.Value);
                await bind.ExecuteNonQueryAsync(ct);
            }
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
        if (caller.TenantId == Guid.Empty || caller.CompanyUuid == Guid.Empty || caller.UserId == Guid.Empty || string.IsNullOrWhiteSpace(caller.CompanyId))
            throw ProblemException.Forbidden("membership_inactive", "Vínculo inválido.");
        return BeginWriteAsync(caller.CompanyId, caller.UserId, ct, caller.CompanyUuid, caller.TenantId);
    }

    public async Task<DbWriteTx> BeginWriteAsync(string tenantId, Guid actorId, CancellationToken ct = default, Guid? scope = null, Guid? tenant = null)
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
                    select set_config('core.company_uuid', coalesce($1::uuid::text, ''), true),
                           set_config('core.actor_id', $2::uuid::text, true),
                           set_config('core.tenant_id', coalesce($4::uuid::text, ''), true)
                    where $1 is null or exists (
                        select 1 from public.company c
                        join public.membership m on m.company_uuid = c.company_uuid
                        where c.tenant_id = $4 and c.company_uuid = $1 and c.id = $3 and c.status = 'active' and c.deleted_at is null
                          and m.user_id = $2 and m.status = 'active' and m.deleted_at is null
                    )
                    """, conn, tx);
                bind.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)scope ?? DBNull.Value);
                bind.Parameters.AddWithValue(actorId);
                bind.Parameters.AddWithValue(tenantId);
                bind.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)tenant ?? DBNull.Value);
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
