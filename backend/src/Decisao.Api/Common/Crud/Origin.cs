using System.Globalization;
using System.Text;

namespace Decisao.Api.Common.Crud;

/// <summary>
/// The address the client called: X-Forwarded-Proto and X-Forwarded-Host behind a proxy, else
/// the scheme of the connection and the Host. Location and Link are built on it.
/// </summary>
public static class Origin
{
    public static string Base(HttpRequest request)
    {
        static string First(string? v) => (v ?? "").Split(',')[0].Trim();
        var scheme = First(request.Headers["X-Forwarded-Proto"]);
        if (scheme.Length == 0)
        {
            scheme = request.IsHttps ? "https" : "http";
        }
        var host = First(request.Headers["X-Forwarded-Host"]);
        if (host.Length == 0)
        {
            host = request.Host.HasValue ? request.Host.Value! : "localhost";
        }
        return scheme + "://" + host;
    }

    public static string Url(HttpRequest request) => Base(request) + request.Path.Value;

    /// <summary>
    /// The headers of a page: X-Total-Count, and Link with the first, last, previous and next
    /// pages (the other parameters kept, escaped as Uri.EscapeDataString)
    /// </summary>
    public static void Page(HttpContext context, QueryParams query, int page, int size, long total)
    {
        var url = Url(context.Request);
        var last = Math.Max((total - 1) / size, 0);
        string Link(long p, string rel)
        {
            var q = new StringBuilder();
            foreach (var (k, v) in query.Pairs)
            {
                if (k is "page" or "size")
                {
                    continue;
                }
                q.Append(q.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
            }
            q.Append(q.Length == 0 ? '?' : '&').Append(CultureInfo.InvariantCulture, $"page={p}&size={size}");
            return $"<{url}{q}>; rel=\"{rel}\"";
        }
        var links = new List<string> { Link(0, "first"), Link(last, "last") };
        if (page > 0)
        {
            links.Add(Link(Math.Min(page - 1, last), "previous"));
        }
        if (page < last)
        {
            links.Add(Link(page + 1, "next"));
        }
        context.Response.Headers["Link"] = string.Join(", ", links);
        context.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
    }
}
