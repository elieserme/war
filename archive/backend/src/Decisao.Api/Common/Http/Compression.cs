using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Decisao.Api.Common.Http;

/// <summary>
/// The compression of the answers: zstd, Brotli and gzip, as the Accept-Encoding of the caller
/// weighs them, and in this order when it weighs them the same (zstd compresses JSON smaller
/// than gzip, at less CPU). Each at its fastest level: an answer is compressed as it goes out.
/// Over HTTPS too, as the Go API: no answer reflects a secret beside what the caller sent.
/// PDFs and images go as they are (already compressed).
/// </summary>
public static class Compression
{
    public static readonly string[] Encodings = ["zstd", "br", "gzip"];

    public static IServiceCollection AddCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<ZstdCompressionProvider>();
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                ["application/problem+json", "text/csv", "image/svg+xml"]);
        });
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        return services;
    }

    /// <summary>
    /// The encoding of these (zstd, br, gzip, in this order on a tie) the Accept-Encoding weighs
    /// highest above 0, or null for the identity
    /// </summary>
    public static string? Choose(StringValues acceptEncoding, IReadOnlyList<string> encodings)
    {
        if (!StringWithQualityHeaderValue.TryParseList(acceptEncoding, out var accepted))
        {
            return null;
        }
        string? best = null;
        var bestQuality = 0.0;
        foreach (var encoding in encodings)
        {
            double? quality = null;
            foreach (var value in accepted)
            {
                if (value.Value.Equals(encoding, StringComparison.OrdinalIgnoreCase))
                {
                    quality = value.Quality ?? 1;
                    break;
                }
                if (value.Value == "*")
                {
                    quality ??= value.Quality ?? 1;
                }
            }
            if (quality > bestQuality)
            {
                best = encoding;
                bestQuality = quality.Value;
            }
        }
        return best;
    }
}

/// <summary>zstd (RFC 8878) by ZstdSharp, the managed port of the reference library</summary>
public sealed class ZstdCompressionProvider : ICompressionProvider
{
    /// <summary>Level 1, the fastest of the ones of the reference library above 0</summary>
    public const int Level = 1;

    public string EncodingName => "zstd";

    public bool SupportsFlush => true;

    public Stream CreateStream(Stream outputStream) => new ZstdSharp.CompressionStream(outputStream, Level, leaveOpen: true);
}

/// <summary>
/// An answer that does not change (the OpenAPI document), compressed once at the best level
/// of each encoding instead of at each request; the compression of the pipeline leaves an
/// answer with its Content-Encoding as it is
/// </summary>
public sealed class Precompressed
{
    private readonly string contentType;
    private readonly byte[] plain;
    private readonly Dictionary<string, byte[]> encoded;

    public Precompressed(string contentType, byte[] body)
    {
        this.contentType = contentType;
        plain = body;
        encoded = new()
        {
            ["zstd"] = new ZstdSharp.Compressor(ZstdSharp.Compressor.MaxCompressionLevel).Wrap(body).ToArray(),
            ["br"] = Compress(body, s => new BrotliStream(s, CompressionLevel.SmallestSize, leaveOpen: true)),
            ["gzip"] = Compress(body, s => new GZipStream(s, CompressionLevel.SmallestSize, leaveOpen: true)),
        };
    }

    private static byte[] Compress(byte[] body, Func<Stream, Stream> compressor)
    {
        using var output = new MemoryStream();
        using (var stream = compressor(output))
        {
            stream.Write(body);
        }
        return output.ToArray();
    }

    public IResult Result(HttpContext context)
    {
        context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);
        var encoding = Compression.Choose(context.Request.Headers.AcceptEncoding, Compression.Encodings);
        if (encoding is null)
        {
            return Results.Bytes(plain, contentType);
        }
        context.Response.Headers.ContentEncoding = encoding;
        return Results.Bytes(encoded[encoding], contentType);
    }
}
