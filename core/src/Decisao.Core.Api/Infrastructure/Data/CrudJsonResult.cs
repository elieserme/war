using System.Buffers;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Security;
using Microsoft.Extensions.ObjectPool;

namespace Decisao.Core.Api.Infrastructure.Data;

internal abstract class CrudJsonResult(int statusCode = StatusCodes.Status200OK) : IResult
{
    private sealed class JsonBuffer
    {
        public ArrayBufferWriter<byte> Bytes { get; } = new(1024);
        public Utf8JsonWriter Writer { get; }

        public JsonBuffer() => Writer = new(Bytes);
    }

    private sealed class BufferPolicy : PooledObjectPolicy<JsonBuffer>
    {
        public override JsonBuffer Create() => new();

        public override bool Return(JsonBuffer buffer)
        {
            if (buffer.Bytes.Capacity > 128 * 1024 || buffer.Writer.BytesPending != 0) return false;
            buffer.Writer.Reset();
            buffer.Bytes.Clear();
            return true;
        }
    }

    private static readonly DefaultObjectPool<JsonBuffer> Buffers = new(new BufferPolicy());
    protected abstract Task WriteAsync(Utf8JsonWriter writer);

    public async Task ExecuteAsync(HttpContext context)
    {
        var pooled = Buffers.Get();
        try
        {
            await WriteAsync(pooled.Writer);
            pooled.Writer.Flush();
            var buffer = pooled.Bytes;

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
            Buffers.Return(pooled);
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
