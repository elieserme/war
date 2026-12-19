using System.IO.Compression;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Decisao.Core.Api.Infrastructure.Http;

/// <summary>
/// Serves GET /openapi/v1.json from the embedded Go-contract OpenAPI document, precompressed once
/// for br and gzip (verified against the live ASP.NET Core EndpointDataSource in OpenApiTests).
/// </summary>
public static class OpenApiFile
{
    public const string Resource = "Decisao.Core.Api.Infrastructure.Http.openapi.json";
    private static readonly string[] Encodings = Compression.Encodings;

    private sealed class PrecompressedDocument
    {
        public byte[] Plain { get; }
        public Dictionary<string, byte[]> Encoded { get; }

        public PrecompressedDocument(byte[] body)
        {
            Plain = body;
            Encoded = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["zstd"] = new ZstdSharp.Compressor(ZstdSharp.Compressor.MaxCompressionLevel).Wrap(body).ToArray(),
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
    }

    private static readonly Lazy<PrecompressedDocument> Cached = new(() =>
    {
        using var stream = typeof(OpenApiFile).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidOperationException($"Embedded resource '{Resource}' not found.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return new PrecompressedDocument(ms.ToArray());
    });

    public static Task Serve(HttpContext context)
    {
        var doc = Cached.Value;
        context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        var encoding = ChooseEncoding(context.Request.Headers.AcceptEncoding, Encodings);
        var bytes = encoding is not null && doc.Encoded.TryGetValue(encoding, out var compressed)
            ? compressed
            : doc.Plain;

        if (encoding is not null && !ReferenceEquals(bytes, doc.Plain))
            context.Response.Headers.ContentEncoding = encoding;

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength = bytes.Length;
        return context.Response.Body.WriteAsync(bytes, context.RequestAborted).AsTask();
    }

    public static string? ChooseEncoding(StringValues acceptEncoding, IReadOnlyList<string> supported)
    {
        if (!StringWithQualityHeaderValue.TryParseList(acceptEncoding, out var accepted))
            return null;

        string? best = null;
        var bestQuality = 0.0;
        foreach (var enc in supported)
        {
            double? quality = null;
            foreach (var item in accepted)
            {
                if (item.Value.Equals(enc, StringComparison.OrdinalIgnoreCase))
                {
                    quality = item.Quality ?? 1.0;
                    break;
                }
                if (item.Value == "*")
                    quality ??= item.Quality ?? 1.0;
            }
            if (quality > bestQuality)
            {
                best = enc;
                bestQuality = quality.Value;
            }
        }
        return best;
    }
}
