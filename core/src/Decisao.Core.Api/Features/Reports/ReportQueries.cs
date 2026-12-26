using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private sealed record ReportQueryResult(
        ReportColumnDef[] Columns,
        Dictionary<string, string?>[] Rows,
        List<string>? Filters = null,
        List<string>? Notes = null,
        Dictionary<string, string>? ExtraTotals = null);

    private static async Task<ReportQueryResult> ExecuteReportQueryAsync(
        NpgsqlConnection conn,
        CallerContext caller,
        ReportCatalogEntry def,
        IQueryCollection query,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var periodFilter = $"Período: {Cells.Day(from)} a {Cells.Day(to)}";
        return def.Id switch
        {
            "price-list" => await QueryPriceListAsync(conn, caller, def.Columns, query, ct),
            "stock-position" => new(def.Columns, await QueryStockPositionAsync(conn, caller, query, ct)),
            "stock-valuation" => new(def.Columns, await QueryStockValuationAsync(conn, caller, query, ct)),
            "stock-movements" => Wrap(await QueryStockMovementsAsync(conn, caller, def.Columns, query, from, to, ct), [periodFilter]),
            "low-stock" => new(def.Columns, await QueryLowStockAsync(conn, caller, query, ct)),
            "inventory-count-sheet" => new(def.Columns, await QueryInventoryCountSheetAsync(conn, caller, query, ct)),
            "abc-curve" => await QueryAbcCurveAsync(conn, caller, def.Columns, query, from, to, ct),
            "sales" => Wrap(await QuerySalesAsync(conn, caller, def.Columns, query, from, to, ct), [periodFilter]),
            "sales-orders" => new(def.Columns, await QuerySalesOrdersAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "commissions" => new(def.Columns, await QueryCommissionsAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "service-orders" => new(def.Columns, await QueryServiceOrdersAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "financial-titles" => new(def.Columns, await QueryFinancialTitlesAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "cash-flow" => new(def.Columns, await QueryCashFlowAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "dre" => await QueryDreAsync(conn, caller, def.Columns, query, from, to, ct),
            "aging" => new(def.Columns, await QueryAgingAsync(conn, caller, query, ct)),
            "cash-session" => await QueryCashSessionAsync(conn, caller, def.Columns, query, ct),
            "sales-by-period" => new(def.Columns, await QueryLegacySalesByPeriodAsync(conn, caller, from, to, ct), [periodFilter]),
            "financial-installments" => new(def.Columns, await QueryLegacyFinancialInstallmentsAsync(conn, caller, from, to, ct), [periodFilter]),
            "dre-summary" => new(def.Columns, await QueryLegacyDreSummaryAsync(conn, caller, from, to, ct), [periodFilter]),
            _ => new(def.Columns, [])
        };
    }

    private static ReportQueryResult Wrap((ReportColumnDef[] Cols, Dictionary<string, string?>[] Rows) tuple, List<string> filters) =>
        new(tuple.Cols, tuple.Rows, filters);
}
