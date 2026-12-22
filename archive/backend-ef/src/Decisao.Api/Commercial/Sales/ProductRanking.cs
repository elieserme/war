using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class SalesReportService
{
    private sealed record RankedProduct(int Total, Guid? ProductId, string? Name, decimal? Units, decimal? Amount);

    internal async Task<IResult> ProductRanking()
    {
        var parameters = await ReportParameters(ReportFilters());
        var (skip, size) = Paging();
        // Last remaining line supplies the historical name. Keep the count even when the page is empty.
        const string sql = ReportLines + """
            , ranked AS (
                SELECT DISTINCT ON (product_id) product_id, product->>'Name' AS name,
                       sum((product->>'BaseQuantity')::numeric - returned * (product->>'Factor')::numeric)
                           OVER (PARTITION BY product_id) AS units,
                       sum(revenue) OVER (PARTITION BY product_id) AS amount
                FROM (SELECT *, (product->>'ProductId')::uuid AS product_id FROM remaining) AS lines
                ORDER BY product_id, number DESC, ordinality DESC
            ), page AS (
                SELECT * FROM ranked ORDER BY units DESC, product_id LIMIT @size OFFSET @skip
            )
            SELECT totals.n AS "Total", p.product_id AS "ProductId", p.name AS "Name",
                   p.units AS "Units", p.amount AS "Amount"
            FROM (SELECT count(*)::int AS n FROM ranked) totals LEFT JOIN page p ON true
            ORDER BY p.units DESC, p.product_id
            """;
        var page = await db.Database.SqlQueryRaw<RankedProduct>(sql,
            [.. parameters, new NpgsqlParameter("size", size), new NpgsqlParameter("skip", skip)]).ToArrayAsync(Ct);
        SetTotal(page[0].Total);
        return Results.Ok(page.Where(x => x.ProductId.HasValue).Select(x => new
        {
            x.ProductId, x.Name, baseQuantity = Qty(x.Units!.Value), total = Money(x.Amount!.Value)
        }));
    }
}
