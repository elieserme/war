using System.Globalization;
using System.Text;

namespace Decisao.Core.Api.Infrastructure.Http;

public readonly record struct PageRequest(long Page, long Size)
{
    public const int MaxPageSize = 500;
    public long Offset => Page * Size;

    public static PageRequest Parse(IQueryCollection query)
    {
        var page = ReadLong(query, "page", 0);
        var size = ReadLong(query, "size", 20);
        if (page < 0 || size < 1 || size > MaxPageSize)
            throw ProblemException.BadRequest("page ou size inválido.");
        return new PageRequest(page, size);
    }

    private static long ReadLong(IQueryCollection query, string name, long fallback)
    {
        if (!query.TryGetValue(name, out var values) || values.Count == 0 || string.IsNullOrEmpty(values[0]))
            return fallback;
        if (!long.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            throw ProblemException.BadRequest("page ou size inválido.");
        return parsed;
    }
}

public static class PaginationHeaders
{
    public static void Apply(HttpContext context, PageRequest paging, long total)
    {
        var baseUrl = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.Path}";
        var preserved = new List<(string Key, string Value)>();
        foreach (var (key, values) in context.Request.Query)
        {
            if (key.Equals("page", StringComparison.Ordinal) || key.Equals("size", StringComparison.Ordinal))
                continue;
            foreach (var v in values)
                preserved.Add((key, v ?? string.Empty));
        }

        var linkHeader = BuildLinkHeader(baseUrl, preserved, paging.Page, paging.Size, total);
        context.Response.Headers["Link"] = linkHeader;
        context.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
    }

    public static string BuildLinkHeader(
        string baseUrl,
        IReadOnlyList<(string Key, string Value)> preservedParams,
        long page,
        long size,
        long total)
    {
        var last = Math.Max((total - 1) / size, 0);
        var links = new List<string>(4)
        {
            FormatLink(baseUrl, preservedParams, 0, size, "first"),
            FormatLink(baseUrl, preservedParams, last, size, "last")
        };
        if (page > 0)
            links.Add(FormatLink(baseUrl, preservedParams, Math.Min(page - 1, last), size, "previous"));
        if (page < last)
            links.Add(FormatLink(baseUrl, preservedParams, page + 1, size, "next"));
        return string.Join(", ", links);
    }

    private static string FormatLink(
        string baseUrl,
        IReadOnlyList<(string Key, string Value)> preserved,
        long page,
        long size,
        string rel)
    {
        var sb = new StringBuilder();
        sb.Append('<').Append(baseUrl).Append('?');
        foreach (var (k, v) in preserved)
        {
            sb.Append(Uri.EscapeDataString(k))
              .Append('=')
              .Append(Uri.EscapeDataString(v))
              .Append('&');
        }
        sb.Append("page=").Append(page.ToString(CultureInfo.InvariantCulture))
          .Append("&size=").Append(size.ToString(CultureInfo.InvariantCulture))
          .Append(">; rel=\"").Append(rel).Append('"');
        return sb.ToString();
    }
}
