using System.Text;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    public static byte[] RenderCsv(ReportDataResponse report)
    {
        // Spreadsheet clients expect a UTF-8 BOM, semicolon separators and CRLF records.
        var csv = new StringBuilder().Append('\uFEFF');
        for (var i = 0; i < report.Columns.Length; i++)
        {
            if (i > 0) csv.Append(';');
            csv.Append(EscapeCsv(report.Columns[i].Label));
        }
        csv.Append("\r\n");

        foreach (var row in report.Rows)
        {
            for (var i = 0; i < report.Columns.Length; i++)
            {
                if (i > 0) csv.Append(';');
                var column = report.Columns[i];
                row.TryGetValue(column.Key, out var raw);
                csv.Append(EscapeCsv(Cells.FormatCsvCell(raw, column.Kind)));
            }
            csv.Append("\r\n");
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }

    private static string EscapeCsv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        return value;
    }
}
