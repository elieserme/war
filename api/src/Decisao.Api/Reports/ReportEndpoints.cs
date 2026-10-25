using System.Diagnostics;
using System.Globalization;
using System.Text;
using Decisao.Api.Auth;
using Decisao.Api.Core;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Reports;

/// <summary>
/// Reports (04 §12.2, 02 §17): the catalog of what the user may emit, and each report in
/// JSON, CSV or PDF from the same query.
/// </summary>
public sealed class ReportEndpoints : ApiEndpoint
{
    private const string Csv = "text/csv";
    private const string PdfType = "application/pdf";

    public sealed record Entry(string Id, string Title, string Description, string? Permission, string Orientation, List<Report.Param> Params,
        List<Report.Column> Columns, List<string> Formats);

    public sealed record Result(string Report, string Title, List<string> Filters, List<Report.Column> Columns, List<Report.Row> Rows,
        Report.Totals Totals, List<string> Notes, DateTimeOffset GeneratedAt);

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/v1/reports").WithTags("Reports");
        group.On<ReportEndpoints>("GET", "/", e => e.Catalog()).Produces<List<Entry>>();
        // The other query parameters are the filters of the report (params of its entry in the catalog)
        group.On<ReportEndpoints>("GET", "/{id}", e => e.Emit()).WithQuery("format").Produces<Result>()
            .Produces(StatusCodes.Status200OK, contentType: Csv).Produces(StatusCodes.Status200OK, contentType: PdfType)
            .ProducesNotFound();
    }

    private async Task<IResult> Catalog()
    {
        Current.RequireAuthenticated();
        var entries = new List<Entry>();
        foreach (var report in Reports.All)
        {
            if (await report.Allowed(Current))
            {
                entries.Add(new Entry(report.Id, report.Title, report.Description, report.Permission, report.Landscape ? "landscape" : "portrait",
                    report.Params, report.Columns, ["json", "csv", "pdf"]));
            }
        }
        return Core.Http.Json(entries);
    }

    private async Task<IResult> Emit()
    {
        Current.RequireAuthenticated();
        var id = Http.GetRouteValue("id")?.ToString();
        var report = Reports.All.FirstOrDefault(r => r.Id == id) ?? throw Problem.NotFound();
        if (!await report.Allowed(Current))
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: " + report.Permission);
        }
        var format = Format(Query("format"), Http.Request.Headers.Accept.ToString());
        var context = new Report.Context(Db, Current, Values(report, Http.Request.Query));
        var clock = Stopwatch.StartNew();
        var data = await report.Query(context);
        if (data.Rows.Count > Settings.ReportMaxRows)
        {
            throw new Problem(422, "report_too_large", "Relatório muito grande",
                $"O relatório passa de {Settings.ReportMaxRows} linhas; restrinja os filtros.");
        }
        var filters = Filters(context);
        var totals = TotalsOf(data);
        IResult response = format switch
        {
            "csv" => Download(Encoding.UTF8.GetBytes(ReportCsv.Of(report, data)), Csv + "; charset=UTF-8", report, context, "csv"),
            "pdf" => Download(await Service<ReportRenderer>().Pdf(report, data, totals, await Header(report, filters)), PdfType, report, context, "pdf"),
            _ => Core.Http.Json(new Result(report.Id, report.Title, filters, data.Columns, data.Rows, totals, data.Notes, Clock.Now())),
        };
        Service<ILogger<ReportEndpoints>>().LogInformation("Report {Report} ({Format}): {Rows} rows in {Ms} ms, tenant {Tenant}, user {User}",
            report.Id, format, data.Rows.Count, clock.ElapsedMilliseconds, CompanyId, UserId);
        return response;
    }

    private static string Format(string? format, string? accept)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            if (accept is not null && accept.Contains(PdfType))
            {
                return "pdf";
            }
            return accept is not null && accept.Contains(Csv) ? "csv" : "json";
        }
        return format is "json" or "csv" or "pdf" ? format : throw Problem.Validation("format", "Use json, csv ou pdf.");
    }

    /// <summary>
    /// The parameters by the catalog: defaults, types, allowed values; a period of
    /// dateFrom and dateTo of at most 366 days (04 §12.2)
    /// </summary>
    public static Dictionary<string, object> Values(Report report, IQueryCollection query)
    {
        var values = new Dictionary<string, object>();
        foreach (var param in report.Params)
        {
            var raw = query[param.Name].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = param.DefaultValue;
            }
            if (raw is null)
            {
                if (param.Required)
                {
                    throw Problem.Validation(param.Name, "Obrigatório.");
                }
                continue;
            }
            values[param.Name] = Parse(param, raw.Trim());
        }
        if (values.GetValueOrDefault("dateFrom") is DateOnly from && values.GetValueOrDefault("dateTo") is DateOnly to)
        {
            if (to < from)
            {
                throw Problem.Validation("dateTo", "A data final deve ser depois da inicial.");
            }
            if (to.DayNumber - from.DayNumber >= Report.MaxPeriodDays)
            {
                throw Problem.Validation("dateTo", $"O período é de no máximo {Report.MaxPeriodDays} dias.");
            }
        }
        return values;
    }

    private static object Parse(Report.Param param, string raw)
    {
        object? value = param.Type switch
        {
            Report.PDate => DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            Report.PMonth => DateOnly.TryParseExact(raw + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
                ? month : null,
            Report.PUuid => Guid.TryParse(raw, out var id) ? id : null,
            Report.PBoolean => raw switch { "true" => true, "false" => false, _ => null },
            Report.PDecimal => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) ? number : null,
            Report.PEnum => param.Values!.Contains(raw) ? raw : throw Problem.Validation(param.Name, "Use " + string.Join(", ", param.Values) + "."),
            _ => raw,
        };
        return value ?? throw Problem.Validation(param.Name, "Valor inválido.");
    }

    // The period first, then what the report added
    private static List<string> Filters(Report.Context context)
    {
        var filters = new List<string>();
        var from = context.Date("dateFrom");
        var to = context.Date("dateTo");
        if (from is not null || to is not null)
        {
            filters.Add($"Período: {(from is { } f ? ReportCsv.Day(f) : "…")} a {(to is { } t ? ReportCsv.Day(t) : "…")}");
        }
        filters.AddRange(context.Filters);
        return filters;
    }

    public static Report.Totals TotalsOf(Report.Data data)
    {
        var totals = new Report.Totals { ["count"] = (long)data.Rows.Count };
        foreach (var column in data.Columns.Where(c => c.Sum))
        {
            var sum = 0m;
            foreach (var row in data.Rows)
            {
                if (row.GetValueOrDefault(column.Key) is decimal or long)
                {
                    sum += Convert.ToDecimal(row[column.Key], CultureInfo.InvariantCulture);
                }
            }
            totals[column.Key] = column.Type == Report.Integer ? (object)(long)sum : sum;
        }
        return totals;
    }

    private async Task<ReportRenderer.Header> Header(Report report, List<string> filters)
    {
        var companyId = CompanyId;
        var company = await Db.Set<Company>().AsNoTracking().FirstAsync(c => c.Id == companyId);
        var user = await Db.Set<User>().AsNoTracking().Where(u => u.Id == UserId).Select(u => u.Name).FirstOrDefaultAsync();
        var name = string.IsNullOrWhiteSpace(company.TradeName) ? company.LegalName : company.TradeName;
        return new ReportRenderer.Header(name, ReportCsv.Cnpj(company.Id), await Service<Images>().Read(company.LogoPath), report.Title,
            string.Join(" · ", filters), Clock.Now(), user);
    }

    // curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission (02 §17.3)
    private IResult Download(byte[] body, string type, Report report, Report.Context context, string extension)
    {
        var from = context.Date("dateFrom");
        var to = context.Date("dateTo");
        var month = context.Month("month");
        var suffix = from is not null && to is not null ? $"{from:yyyy-MM-dd}-a-{to:yyyy-MM-dd}"
            : month is { } m ? $"{m:yyyy-MM}" : $"{Clock.Today():yyyy-MM-dd}";
        Http.Response.Headers.ContentDisposition = $"attachment; filename=\"{report.FileName}-{suffix}.{extension}\"";
        Http.Response.Headers.CacheControl = "no-store";
        return Results.Bytes(body, type);
    }
}
