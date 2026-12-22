using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Api.Commercial;

internal sealed partial class SalesReportService(CommercialContext context) : CommercialService(context)
{
    // SoldLine stores Net and Refunded after the sale's discounts and rounding. Never reprice from today's catalog.
    private const string ReportLines = """
        WITH remaining AS (
            SELECT s.id AS sale_id, s.number, s.issue_date, item.ordinality,
                   line->'Product' AS product, coalesce((line->>'Returned')::numeric, 0) AS returned,
                   (line->>'Net')::numeric - coalesce((line->>'Refunded')::numeric, 0) AS revenue,
                   (line->>'Stock')::boolean AS stock, (line->>'Cost')::numeric AS cost
            FROM sales.sale s
            CROSS JOIN LATERAL jsonb_array_elements(s.lines) WITH ORDINALITY AS item(line, ordinality)
            WHERE s.tenant_id = @tenant AND s.company_id = @company
              AND s.store_id = ANY(@stores)
              AND (@allSellers OR s.seller_id = @actor)
              AND (@seller IS NULL OR s.seller_id = @seller)
              AND s.status = 'completed' AND s.service_order_id IS NULL
              AND s.issue_date BETWEEN @start AND @endDate
              AND coalesce((line->>'Returned')::numeric, 0) < (line->'Product'->>'Quantity')::numeric
        )
        """;

    private sealed record ReportScope(DateOnly Start, DateOnly End, Guid? Store, Guid? Seller);

    private ReportScope ReportFilters()
    {
        Require("reports.sales");
        var (start, end) = Period();
        return new(start, end, Filter("storeId"), Filter("sellerId"));
    }

    private async Task<object[]> ReportParameters(ReportScope scope)
    {
        var visible = stores;
        if (scope.Store is Guid store) visible = visible.Where(x => x.Id == store);
        var ids = await visible.Select(x => x.Id).ToArrayAsync(Ct);
        return [
            new NpgsqlParameter("tenant", Tenant), new NpgsqlParameter("company", Company),
            new NpgsqlParameter("stores", ids),
            new NpgsqlParameter("allSellers", AllSellers), new NpgsqlParameter("actor", db.Scope.ActorId),
            new NpgsqlParameter("seller", NpgsqlDbType.Uuid) { Value = (object?)scope.Seller ?? DBNull.Value },
            new NpgsqlParameter("start", scope.Start), new NpgsqlParameter("endDate", scope.End)
        ];
    }
}
