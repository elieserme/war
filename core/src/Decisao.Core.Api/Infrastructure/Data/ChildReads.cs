using System.Data.Common;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static async Task<(List<CrudRecord>, long)> ReadChildPageAsync(
        NpgsqlConnection conn, CallerContext caller, ResourceSpec spec, PageRequest paging,
        SqlQueryBuilder where, string pageSql, CancellationToken ct)
    {
        var rows = spec.RowSecurity
            ? await DbSession.ReadScopedAsync(conn, caller, pageSql, where.Parameters,
                (reader, token) => ReadRecordsAsync(reader, spec, token), ct)
            : await ReadRecordsAsync(conn.Sql(pageSql), [.. where.Parameters], spec, ct);

        var needCount = rows.Count == paging.Size || (rows.Count == 0 && paging.Offset > 0);
        if (!needCount && rows.Count == 0) return (rows, 0);

        // The first batch's transaction has ended. Bind the scope again for counts and children.
        var batch = spec.RowSecurity ? DbSession.CreateScopedRead(conn, caller) : new PgReadBatch(conn);
        if (needCount)
            batch.Add($"select count(*) from {spec.Table}{where.Sql}", where.Parameters);

        var byId = new Dictionary<Guid, CrudRecord>(rows.Count);
        if (rows.Count > 0)
        {
            var ids = new Guid[rows.Count];
            for (var i = 0; i < rows.Count; i++)
            {
                ids[i] = rows[i].Id!.Value;
                byId[ids[i]] = rows[i];
            }
            foreach (var child in spec.Children)
                batch.Add(child.SelectManySql, [caller.CompanyId, ids]);
        }

        var total = paging.Offset + rows.Count;
        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            if (spec.RowSecurity) await reader.NextResultAsync(ct);
            if (needCount && await reader.ReadAsync(ct)) total = reader.GetInt64(0);
            if (rows.Count == 0) return (rows, total);

            for (var c = 0; c < spec.Children.Count; c++)
            {
                if (needCount || c > 0) await reader.NextResultAsync(ct);
                await ReadChildrenFromReaderAsync(reader, spec.Children[c], c, byId, ct);
            }
        }
        await spec.Hooks.PreloadAsync(conn, null, caller, rows, ct);
        return (rows, total);
    }

    private static string RecordLookupSql(ResourceSpec spec) =>
        $"select {spec.SelectColumnList} from {spec.Table} where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and id = $2 and deleted_at is null";

    private static async Task<CrudRecord?> ReadChildDetailAsync(PgReadBatch batch, string tenantId,
        ResourceSpec spec, Guid id, CallerContext? scope, CancellationToken ct)
    {
        if (scope is null)
        {
            batch.Add(RecordLookupSql(spec), [tenantId, id]);
            foreach (var child in spec.Children)
                batch.Add(child.SelectSingleSql, [tenantId, id]);
        }
        else
        {
            object?[] keys = [scope.TenantId, scope.CompanyUuid, id];
            batch.Add(spec.SelectById, keys);
            foreach (var child in spec.Children)
                batch.Add(child.ScopedSingleSql, keys);
        }

        await using var reader = await batch.ExecuteReaderAsync(ct);
        if (scope is not null) await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        var rec = ReadRecordRow(reader, spec);
        for (var c = 0; c < spec.Children.Count; c++)
        {
            await reader.NextResultAsync(ct);
            var child = spec.Children[c];
            while (await reader.ReadAsync(ct))
            {
                var row = new ChildRow(child.Fields.Count) { Id = reader.GetGuid(0) };
                for (var i = 0; i < child.Fields.Count; i++)
                    row.Values[i] = ReadTypedValue(reader, i + 2, child.Fields[i]);
                rec.Children[c].Add(row);
            }
        }
        return rec;
    }

    private static async Task ReadChildrenFromReaderAsync(
        DbDataReader reader,
        ChildSpec child,
        int childIndex,
        Dictionary<Guid, CrudRecord> byId,
        CancellationToken ct)
    {
        while (await reader.ReadAsync(ct))
        {
            var row = new ChildRow(child.Fields.Count) { Id = reader.GetGuid(0) };
            var parentId = reader.GetGuid(1);
            for (var i = 0; i < child.Fields.Count; i++)
                row.Values[i] = ReadTypedValue(reader, i + 2, child.Fields[i]);

            if (byId.TryGetValue(parentId, out var parent))
                parent.Children[childIndex].Add(row);
        }
    }

    public static async Task LoadChildrenAsync(NpgsqlConnection conn, string tenantId, List<CrudRecord> records, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        if (records.Count == 0) return;
        var spec = records[0].Spec;
        if (spec.Children.Count == 0) return;

        var ids = new Guid[records.Count];
        var byId = new Dictionary<Guid, CrudRecord>(records.Count);
        for (var i = 0; i < records.Count; i++)
        {
            var id = records[i].Id!.Value;
            ids[i] = id;
            byId[id] = records[i];
        }

        if (spec.Children.Count == 1)
        {
            var child = spec.Children[0];
            var cmd = conn.Sql(child.SelectManySql, tx);
            await using var reader = await cmd.ExecuteReaderAsync([tenantId, ids], cancellationToken: ct);
            await ReadChildrenFromReaderAsync(reader, child, 0, byId, ct);
            return;
        }

        var batch = new PgReadBatch(conn, tx);
        for (var c = 0; c < spec.Children.Count; c++)
        {
            batch.Add(spec.Children[c].SelectManySql, [tenantId, ids]);
        }

        await using var batchReader = await batch.ExecuteReaderAsync(ct);
        for (var c = 0; c < spec.Children.Count; c++)
        {
            if (c > 0) await batchReader.NextResultAsync(ct);
            await ReadChildrenFromReaderAsync(batchReader, spec.Children[c], c, byId, ct);
        }
    }
}
