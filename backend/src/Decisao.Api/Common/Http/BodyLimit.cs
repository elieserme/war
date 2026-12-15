using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Settings;
using Microsoft.AspNetCore.Http.Features;

namespace Decisao.Api.Common.Http;

/// <summary>
/// MAX_BODY_BYTES for any server: a declared length above it is 413 at once; a body without
/// one stops at the limit (Kestrel has the same limit; the in-process host of the tests has none)
/// </summary>
public sealed class BodyLimit(RequestDelegate next, AppSettings settings)
{
    public Task InvokeAsync(HttpContext context)
    {
        var limit = settings.MaxBodyBytes;
        var request = context.Request;
        if (request.ContentLength > limit)
        {
            throw Problem.TooLarge().ToException();
        }
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is not { IsReadOnly: false })
        {
            request.Body = new LimitedStream(request.Body, limit);
        }
        return next(context);
    }

    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Count(await inner.ReadAsync(buffer, ct));

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        private int Count(int n)
        {
            read += n;
            if (read > limit)
            {
                throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            }
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
