using Decisao.Core.Api.Features.Sync;
using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Infrastructure.Data;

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

    public Dapper.Command<object?[]> Sql(string sql)
    {
        Track(sql);
        return Connection.Sql(sql, Transaction);
    }

    internal void Track(string sql)
    {
        if (!string.IsNullOrEmpty(TenantId))
            SyncedTables.Note(sql, _touchedEntities);
    }

    public async Task<(long Number, string Code)> NextDocumentNumberAsync(string sequenceKey, CancellationToken ct)
    {
        var cmd = Sql("""
            update document_sequence
            set next_value = next_value + 1
            where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and key = $2
            returning next_value - 1, prefix, padding
            """);
        await using var reader = await cmd.ExecuteReaderAsync([TenantId, sequenceKey], cancellationToken: ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException($"Document sequence '{sequenceKey}' not found for tenant '{TenantId}'.");

        var number = reader.GetInt64(0);
        var prefix = reader.GetString(1);
        var padding = Math.Max((int)reader.GetInt16(2), 0);
        var code = prefix + number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(padding, '0');
        return (number, code);
    }

    internal void StartWarehouseRevision()
    {
        // The sync cursor advances by revision, including pages with a single deletion.
        _revisionId = null;
        _touchedEntities.Add("warehouse");
    }

    public async Task AuditAsync(string entityType, Guid entityId, AuditRevType revType, string jsonSnapshot, CancellationToken ct)
    {
        if (!Auditing || string.IsNullOrEmpty(TenantId))
            return;

        const string firstRecord = """
            with revision as (
                insert into public.audit_revision (company_uuid, "timestamp", user_id)
                values (public.core_company($1), $6, $7)
                returning company_uuid, id
            )
            insert into public.audit_record (company_uuid, revision_id, entity_type, entity_id, rev_type, data)
            select company_uuid, id, $2, $3, $4, $5 from revision
            returning revision_id
            """;
        const string nextRecord = """
            insert into public.audit_record (company_uuid, revision_id, entity_type, entity_id, rev_type, data)
            values (public.core_company($1), $6, $2, $3, $4, $5)
            on conflict (company_uuid, revision_id, entity_type, entity_id) do update
              set data = excluded.data,
                  rev_type = case
                    when audit_record.rev_type = 0 and excluded.rev_type = 1 then 0
                    else excluded.rev_type
                  end
            """;

        var snapshot = PgSql.Typed(NpgsqlDbType.Jsonb, jsonSnapshot);
        if (_revisionId is long revisionId)
        {
            await Sql(nextRecord).ExecuteAsync([TenantId, entityType, entityId, (short)revType, snapshot, revisionId], ct);
            return;
        }

        _revisionId = await Sql(firstRecord).ExecuteScalarAsync<long>([
            TenantId, entityType, entityId, (short)revType, snapshot, Now.ToUnixTimeMilliseconds(),
            PgSql.Typed(NpgsqlDbType.Uuid, ActorId == Guid.Empty ? null : ActorId)
        ], ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        try
        {
            if (!string.IsNullOrEmpty(TenantId) && _touchedEntities.Count > 0)
            {
                var payload = TenantId + "|" + string.Join(",", _touchedEntities.Order(StringComparer.Ordinal));
                await Connection.Sql("select pg_notify($1, $2)", Transaction).ExecuteAsync([SyncedTables.Channel, payload], ct);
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
