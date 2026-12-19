using System.Text;
using System.Globalization;
using ClosedXML.Excel;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using Microsoft.EntityFrameworkCore;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class CatalogService
{
    private sealed record ItemTotals(int SaleCount, string NetSales, string? AverageTicket,
        string? GrossProfit, string? GrossMargin);

    internal async Task<IResult> SalesItemTotals()
    {
        var sales = ReportSales();
        var format = Query("format") ?? "json";
        if (format is not ("json" or "csv" or "xlsx" or "pdf")) throw Invalid("format");
        if (Query("profit") is string flag && flag is not ("true" or "false")) throw Invalid("profit");
        var profit = Query("profit") == "true";
        if (profit) Require("products.view_cost");

        decimal net = 0, cost = 0;
        var count = 0;
        // Read each sale once. Payments never multiply the item rows.
        await foreach (var json in sales.Select(x => x.Lines).AsAsyncEnumerable().WithCancellation(Ct))
        {
            var remaining = false;
            foreach (var line in Parse<SoldLine>(json))
            {
                if (line.Returned >= line.Product.Quantity) continue;
                remaining = true;
                net += line.Net - line.Refunded;
                if (profit && line.Stock)
                {
                    if (line.Cost == null) throw Problem(409, "cost_unavailable");
                    cost += Cents(line.Product.BaseQuantity * line.Cost.Value)
                        - Cents(line.Returned * line.Product.Factor * line.Cost.Value);
                }
            }
            if (remaining) count++;
        }
        var result = new ItemTotals(count, Money(net), count == 0 ? null : Money(Cents(net / count)),
            profit ? Money(net - cost) : null, profit && net != 0 ? Qty(100 * (net - cost) / net) : null);
        http.Response.Headers.CacheControl = "no-store";
        if (format == "json") return Results.Ok(result);
        if (format is "xlsx" or "pdf")
        {
            var (start, end) = Period();
            var rows = new List<(string Label, string? Value)>
            {
                ("Vendas", result.SaleCount.ToString(CultureInfo.InvariantCulture)),
                ("Total dos itens (R$)", result.NetSales),
                ("Valor por venda (R$)", result.AverageTicket)
            };
            if (profit)
            {
                rows.Add(("Lucro bruto (R$)", result.GrossProfit));
                rows.Add(("Margem bruta (%)", result.GrossMargin));
            }
            var range = $"{start:dd/MM/yyyy} - {end:dd/MM/yyyy}";
            return format == "pdf" ? TotalsPdf(rows, range) : TotalsWorkbook(rows, range);
        }
        var header = "saleCount,netSales,averageTicket" + (profit ? ",grossProfit,grossMargin" : "");
        var values = $"{result.SaleCount},{result.NetSales},{result.AverageTicket}" +
            (profit ? $",{result.GrossProfit},{result.GrossMargin}" : "");
        return Results.File(Encoding.UTF8.GetBytes($"{header}\r\n{values}\r\n"), "text/csv", "sales-item-totals.csv");
    }

    private static IResult TotalsPdf(List<(string Label, string? Value)> rows, string range)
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

    private static IResult TotalsWorkbook(List<(string Label, string? Value)> rows, string range)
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
            cell.Style.NumberFormat.Format = i == 0 ? "0" : i == 4 ? "0.0000" : "#,##0.00";
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return Results.File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "sales-item-totals.xlsx");
    }
}
