using System.Globalization;
using Decisao.Core.Api.Features.Finance;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static ReportDataResponse BuildReport(ReportCatalogEntry def, ReportQueryResult result)
    {
        // A query may supply totals that cannot be derived by adding the visible rows.
        var totals = ComputeTotals(result.Columns, result.Rows);
        if (result.ExtraTotals is not null)
        {
            foreach (var (k, v) in result.ExtraTotals)
                totals[k] = v;
        }

        return new ReportDataResponse(
            def.Id,
            def.Title,
            DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            result.Columns,
            result.Rows,
            totals,
            result.Filters?.ToArray() ?? [],
            result.Notes?.ToArray() ?? []);
    }

    private static Dictionary<string, string> ComputeTotals(ReportColumnDef[] columns, Dictionary<string, string?>[] rows)
    {
        var totals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var col in columns)
        {
            if (!col.Total) continue;
            var sum = 0m;
            foreach (var row in rows)
            {
                if (row.TryGetValue(col.Key, out var raw) &&
                    decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var num))
                {
                    sum += num;
                }
            }
            totals[col.Key] = col.Kind switch
            {
                "quantity" => Math.Round(sum, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                "integer" => ((long)decimal.Truncate(sum)).ToString(CultureInfo.InvariantCulture),
                _ => FinanceLedgerService.Scale2(sum).ToString("0.00", CultureInfo.InvariantCulture)
            };
        }
        return totals;
    }
}
