namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private const int ChildBatchSize = 128;

    private static async Task InsertChildrenAsync(DbWriteTx tx, PgWriteBatch batch, ChildSpec child, Guid parentId, List<ChildRow> rows, CancellationToken ct)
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
        foreach (var row in rows)
        {
            row.Id ??= Guid.CreateVersion7();
            var args = new object?[columns.Count];
            args[0] = tx.TenantId;
            args[1] = row.Id.Value;
            args[2] = parentId;
            args[3] = args[5] = tx.Now;
            args[4] = args[6] = actor;
            for (var i = 0; i < child.Fields.Count; i++)
                args[i + 7] = FieldValue(child.Fields[i], row.Values[i]);
            batch.Add(sql, args);
            if (batch.Count == ChildBatchSize)
                await batch.ExecuteAsync(ct);
        }
    }

    private static async Task MergeChildrenAsync(DbWriteTx tx, PgWriteBatch batch, ChildSpec child, Guid parentId, List<ChildRow> existing, List<ChildRow> incoming, CancellationToken ct)
    {
        if (existing.Count == 0)
        {
            await InsertChildrenAsync(tx, batch, child, parentId, incoming, ct);
            return;
        }

        var keptIds = incoming.Where(r => r.Id.HasValue).Select(r => r.Id!.Value).ToHashSet();
        var toDelete = existing.Where(e => e.Id.HasValue && !keptIds.Contains(e.Id.Value)).Select(e => e.Id!.Value).ToArray();
        if (toDelete.Length > 0)
        {
            batch.Add($"update {child.Table} set deleted_at = now(), updated_at = now(), updated_by = $3 where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = any($2) and deleted_at is null", [tx.TenantId, toDelete, tx.ActorId]);
            if (batch.Count == ChildBatchSize)
                await batch.ExecuteAsync(ct);
        }

        var existingIds = existing.Where(e => e.Id.HasValue).Select(e => e.Id!.Value).ToHashSet();
        var toInsert = new List<ChildRow>();
        var sets = new List<string>(child.Fields.Count + 2) { "updated_at = $1", "updated_by = $2" };
        for (var i = 0; i < child.Fields.Count; i++)
            sets.Add($"{child.Fields[i].SqlColumn} = ${i + 3}");
        var tenantP = child.Fields.Count + 3;
        var idP = child.Fields.Count + 4;
        var sql = $"update {child.Table} set {string.Join(", ", sets)} where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = ${tenantP} and deleted_at is null) and id = ${idP} and deleted_at is null";
        foreach (var row in incoming)
        {
            if (row.Id is not Guid id || !existingIds.Contains(id))
            {
                toInsert.Add(row);
                continue;
            }
            var args = new object?[idP];
            args[0] = tx.Now;
            args[1] = tx.ActorId == Guid.Empty ? null : tx.ActorId;
            args[^2] = tx.TenantId;
            args[^1] = id;
            for (var i = 0; i < child.Fields.Count; i++)
                args[i + 2] = FieldValue(child.Fields[i], row.Values[i]);
            batch.Add(sql, args);
            if (batch.Count == ChildBatchSize)
                await batch.ExecuteAsync(ct);
        }
        if (toInsert.Count > 0)
            await InsertChildrenAsync(tx, batch, child, parentId, toInsert, ct);
    }
}
