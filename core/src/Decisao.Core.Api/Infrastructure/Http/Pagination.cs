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
        List<(string Key, string Value)>? preserved = null;
        foreach (var (key, values) in context.Request.Query)
        {
            if (key.Equals("page", StringComparison.Ordinal) || key.Equals("size", StringComparison.Ordinal))
                continue;
            foreach (var v in values)
                (preserved ??= []).Add((key, v ?? string.Empty));
        }

        var linkHeader = BuildLinkHeader(baseUrl, preserved ?? [], paging.Page, paging.Size, total);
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
        var prefix = $"<{baseUrl}?";
        if (preservedParams.Count > 0)
        {
            var query = new StringBuilder(prefix);
            foreach (var (key, value) in preservedParams)
                query.Append(Uri.EscapeDataString(key)).Append('=').Append(Uri.EscapeDataString(value)).Append('&');
            prefix = query.ToString();
        }

        var links = new StringBuilder(2 * (prefix.Length + 40));
        AppendLink(0, "first");
        AppendLink(last, "last");
        if (page > 0)
            AppendLink(Math.Min(page - 1, last), "previous");
        if (page < last)
            AppendLink(page + 1, "next");
        return links.ToString();

        void AppendLink(long index, string relation)
        {
            if (links.Length > 0) links.Append(", ");
            links.Append(CultureInfo.InvariantCulture, $"{prefix}page={index}&size={size}>; rel=\"{relation}\"");
        }
    }
}
