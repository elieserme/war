using System.Data.Common;
using System.Text;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    // The detail and post-commit responses need the same related data. Transactional reads skip this preload.
    private static Task<CrudRecord?> ReadForResponseAsync(
        DbSession db, CallerContext caller, ResourceSpec spec, Guid id, CancellationToken ct) =>
        db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var found = await ReadByIdAsync(conn, caller, spec, id, token);
            if (found is not null)
                await spec.Hooks.PreloadAsync(conn, null, caller, [found], token);
            return found;
        }, ct);

    public static async Task<bool> ExistsAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string tenantId, ResourceSpec spec, Guid id, CancellationToken ct)
    {
        var cmd = conn.Sql($"select exists (select 1 from {spec.Table} where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 and deleted_at is null for share)", tx);
        return (bool)(await cmd.ExecuteScalarAsync([tenantId, id], ct))!;
    }

    private static async Task<CrudRecord?> ReadByIdAsync(
        NpgsqlConnection conn, CallerContext caller, ResourceSpec spec, Guid id, CancellationToken ct)
    {
        if (spec.Children.Count != 0)
        {
            var batch = spec.RowSecurity ? DbSession.CreateScopedRead(conn, caller) : new PgReadBatch(conn);
            return await ReadChildDetailAsync(batch, caller.CompanyId, spec, id, spec.RowSecurity ? caller : null, ct);
        }

        if (spec.RowSecurity)
            return await DbSession.ReadScopedAsync(conn, caller, spec.SelectById, [caller.TenantId, caller.CompanyUuid, id],
                async (reader, token) => await reader.ReadAsync(token) ? ReadRecordRow(reader, spec) : null, ct);

        var cmd = conn.Sql(spec.SelectById);
        return await ReadSingleAsync(cmd, [caller.TenantId, caller.CompanyUuid, id], spec, ct);
    }

    internal static async Task<CrudRecord?> ReadSingleAsync(Dapper.Command<object?[]> cmd, object?[] args, ResourceSpec spec, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(args, cancellationToken: ct);
        return await reader.ReadAsync(ct) ? ReadRecordRow(reader, spec) : null;
    }

    public static async Task<CrudRecord?> FindRecordAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string tenantId,
        ResourceSpec spec,
        Guid id,
        bool forUpdate,
        CancellationToken ct)
    {
        if (!forUpdate && spec.Children.Count > 0)
            return await ReadChildDetailAsync(new PgReadBatch(conn, tx), tenantId, spec, id, null, ct);

        var sql = RecordLookupSql(spec) + (forUpdate ? " for update" : string.Empty);
        var cmd = conn.Sql(sql, tx);

        var rows = await ReadRecordsAsync(cmd, [tenantId, id], spec, ct);
        if (rows.Count == 0) return null;
        await LoadChildrenAsync(conn, tenantId, rows, ct, tx);
        return rows[0];
    }

    internal static CrudRecord ReadRecordRow(DbDataReader reader, ResourceSpec spec)
    {
        var record = new CrudRecord(spec);
        ReadInto(reader, record);
        return record;
    }

    internal static void ReadInto(DbDataReader reader, CrudRecord record, int offset = 0)
    {
        var fields = record.Spec.Fields;
        record.Id = reader.GetGuid(offset);
        for (var i = 0; i < fields.Count; i++)
            record.Values[i] = ReadTypedValue(reader, offset + i + 1, fields[i]);
    }

    public static async Task<List<CrudRecord>> ReadRecordsAsync(Dapper.Command<object?[]> cmd, object?[] args, ResourceSpec spec, CancellationToken ct)
    {
        await using var reader = await cmd.ExecuteReaderAsync(args, cancellationToken: ct);
        return await ReadRecordsAsync(reader, spec, ct);
    }

    internal static async Task<List<CrudRecord>> ReadRecordsAsync(DbDataReader reader, ResourceSpec spec, CancellationToken ct)
    {
        var list = new List<CrudRecord>(20);
        while (await reader.ReadAsync(ct))
            list.Add(ReadRecordRow(reader, spec));
        return list;
    }

    private static readonly object BoxedTrue = true;
    private static readonly object BoxedFalse = false;

    private static object? ReadTypedValue(DbDataReader reader, int ordinal, FieldSpec f)
    {
        if (reader.IsDBNull(ordinal)) return null;
        return f.Kind switch
        {
            ColumnKind.Text => reader.GetString(ordinal),
            ColumnKind.Bool => reader.GetBoolean(ordinal) ? BoxedTrue : BoxedFalse,
            ColumnKind.Uuid => reader.GetGuid(ordinal),
            ColumnKind.SmallInt => reader.GetInt16(ordinal),
            ColumnKind.Int => reader.GetInt32(ordinal),
            ColumnKind.BigInt => reader.GetInt64(ordinal),
            ColumnKind.Decimal => reader.GetDecimal(ordinal),
            ColumnKind.Date => reader.GetFieldValue<DateOnly>(ordinal),
            ColumnKind.Instant => reader.GetFieldValue<DateTimeOffset>(ordinal),
            ColumnKind.Json => reader.GetString(ordinal),
            ColumnKind.TextList => reader.GetFieldValue<string[]>(ordinal),
            _ => reader.GetValue(ordinal)
        };
    }

    private static string BuildSelectColumnList(ResourceSpec spec)
    {
        var sb = new StringBuilder("id");
        foreach (var f in spec.Fields)
            sb.Append(", ").Append(f.SqlColumn);
        return sb.ToString();
    }
}
