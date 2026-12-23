using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal sealed class FlatPageResult(HttpContext context, DbSession db, CallerContext caller, ResourceSpec spec,
    PageRequest paging, SqlQueryBuilder where, string pageSql) : CrudJsonResult
{
    protected override async Task WriteAsync(Utf8JsonWriter writer)
    {
        var services = context.RequestServices;
        List<CrudRecord>? records = null;
        writer.WriteStartArray();
        var total = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var batch = new NpgsqlBatch(conn);
            var countCommand = new NpgsqlBatchCommand($"select count(*) from {spec.Table}{where.Sql}");
            var pageCommand = new NpgsqlBatchCommand(pageSql);
            foreach (var value in where.Parameters)
            {
                countCommand.Parameters.AddWithValue(value ?? DBNull.Value);
                pageCommand.Parameters.AddWithValue(value ?? DBNull.Value);
            }
            batch.BatchCommands.Add(countCommand);
            batch.BatchCommands.Add(pageCommand);

            await using var reader = await batch.ExecuteReaderAsync(token);
            var count = await reader.ReadAsync(token) ? reader.GetInt64(0) : 0L;
            await reader.NextResultAsync(token);

            if (spec.Hooks.CanSerializeRowIndependently && !spec.SerializePresentedRecord)
            {
                var record = new CrudRecord(spec);
                while (await reader.ReadAsync(token))
                {
                    GenericCrudEngine.ReadInto(reader, record);
                    GenericCrudEngine.WriteRecordJson(writer, caller, record, services);
                }
            }
            else
            {
                records = new List<CrudRecord>((int)Math.Min(paging.Size, 64));
                while (await reader.ReadAsync(token))
                    records.Add(GenericCrudEngine.ReadRecordRow(reader, spec));
                await reader.CloseAsync();
                if (records.Count > 0)
                    await spec.Hooks.PreloadAsync(conn, null, caller, records, token);
            }
            return count;
        }, context.RequestAborted);
        if (records is not null)
        {
            foreach (var record in records)
                GenericCrudEngine.WriteRecordJson(writer, caller, record, services);
        }
        writer.WriteEndArray();
        PaginationHeaders.Apply(context, paging, total);
    }
}
