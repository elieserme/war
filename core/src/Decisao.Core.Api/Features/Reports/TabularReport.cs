using System.Globalization;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Reports;

public sealed record TabularReport(string Title, bool Landscape, string Company, bool Logo, string Footer,
    string[] Labels, bool[] Numeric, string[][] Rows, string[] Totals, string[] Filters, string[] Notes)
{
    public static async Task WriteAsync(Stream output, ReportDataResponse report, bool landscape,
        PdfCompanyHeader company, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = string.IsNullOrWhiteSpace(company.Cnpj)
            ? company.CompanyName : $"{company.CompanyName} — CNPJ {Cells.Cnpj(company.Cnpj)}";
        var time = DateTimeOffset.Parse(report.GeneratedAt, CultureInfo.InvariantCulture)
            .ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        var footer = $"Emitido em {time}" + (string.IsNullOrWhiteSpace(company.EmittedBy) ? "" : $" por {company.EmittedBy}");
        var data = new TabularReport(report.Title, landscape, name, company.LogoBytes is { Length: > 0 }, footer,
            report.Columns.Select(c => c.Label).ToArray(),
            report.Columns.Select(c => c.Kind is "money" or "quantity" or "integer" or "percent").ToArray(),
            report.Rows.Select(row => report.Columns.Select(c =>
                Cells.FormatStringCell(row.GetValueOrDefault(c.Key), c.Kind)).ToArray()).ToArray(),
            report.Columns.Select(c => report.Totals.TryGetValue(c.Key, out var total)
                ? Cells.FormatStringCell(total, c.Kind) : "").ToArray(), report.Filters, report.Notes);

#if QUESTPDF
        await QuestReport.WriteAsync(output, data, company.LogoBytes, ct);
#else
        await Typst.WriteAsync(output, "report.typ", data, AppJsonContext.Default.TabularReport, company.LogoBytes, ct);
#endif
    }
}
