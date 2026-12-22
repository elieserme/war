using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal abstract partial class CommercialService
{
    protected void SetTotal(int total) =>
        http.Response.Headers["X-Total-Count"] = total.ToString(CultureInfo.InvariantCulture);

    protected (int Skip, int Size) Paging()
    {
        var size = int.TryParse(Query("size"), out var n) ? Math.Clamp(n, 1, 1000) : 50;
        var page = int.TryParse(Query("page"), out var p) ? Math.Clamp(p, 0, 1_000_000) : 0;
        return (size * page, size);
    }

    protected IResult PageItems<T>(T[] items)
    {
        SetTotal(items.Length);
        var (skip, size) = Paging();
        return Results.Ok(items.Skip(skip).Take(size));
    }

    protected async Task<T[]> QueryPageAsync<T>(IQueryable<T> query)
    {
        SetTotal(await query.CountAsync(Ct));
        var (skip, size) = Paging();
        return await query.Skip(skip).Take(size).ToArrayAsync(Ct);
    }
}
