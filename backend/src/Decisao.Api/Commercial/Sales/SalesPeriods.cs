using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using UglyToad.PdfPig.Writer;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using static Decisao.Infrastructure.StockWire;

namespace Decisao.Api.Commercial;

internal sealed partial class SalesService
{
    private sealed class SalesAggregate
    {
        private decimal net, cost;
        private int count;

        /// <summary>Accumulates revenue and expense without averaging line margins.</summary>
        public void Add(decimal revenue, decimal expense)
        {
            net += revenue;
            cost += expense;
            count++;
        }

        /// <summary>Derives aggregate measures and hides profit when cost access is absent.</summary>
        public ItemTotals Calculate(bool profit) => new(count, Money(net),
            count == 0 ? null : Money(Cents(net / count)), profit ? Money(net - cost) : null,
            profit && net != 0 ? Qty(100 * (net - cost) / net) : null);
    }

    private sealed record SalesPeriod(string Period, ItemTotals Totals);

    /// <summary>Associates each sales measure with its label, value and format.</summary>
    private static Dictionary<string, (string Label, string? Value, string Pattern)> SalesFields(ItemTotals result) =>
        new()
        {
            ["saleCount"] = ("Vendas", result.SaleCount.ToString(CultureInfo.InvariantCulture), "0"),
            ["netSales"] = ("Total dos itens (R$)", result.NetSales, "#,##0.00"),
            ["averageTicket"] = ("Valor por venda (R$)", result.AverageTicket, "#,##0.00"),
            ["grossProfit"] = ("Lucro bruto (R$)", result.GrossProfit, "#,##0.00"),
            ["grossMargin"] = ("Margem bruta (%)", result.GrossMargin, "0.0000")
        };

    /// <summary>Projects only the requested report columns.</summary>
    private static Dictionary<string, object?> SalesProjection(ItemTotals totals, string[] columns)
    {
        var fields = SalesFields(totals);
        return columns.ToDictionary(key => key, key => key == "saleCount" ? (object?)totals.SaleCount : fields[key].Value);
    }

    /// <summary>Renders period groups and the overall total in the requested format.</summary>
    private IResult PeriodReport(string format, string[] columns, List<SalesPeriod> groups, ItemTotals total)
    {
        if (format == "json") return Results.Ok(new {
            totals = SalesProjection(total, columns),
            groups = groups.Select(g => new { g.Period, values = SalesProjection(g.Totals, columns) })
        });
        groups.Add(new("Total", total));
        var rows = groups.Select(group => {
            var fields = SalesFields(group.Totals);
            return (group.Period, Cells: columns.Select(key => fields[key]).ToArray());
        }).ToArray();
        if (format == "csv")
        {
            var text = new StringBuilder("period,").AppendJoin(',', columns).Append("\r\n");
            foreach (var row in rows)
                text.Append(row.Period).Append(',').AppendJoin(',', row.Cells.Select(c => c.Value)).Append("\r\n");
            return Results.File(Encoding.UTF8.GetBytes(text.ToString()), "text/csv", "sales-periods.csv");
        }
        if (format == "xlsx")
        {
            using var book = new XLWorkbook();
            var sheet = book.Worksheets.Add("Vendas");
            sheet.Cell(1, 1).Value = "Período";
            for (var j = 0; j < columns.Length; j++)
                sheet.Cell(1, j + 2).Value = rows[0].Cells[j].Label;
            for (var i = 0; i < rows.Length; i++)
            {
                sheet.Cell(i + 2, 1).Value = rows[i].Period;
                for (var j = 0; j < columns.Length; j++)
                {
                    var field = rows[i].Cells[j];
                    if (field.Value == null) continue;
                    var cell = sheet.Cell(i + 2, j + 2);
                    cell.Value = double.Parse(field.Value, CultureInfo.InvariantCulture);
                    cell.Style.NumberFormat.Format = field.Pattern;
                }
            }
            sheet.Columns(1, columns.Length + 1).Width = 24;
            var heading = sheet.Range(1, 1, 1, columns.Length + 1).Style;
            heading.Fill.BackgroundColor = XLColor.FromHtml("#0C5D5C");
            heading.Font.FontColor = XLColor.White;
            sheet.Row(rows.Length + 1).Style.Font.Bold = true;
            sheet.SheetView.FreezeRows(1);
            using var stream = new MemoryStream();
            book.SaveAs(stream);
            return Results.File(stream.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "sales-periods.xlsx");
        }

        using var document = new PdfDocumentBuilder();
        var bold = document.AddStandard14Font(Standard14Font.HelveticaBold);
        var normal = document.AddStandard14Font(Standard14Font.Helvetica);
        var (start, end) = financeService.Period();
        int number = 0;
        foreach (var chunk in rows.Chunk(19))
        {
            var page = document.AddPage(842, 595);
            page.SetTextAndFillColor(12, 93, 92);
            page.AddText("Vendas por periodo", 19, new(32, 544), bold);
            page.AddText($"{start:dd/MM/yyyy} - {end:dd/MM/yyyy}     /     {++number}", 11, new(600, 544), normal);
            page.AddText("Periodo", 10, new(32, 498), bold);
            for (var j = 0; j < columns.Length; j++)
                page.AddText(rows[0].Cells[j].Label, 10, new(136 + j * 136, 498), bold);
            page.SetTextAndFillColor(25, 46, 63);
            var y = 474;
            foreach (var row in chunk)
            {
                var font = row.Period == "Total" ? bold : normal;
                page.DrawLine(new(32, y + 15), new(810, y + 15), 0.3);
                page.AddText(row.Period, 10, new(32, y), font);
                for (var j = 0; j < columns.Length; j++)
                    page.AddText(row.Cells[j].Value ?? "-", 10, new(136 + j * 136, y), font);
                y -= 23;
            }
        }
        return Results.File(document.Build(), "application/pdf", "sales-periods.pdf");
    }
}
