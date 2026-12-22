using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    private (int Skip, int Size) Paging(int total)
    {
        http.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);
        var size = int.TryParse(Query("size"), out var n) ? Math.Clamp(n, 1, 1000) : 50;
        var page = int.TryParse(Query("page"), out var p) ? Math.Clamp(p, 0, 1_000_000) : 0;
        return (size * page, size);
    }

    private IResult PageItems<T>(T[] items)
    {
        var (skip, size) = Paging(items.Length);
        return Results.Ok(items.Skip(skip).Take(size));
    }

    private async Task<T[]> QueryPageAsync<T>(IQueryable<T> query)
    {
        var (skip, size) = Paging(await query.CountAsync(Ct));
        return await query.Skip(skip).Take(size).ToArrayAsync(Ct);
    }
}
