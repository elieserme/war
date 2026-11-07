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

    /// <summary>gzip among the codings, unless with q=0 (without allocating: it runs on every request)</summary>
    private static bool AcceptsGzip(HttpRequest request)
    {
        foreach (var value in request.Headers.AcceptEncoding)
        {
            foreach (var range in (value ?? "").AsSpan().Split(','))
            {
                var part = (value ?? "").AsSpan()[range];
                var semicolon = part.IndexOf(';');
                var coding = (semicolon >= 0 ? part[..semicolon] : part).Trim();
                if (coding.Equals("gzip", StringComparison.OrdinalIgnoreCase) && !RejectsAll(semicolon >= 0 ? part[(semicolon + 1)..] : []))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Whether the parameters of a coding are q=0 (q=0, q=0.0, q=0.00...)</summary>
    private static bool RejectsAll(ReadOnlySpan<char> parameters)
    {
        var q = parameters.Trim();
        if (!q.StartsWith("q", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        q = q[1..].TrimStart();
        if (q.Length == 0 || q[0] != '=')
        {
            return false;
        }
        q = q[1..].Trim();
        return q.Length > 0 && q[0] == '0' && (q.Length == 1 || (q[1] == '.' && !q[2..].ContainsAnyExcept('0')));
    }
}
