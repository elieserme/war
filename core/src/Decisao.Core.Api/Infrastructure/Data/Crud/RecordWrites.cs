using Decisao.Core.Api.Infrastructure.Http;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    public static async Task InsertRecordAsync(DbWriteTx tx, CrudRecord record, CancellationToken ct)
    {
        var spec = record.Spec;
        record.Id ??= Guid.CreateVersion7();

        var cols = new List<string>(spec.Fields.Count + 6)
        {
            "company_uuid", "id", "created_at", "created_by", "updated_at", "updated_by"
        };
        foreach (var f in spec.Fields) cols.Add(f.SqlColumn);

        var placeholders = string.Join(", ", Enumerable.Range(1, cols.Count).Select(i => i == 1 ? "public.core_company($1)" : $"${i}"));
        var sql = $"insert into {spec.Table} ({string.Join(", ", cols)}) values ({placeholders})";
        var args = new object?[cols.Count];
        args[0] = tx.TenantId;
        args[1] = record.Id.Value;
        args[2] = args[4] = tx.Now;
        args[3] = args[5] = tx.ActorId == Guid.Empty ? null : tx.ActorId;
        BindFields(args, 6, record);

        try
        {
            if (spec.Children.Count == 0)
                await tx.Sql(sql).ExecuteAsync(args, ct);
            else
            {
                var batch = new PgWriteBatch(tx);
                batch.Add(sql, args);
                for (var c = 0; c < spec.Children.Count; c++)
                    await InsertChildrenAsync(tx, batch, spec.Children[c], record.Id.Value, record.Children[c], ct);
                await batch.ExecuteAsync(ct);
            }

            await tx.AuditAsync(spec.Entity, record.Id.Value, AuditRevType.Create, BuildSnapshotJson(record), ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    public static async Task UpdateRecordAsync(DbWriteTx tx, CrudRecord existing, CrudRecord record, CancellationToken ct)
    {
        var spec = record.Spec;
        var id = existing.Id!.Value;
        record.Id = id;

        var sets = new List<string>(spec.Fields.Count + 2) { "updated_at = $1", "updated_by = $2" };
        for (var i = 0; i < spec.Fields.Count; i++)
            sets.Add($"{spec.Fields[i].SqlColumn} = ${i + 3}");

        var tenantParam = spec.Fields.Count + 3;
        var idParam = spec.Fields.Count + 4;

        var sql = $"update {spec.Table} set {string.Join(", ", sets)} where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = ${tenantParam} and deleted_at is null) and id = ${idParam} and deleted_at is null";
        var args = new object?[idParam];
        args[0] = tx.Now;
        args[1] = tx.ActorId == Guid.Empty ? null : tx.ActorId;
        BindFields(args, 2, record);
        args[^2] = tx.TenantId;
        args[^1] = id;

        try
        {
            if (spec.Children.Count == 0)
                await tx.Sql(sql).ExecuteAsync(args, ct);
            else
            {
                var batch = new PgWriteBatch(tx);
                batch.Add(sql, args);
                for (var c = 0; c < spec.Children.Count; c++)
                    await MergeChildrenAsync(tx, batch, spec.Children[c], id, existing.Children[c], record.Children[c], ct);
                await batch.ExecuteAsync(ct);
            }

            var beforeJson = BuildSnapshotJson(existing);
            var afterJson = BuildSnapshotJson(record);
            if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
                await tx.AuditAsync(spec.Entity, id, AuditRevType.Update, afterJson, ct);
        }
        catch (PostgresException pg) when (pg.SqlState.StartsWith("23", StringComparison.Ordinal))
        {
            throw new DbConflictException();
        }
    }

    private static void BindFields(object?[] args, int offset, CrudRecord record)
    {
        for (var i = 0; i < record.Spec.Fields.Count; i++)
            args[offset + i] = FieldValue(record.Spec.Fields[i], record.Values[i]);
    }

    private static object? FieldValue(FieldSpec field, object? value) =>
        field.Kind == ColumnKind.Json ? PgSql.Typed(NpgsqlDbType.Jsonb, value) : value;
}
