using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private static async Task<IResult> GetReportAsync(HttpContext ctx, string name, DbSession db, CancellationToken ct)
    {
        await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        if (!ReportDefs.TryGetValue(name, out var report))
            throw ProblemException.NotFound("Relatório não encontrado.");

        var to = PlatformShared.SaoPauloThisMonth();
        var toParam = ctx.Request.Query["to"].ToString().Trim();
        if (toParam.Length > 0 && !PlatformShared.TryParseMonth(toParam, out to))
            throw ProblemException.Invalid("to", "Use AAAA-MM.");

        var from = PlatformShared.AddSaoPauloMonths(to, -11);
        var fromParam = ctx.Request.Query["from"].ToString().Trim();
        if (fromParam.Length > 0 && !PlatformShared.TryParseMonth(fromParam, out from))
            throw ProblemException.Invalid("from", "Use AAAA-MM.");

        if (from > to)
            throw ProblemException.Invalid("from", "O início vem antes do fim.");
        if (to - from > TimeSpan.FromDays(36 * 31))
            throw ProblemException.Invalid("from", "No máximo 36 meses.");

        var cols = report.Columns;
        var sums = new decimal[cols.Length];
        var rows = await db.ReadGlobalAsync(async (conn, tok) =>
        {
            object?[] args = report.Ranged ? [from, PlatformShared.AddSaoPauloMonths(to, 1)] : [];
            var list = new List<JsonObject>();
            await using var r = await conn.Sql(report.Sql).ExecuteReaderAsync(args, cancellationToken: tok);
            while (await r.ReadAsync(tok))
            {
                var rowObj = new JsonObject();
                for (var i = 0; i < cols.Length; i++)
                {
                    if (await r.IsDBNullAsync(i, tok))
                    {
                        rowObj[cols[i].Key] = null;
                        continue;
                    }

                    switch (cols[i].Kind)
                    {
                        case "money" or "percent":
                            var dec = Convert.ToDecimal(r.GetValue(i), CultureInfo.InvariantCulture);
                            sums[i] += dec;
                            rowObj[cols[i].Key] = PlatformShared.FormatMoney(dec);
                            break;
                        case "integer":
                            var num = Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
                            sums[i] += num;
                            rowObj[cols[i].Key] = num;
                            break;
                        case "instant":
                            var val = r.GetValue(i);
                            DateTimeOffset dto = val is DateTimeOffset d1
                                ? d1
                                : new DateTimeOffset(DateTime.SpecifyKind((DateTime)val, DateTimeKind.Utc));
                            rowObj[cols[i].Key] = PlatformShared.FormatInstant(dto);
                            break;
                        default:
                            rowObj[cols[i].Key] = Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
                            break;
                    }
                }
                list.Add(rowObj);
            }
            return list;
        }, ct);

        JsonObject? totals = null;
        if (report.Totals)
        {
            totals = new JsonObject();
            for (var i = 0; i < cols.Length; i++)
            {
                totals[cols[i].Key] = cols[i] switch
                {
                    { Kind: "money", Key: not "price" } => PlatformShared.FormatMoney(sums[i]),
                    { Kind: "integer", Key: not ("invoice" or "days") } => (long)sums[i],
                    _ => null
                };
            }
        }

        var isCsv = string.Equals(ctx.Request.Query["format"].ToString(), "csv", StringComparison.OrdinalIgnoreCase) ||
                    ctx.Request.Headers.Accept.ToString().Contains("text/csv", StringComparison.OrdinalIgnoreCase);

        if (isCsv)
        {
            var sb = new StringBuilder("\uFEFF");
            AppendCsvLine(sb, cols.Select(c => c.Label));
            foreach (var row in rows)
                AppendCsvLine(sb, cols.Select(c => FormatCsvCell(c.Kind, row[c.Key])));
            if (totals is not null)
            {
                totals[cols[0].Key] = "Total";
                AppendCsvLine(sb, cols.Select(c => FormatCsvCell(c.Kind, totals[c.Key])));
            }

            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"plataforma-{name}-{PlatformShared.SaoPauloToday():yyyy-MM-dd}.csv\"";
            return Results.Text(sb.ToString(), "text/csv; charset=utf-8");
        }

        var colsArr = new JsonArray();
        foreach (var c in cols)
        {
            colsArr.Add((JsonNode)new JsonObject
            {
                ["key"] = c.Key,
                ["label"] = c.Label,
                ["type"] = c.Kind
            });
        }

        var rowsArr = new JsonArray();
        foreach (var row in rows) rowsArr.Add((JsonNode)row);

        var response = new JsonObject
        {
            ["name"] = name,
            ["title"] = report.Title,
            ["columns"] = colsArr,
            ["rows"] = rowsArr,
            ["totals"] = totals,
            ["from"] = report.Ranged ? PlatformShared.MonthText(from) : null,
            ["to"] = report.Ranged ? PlatformShared.MonthText(to) : null
        };
        return PlatformShared.JsonOk(response);
    }

    private static string FormatCsvCell(string kind, JsonNode? value)
    {
        if (value is null) return string.Empty;
        if (value.GetValueKind() != JsonValueKind.String) return value.ToJsonString();
        var text = value.GetValue<string>();
        return kind switch
        {
            "money" or "percent" => text.Replace('.', ','),
            "month" when text.Length == 7 => text[5..] + "/" + text[..4],
            "instant" when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) =>
                PlatformShared.SaoPauloLocal(at).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture),
            _ => text
        };
    }

    private static void AppendCsvLine(StringBuilder sb, IEnumerable<string> values)
    {
        var first = true;
        foreach (var raw in values)
        {
            var v = NeutralizeCsvFormula(raw);
            if (v.IndexOfAny([';', '"', '\n', '\r']) >= 0)
                v = "\"" + v.Replace("\"", "\"\"") + "\"";
            if (!first) sb.Append(';');
            sb.Append(v);
            first = false;
        }
        sb.Append("\r\n");
    }

    // A spreadsheet may interpret untrusted text as a formula. Preserve signed numbers used in financial totals.
    private static string NeutralizeCsvFormula(string v)
    {
        if (v.Length == 0) return v;
        return v[0] switch
        {
            '=' or '@' or '\t' or '\r' => "'" + v,
            '+' or '-' when !IsPlainSignedNumber(v) => "'" + v,
            _ => v
        };
    }

    private static bool IsPlainSignedNumber(string s)
    {
        if (s.Length < 2) return false;
        var hasDigits = false;
        for (var i = 1; i < s.Length; i++)
        {
            var c = s[i];
            if (char.IsAsciiDigit(c)) hasDigits = true;
            else if (!(c is ',' or '.' || (c == '%' && i == s.Length - 1))) return false;
        }
        return hasDigits;
    }
}
