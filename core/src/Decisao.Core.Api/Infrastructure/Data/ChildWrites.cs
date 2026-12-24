using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private const int ChildBatchSize = 128;

    private static async Task InsertChildrenAsync(DbWriteTx tx, ChildSpec child, Guid parentId, List<ChildRow> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var columns = new List<string>(child.Fields.Count + 7)
        {
            "company_uuid", "id", child.ParentColumn, "created_at", "created_by", "updated_at", "updated_by"
        };
        foreach (var field in child.Fields) columns.Add(field.SqlColumn);
        var values = string.Join(", ", Enumerable.Range(1, columns.Count).Select(i => i == 1 ? "public.core_company($1)" : $"${i}"));
        var sql = $"insert into {child.Table} ({string.Join(", ", columns)}) values ({values})";
        object actor = tx.ActorId == Guid.Empty ? DBNull.Value : tx.ActorId;
        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        foreach (var row in rows)
        {
            row.Id ??= Guid.CreateVersion7();
            var cmd = tx.CreateBatchCommand(sql);
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(row.Id.Value);
            cmd.Parameters.AddWithValue(parentId);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(actor);
            for (var i = 0; i < child.Fields.Count; i++)
                AddTypedParameter(cmd.Parameters, child.Fields[i], row.Values[i]);
            batch.BatchCommands.Add(cmd);
            if (batch.BatchCommands.Count == ChildBatchSize)
            {
                await batch.ExecuteNonQueryAsync(ct);
                batch.BatchCommands.Clear();
            }
        }
        if (batch.BatchCommands.Count > 0)
            await batch.ExecuteNonQueryAsync(ct);
    }

    private static async Task MergeChildrenAsync(DbWriteTx tx, ChildSpec child, Guid parentId, List<ChildRow> existing, List<ChildRow> incoming, CancellationToken ct)
    {
        var keptIds = incoming.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToHashSet();
        var toDelete = existing.Where(e => e.Id.HasValue && !keptIds.Contains(e.Id.Value)).Select(e => e.Id!.Value).ToArray();
        if (toDelete.Length > 0)
        {
            await using var del = tx.CreateCommand($"update {child.Table} set deleted_at = now(), updated_at = now(), updated_by = $3 where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2) and deleted_at is null");
            del.Parameters.AddWithValue(tx.TenantId);
            del.Parameters.AddWithValue(toDelete);
            del.Parameters.AddWithValue(tx.ActorId);
            await del.ExecuteNonQueryAsync(ct);
        }

        var existingIds = existing.Where(e => e.Id.HasValue).Select(e => e.Id!.Value).ToHashSet();
        var toInsert = new List<ChildRow>();
        var sets = new List<string>(child.Fields.Count + 2) { "updated_at = $1", "updated_by = $2" };
        for (var i = 0; i < child.Fields.Count; i++)
            sets.Add($"{child.Fields[i].SqlColumn} = ${i + 3}");
        var tenantP = child.Fields.Count + 3;
        var idP = child.Fields.Count + 4;
        var sql = $"update {child.Table} set {string.Join(", ", sets)} where tenant_id = public.core_tenant(${tenantP}) and company_uuid = public.core_company(${tenantP}) and id = ${idP} and deleted_at is null";
        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);
        foreach (var row in incoming)
        {
            if (row.Id is not Guid id || !existingIds.Contains(id))
            {
                toInsert.Add(row);
                continue;
            }
            var cmd = tx.CreateBatchCommand(sql);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId);
            for (var i = 0; i < child.Fields.Count; i++)
                AddTypedParameter(cmd.Parameters, child.Fields[i], row.Values[i]);
            cmd.Parameters.AddWithValue(tx.TenantId);
            cmd.Parameters.AddWithValue(id);
            batch.BatchCommands.Add(cmd);
            if (batch.BatchCommands.Count == ChildBatchSize)
            {
                await batch.ExecuteNonQueryAsync(ct);
                batch.BatchCommands.Clear();
            }
        }
        if (batch.BatchCommands.Count > 0)
            await batch.ExecuteNonQueryAsync(ct);
        if (toInsert.Count > 0)
            await InsertChildrenAsync(tx, child, parentId, toInsert, ct);
    }
}
