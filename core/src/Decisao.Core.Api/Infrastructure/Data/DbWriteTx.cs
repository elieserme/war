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

    public NpgsqlCommand CreateCommand(string sql)
    {
        if (!string.IsNullOrEmpty(TenantId))
            SyncedTables.Note(sql, _touchedEntities);
        return new NpgsqlCommand(sql, Connection, Transaction);
    }

    internal NpgsqlBatchCommand CreateBatchCommand(string sql)
    {
        if (!string.IsNullOrEmpty(TenantId))
            SyncedTables.Note(sql, _touchedEntities);
        return new NpgsqlBatchCommand(sql);
    }

    public async Task<(long Number, string Code)> NextDocumentNumberAsync(string sequenceKey, CancellationToken ct)
    {
        await using var cmd = CreateCommand("""
            update document_sequence
            set next_value = next_value + 1
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and key = $2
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

        await using var cmd = CreateCommand(_revisionId.HasValue ? nextRecord : firstRecord);
        cmd.Parameters.AddWithValue(TenantId);
        cmd.Parameters.AddWithValue(entityType);
        cmd.Parameters.AddWithValue(entityId);
        cmd.Parameters.AddWithValue((short)revType);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, jsonSnapshot);
        if (_revisionId is long revisionId)
        {
            cmd.Parameters.AddWithValue(revisionId);
            await cmd.ExecuteNonQueryAsync(ct);
            return;
        }

        cmd.Parameters.AddWithValue(Now.ToUnixTimeMilliseconds());
        cmd.Parameters.AddWithValue(NpgsqlDbType.Uuid, ActorId == Guid.Empty ? DBNull.Value : ActorId);
        _revisionId = (long)(await cmd.ExecuteScalarAsync(ct))!;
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
