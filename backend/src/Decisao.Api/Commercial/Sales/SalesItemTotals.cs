using System.Text;
using System.Globalization;
using ClosedXML.Excel;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Decisao.Api.Commercial;

internal sealed partial class SalesService
{
    private sealed record ItemTotals(int SaleCount, string NetSales, string? AverageTicket,
        string? GrossProfit, string? GrossMargin);

    private sealed record Metric(string Key, string Label, string Type, bool Sum = false);
    private sealed record ReportFilter(string Name, string Label, string Type, bool Required,
        string? DefaultValue = null, string[]? Values = null);
    private static readonly Metric[] BasicMetrics = [
        new("saleCount", "Vendas", "integer"),
        new("netSales", "Vendas líquidas", "money"),
        new("averageTicket", "Ticket médio", "money")
    ];
    private static readonly Metric[] CostMetrics = [
        new("grossProfit", "Lucro bruto", "money"),
        new("grossMargin", "Margem bruta", "percent")
    ];

    /// <summary>Describes available sales report fields for client selection.</summary>
    internal IResult ReportCatalog()
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!can("reports.sales")) return Results.Ok(Array.Empty<object>());
        return Results.Ok(new[] { new {
            id = "sales-item-totals", title = "Resumo de vendas",
            description = "Escolha indicadores, período e loja para analisar vendas líquidas de itens.",
            permission = "reports.sales", orientation = "portrait", privateVersions = true,
            formats = new[] { "json", "csv", "pdf", "xlsx" },
            columns = can("products.view_cost") ? BasicMetrics.Concat(CostMetrics) : BasicMetrics,
            @params = new ReportFilter[] {
                new("dateFrom", "De", "date", true),
                new("dateTo", "Até", "date", true),
                new("storeId", "Loja", "uuid", false),
                new("groupBy", "Agrupar por", "enum", true, "none", ["none", "day", "month"])
            }
        } });
    }

    /// <summary>Computes sales item totals under the requested visibility and grouping rules.</summary>
    internal async Task<IResult> SalesItemTotals()
    {
        var scope = ReportFilters();
        var format = Query("format") ?? "json";
        if (format is not ("json" or "csv" or "xlsx" or "pdf")) throw Invalid("format");
        if (Query("profit") is string flag && flag is not ("true" or "false")) throw Invalid("profit");
        var basic = BasicMetrics.Select(m => m.Key).ToArray();
        var restricted = CostMetrics.Select(m => m.Key).ToArray();
        string[] catalog = [.. basic, .. restricted];
        var columns = Query("columns")?.Split(',');
        if (columns != null && (columns.Length > catalog.Length || columns.Distinct().Count() != columns.Length
            || columns.Except(catalog).Any() || http.Request.Query["columns"].Count != 1)) throw Invalid("columns");
        var profit = Query("profit") == "true" || columns?.Intersect(restricted).Any() == true;
        if (profit) Require("products.view_cost");

        var grouping = Query("groupBy") ?? "none";
        if (grouping is not ("none" or "day" or "month") || http.Request.Query["groupBy"].Count > 1)
            throw Invalid("groupBy");
        const string sql = ReportLines + """
            SELECT CASE @grouping WHEN 'day' THEN issue_date
                         WHEN 'month' THEN date_trunc('month', issue_date::timestamp)::date
                         ELSE @start END AS "Period",
                   count(DISTINCT sale_id)::int AS "Count", sum(revenue) AS "Net",
                   sum(CASE WHEN @profit AND stock AND cost IS NOT NULL
                       THEN round((product->>'BaseQuantity')::numeric * cost, 2)
                          - round(returned * (product->>'Factor')::numeric * cost, 2)
                       ELSE 0 END) AS "Cost",
                   bool_or(@profit AND stock AND cost IS NULL) AS "MissingCost"
            FROM remaining
            GROUP BY 1 ORDER BY 1 LIMIT 367
            """;
        var parameters = await ReportParameters(scope);
        var groups = await db.Database.SqlQueryRaw<SalesAggregate>(sql,
            [.. parameters, new NpgsqlParameter("grouping", grouping), new NpgsqlParameter("profit", profit)])
            .ToArrayAsync(Ct);
        if (groups.Any(g => g.MissingCost)) throw Problem(409, "cost_unavailable");
        if (groups.Length > 366) throw Problem(422, "report_group_limit");
        var result = Calculate(groups.Sum(g => g.Count), groups.Sum(g => g.Net), groups.Sum(g => g.Cost), profit);
        http.Response.Headers.CacheControl = "no-store";
        if (format == "json" && columns == null && grouping == "none") return Results.Ok(result);
        columns ??= profit ? catalog : basic;
        var fields = SalesFields(result);
        if (grouping != "none")
        {
            var buckets = groups.Select(pair => new SalesPeriod(
                pair.Period.ToString(grouping == "day" ? "yyyy-MM-dd" : "yyyy-MM", CultureInfo.InvariantCulture),
                Calculate(pair.Count, pair.Net, pair.Cost, profit))).ToList();
            return PeriodReport(format, columns, buckets, result);
        }
        if (format == "json") return Results.Ok(SalesProjection(result, columns));
        var rows = columns.Select(key => fields[key]).ToList();
        if (format is "xlsx" or "pdf")
        {
            var (start, end) = financeService.Period();
            var range = $"{start:dd/MM/yyyy} - {end:dd/MM/yyyy}";
            return format == "pdf" ? TotalsPdf(rows, range) : TotalsWorkbook(rows, range);
        }
        var header = string.Join(",", columns);
        var values = string.Join(",", rows.Select(row => row.Value));
        return Results.File(Encoding.UTF8.GetBytes($"{header}\r\n{values}\r\n"), "text/csv", "sales-item-totals.csv");
    }

    /// <summary>Renders the selected totals and reporting range as a PDF.</summary>
    private static IResult TotalsPdf(List<(string Label, string? Value, string Pattern)> rows, string range)
    {
        using var document = new PdfDocumentBuilder();
        // Standard 14 fonts support a limited character set. Only render fixed ASCII labels and numbers.
        var bold = document.AddStandard14Font(Standard14Font.HelveticaBold);
        var normal = document.AddStandard14Font(Standard14Font.Helvetica);
        var page = document.AddPage(595, 842);
        page.SetTextAndFillColor(12, 93, 92);
        page.AddText("DECISAO.NET     /     COMERCIAL", 10, new(48, 782), bold);
        page.SetTextAndFillColor(25, 46, 63);
        page.AddText("Resumo de vendas", 26, new(48, 733), bold);
        page.AddText(range, 12, new(48, 705), normal);
        for (int i = 0; i < rows.Count; i++)
        {
            int y = 629 - i * 48;
            page.DrawLine(new(48, y + 30), new(547, y + 30), 0.4);
            page.AddText(rows[i].Label, 12, new(48, y), normal);
            page.AddText(rows[i].Value ?? "-", 13, new(330, y), bold);
        }
        return Results.File(document.Build(), "application/pdf", "sales-item-totals.pdf");
    }

    /// <summary>Writes the selected totals and their number formats to a spreadsheet.</summary>
    private static IResult TotalsWorkbook(List<(string Label, string? Value, string Pattern)> rows, string range)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Vendas");
        sheet.Column(1).Width = 35;
        sheet.Column(2).Width = 26;
        sheet.Cell(1, 1).Value = "Resumo de vendas";
        sheet.Cell(1, 2).Value = range;
        var heading = sheet.Range("A1:B1");
        heading.Style.Font.Bold = true;
        heading.Style.Font.FontColor = XLColor.White;
        heading.Style.Fill.BackgroundColor = XLColor.FromHtml("#0C5D5C");
        sheet.Row(1).Height = 26;
        for (int i = 0; i < rows.Count; i++)
        {
            sheet.Cell(i + 2, 1).Value = rows[i].Label;
            if (rows[i].Value is not string value) continue;
            var cell = sheet.Cell(i + 2, 2);
            cell.Value = double.Parse(value, CultureInfo.InvariantCulture);
            cell.Style.NumberFormat.Format = rows[i].Pattern;
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return Results.File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "sales-item-totals.xlsx");
    }
}
