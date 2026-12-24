using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

internal sealed class FlatPageResult(HttpContext context, DbSession db, CallerContext caller, ResourceSpec spec,
    PageRequest paging, SqlQueryBuilder where, string pageSql) : CrudJsonResult
{
    // A generic LIMIT plan can scan the entire catalog in ID order for a rare SKU.
    // SET LOCAL expires at the implicit transaction boundary of this batch.
    private const string SearchPlan = "set local plan_cache_mode = force_custom_plan";

    protected override async Task WriteAsync(Utf8JsonWriter writer)
    {
        NpgsqlBatchCommand BuildCount()
        {
            var command = new NpgsqlBatchCommand($"select count(*) from {spec.Table}{where.Sql}");
            foreach (var value in where.Parameters)
                command.Parameters.AddWithValue(value ?? DBNull.Value);
            return command;
        }

        var services = context.RequestServices;
        List<CrudRecord>? records = null;
        writer.WriteStartArray();
        var total = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var batch = new NpgsqlBatch(conn);
            var deferCount = spec.Table == "product" && !string.IsNullOrWhiteSpace(context.Request.Query["q"]);
            if (deferCount)
                batch.BatchCommands.Add(new NpgsqlBatchCommand(SearchPlan));
            else
                batch.BatchCommands.Add(BuildCount());
            var pageCommand = new NpgsqlBatchCommand(pageSql);
            foreach (var value in where.Parameters)
                pageCommand.Parameters.AddWithValue(value ?? DBNull.Value);
            batch.BatchCommands.Add(pageCommand);

            await using var reader = await batch.ExecuteReaderAsync(token);
            long count = 0;
            if (!deferCount)
            {
                if (await reader.ReadAsync(token)) count = reader.GetInt64(0);
                await reader.NextResultAsync(token);
            }
            var returned = 0;

            if (spec.Hooks.CanSerializeRowIndependently && !spec.SerializePresentedRecord)
            {
                var record = new CrudRecord(spec);
                while (await reader.ReadAsync(token))
                {
                    returned++;
                    GenericCrudEngine.ReadInto(reader, record);
                    GenericCrudEngine.WriteRecordJson(writer, caller, record, services);
                }
            }
            else
            {
                records = new List<CrudRecord>((int)Math.Min(paging.Size, 64));
                while (await reader.ReadAsync(token))
                    records.Add(GenericCrudEngine.ReadRecordRow(reader, spec));
                returned = records.Count;
                await reader.CloseAsync();
                if (records.Count > 0)
                    await spec.Hooks.PreloadAsync(conn, null, caller, records, token);
            }
            if (!deferCount) return count;
            if (returned < paging.Size && (returned > 0 || paging.Offset == 0))
                return paging.Offset + returned;

            await reader.CloseAsync();
            await using var exact = new NpgsqlBatch(conn);
            exact.BatchCommands.Add(new NpgsqlBatchCommand(SearchPlan));
            exact.BatchCommands.Add(BuildCount());
            return (long)(await exact.ExecuteScalarAsync(token))!;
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
