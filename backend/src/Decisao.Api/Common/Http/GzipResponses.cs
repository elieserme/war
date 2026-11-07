using System.IO.Compression;

namespace Decisao.Api.Common.Http;

/// <summary>
/// gzip at the fastest level (1), from 1 KiB, when the client sends Accept-Encoding: gzip
/// (docs/02-api.md §3). The PDFs of the reports go as they are (already compressed). The
/// response compression of ASP.NET Core has no minimum size, so the body is buffered here and
/// compressed only when it passes the threshold, as the gzip of echo does.
/// </summary>
public sealed class GzipResponses(RequestDelegate next)
{
    private const int MinLength = 1024;

    public async Task InvokeAsync(HttpContext context)
    {
        if (!AcceptsGzip(context.Request))
        {
            await next(context);
            return;
        }
        var response = context.Response;
        var original = response.Body;
        await using var buffer = new MemoryStream();
        response.Body = buffer;
        try
        {
            await next(context);
        }
        finally
        {
            response.Body = original;
        }
        var type = response.ContentType ?? "";
        var compress = buffer.Length >= MinLength && !response.Headers.ContainsKey("Content-Encoding")
            && !type.StartsWith("application/pdf", StringComparison.Ordinal)
            && !type.StartsWith("image/", StringComparison.Ordinal)
            && !type.StartsWith("text/event-stream", StringComparison.Ordinal);
        buffer.Position = 0;
        if (!compress)
        {
            if (buffer.Length > 0)
            {
                response.ContentLength = buffer.Length;
                await buffer.CopyToAsync(original);
            }
            return;
        }
        response.Headers.ContentEncoding = "gzip";
        response.Headers.Append("Vary", "Accept-Encoding");
        response.ContentLength = null;
        await using var gzip = new GZipStream(original, CompressionLevel.Fastest, leaveOpen: true);
        await buffer.CopyToAsync(gzip);
    }

    private static bool AcceptsGzip(HttpRequest request)
    {
        foreach (var value in request.Headers.AcceptEncoding)
        {
            foreach (var part in (value ?? "").Split(','))
            {
                var coding = part.Split(';')[0].Trim();
                if (coding.Equals("gzip", StringComparison.OrdinalIgnoreCase) && !part.Replace(" ", "").EndsWith("q=0", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
