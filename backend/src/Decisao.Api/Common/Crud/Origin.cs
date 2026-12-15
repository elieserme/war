using System.Globalization;
using System.Text;

namespace Decisao.Api.Common.Crud;

/// <summary>
/// The address the client called: the scheme of the connection and the Host (the API serves the
/// TLS itself, behind Cloudflare; X-Forwarded-Proto and X-Forwarded-Host are not read). Location
/// and Link are built on it.
/// </summary>
public static class Origin
{
    public static string Base(HttpRequest request) =>
        (request.IsHttps ? "https" : "http") + "://" + (request.Host.HasValue ? request.Host.Value! : "localhost");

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
