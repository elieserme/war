using System.IO.Compression;
using Microsoft.Net.Http.Headers;

namespace Decisao.Core.Api.Infrastructure.Http;

internal sealed class PrecompressedDocument : IResult
{
    private readonly byte[] _plain;
    private readonly Dictionary<string, byte[]> _encoded;

    public PrecompressedDocument(byte[] body)
    {
        _plain = body;
        using var compressor = new ZstdSharp.Compressor(ZstdSharp.Compressor.MaxCompressionLevel);
        _encoded = new(StringComparer.Ordinal)
        {
            ["zstd"] = compressor.Wrap(body).ToArray(),
            ["br"] = Compress(body, s => new BrotliStream(s, CompressionLevel.SmallestSize, leaveOpen: true)),
            ["gzip"] = Compress(body, s => new GZipStream(s, CompressionLevel.SmallestSize, leaveOpen: true)),
        };
    }

    private static byte[] Compress(byte[] body, Func<Stream, Stream> factory)
    {
        using var ms = new MemoryStream();
        using (var stream = factory(ms))
            stream.Write(body);
        return ms.ToArray();
    }

    public async Task ExecuteAsync(HttpContext context)
    {
        context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        var encoding = Compression.Choose(context.Request.Headers.AcceptEncoding, Compression.Encodings);
        var bytes = _plain;
        if (encoding is not null)
        {
            context.Response.Headers.ContentEncoding = encoding;
            bytes = _encoded[encoding];
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = bytes.Length;
        await context.Response.Body.WriteAsync(bytes, context.RequestAborted);
    }
}
