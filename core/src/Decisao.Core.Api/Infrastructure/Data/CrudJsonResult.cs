using System.Buffers;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.Extensions.ObjectPool;

namespace Decisao.Core.Api.Infrastructure.Data;

internal abstract class CrudJsonResult(int statusCode = StatusCodes.Status200OK) : IResult
{
    private sealed class BufferPolicy : PooledObjectPolicy<ArrayBufferWriter<byte>>
    {
        public override ArrayBufferWriter<byte> Create() => new(1024);

        public override bool Return(ArrayBufferWriter<byte> buffer)
        {
            if (buffer.Capacity > 128 * 1024) return false;
            buffer.Clear();
            return true;
        }
    }

    private static readonly DefaultObjectPool<ArrayBufferWriter<byte>> Buffers = new(new BufferPolicy());
    protected abstract Task WriteAsync(Utf8JsonWriter writer);

    public async Task ExecuteAsync(HttpContext context)
    {
        var buffer = Buffers.Get();
        try
        {
            using (var writer = new Utf8JsonWriter(buffer))
                await WriteAsync(writer);

            const string contentType = "application/json; charset=utf-8";
            if (statusCode == StatusCodes.Status200OK)
            {
                await Results.Bytes(buffer.WrittenMemory, contentType).ExecuteAsync(context);
                return;
            }

            context.Response.StatusCode = statusCode;
            context.Response.ContentType = contentType;
            context.Response.ContentLength = buffer.WrittenCount;
            await context.Response.Body.WriteAsync(buffer.WrittenMemory, context.RequestAborted);
        }
        finally
        {
            Buffers.Return(buffer);
        }
    }
}

internal sealed class RecordResult(CallerContext caller, IServiceProvider? services, CrudRecord record, int statusCode)
    : CrudJsonResult(statusCode)
{
    protected override Task WriteAsync(Utf8JsonWriter writer)
    {
        GenericCrudEngine.WriteRecordJson(writer, caller, record, services);
        return Task.CompletedTask;
    }
}

internal sealed class RecordsResult(CallerContext caller, IServiceProvider? services, List<CrudRecord> records)
    : CrudJsonResult
{
    protected override Task WriteAsync(Utf8JsonWriter writer)
    {
        writer.WriteStartArray();
        foreach (var row in records)
            GenericCrudEngine.WriteRecordJson(writer, caller, row, services);
        writer.WriteEndArray();
        return Task.CompletedTask;
    }
}
