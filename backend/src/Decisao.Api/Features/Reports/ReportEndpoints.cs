using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Decisao.Api.Common;
using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Json;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Security;
using Decisao.Api.Common.Settings;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using FastEndpoints;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Reports;

/// <summary>At most REPORT_MAX_CONCURRENT PDFs at once; the others wait up to REPORT_TIMEOUT_SECONDS</summary>
public sealed class ReportSlots(AppSettings settings)
{
    private readonly SemaphoreSlim permits = new(Math.Max(settings.ReportMaxConcurrent, 1));

    public async Task<IDisposable> Take(CancellationToken ct)
    {
        if (!await permits.WaitAsync(TimeSpan.FromSeconds(settings.ReportTimeoutSeconds), ct))
        {
            throw new Problem(503, "service_unavailable", "Serviço indisponível",
                "Muitos relatórios sendo gerados; tente de novo em instantes.").ToException();
        }
        return new Common.Security.SlotRelease(permits);
    }
}

/// <summary>
/// GET /v1/reports: the catalog of what the user may emit. The entries never change while the
/// API runs: each is serialized once and the answer joins the ones the caller may see.
/// </summary>
public sealed class ListReports : EndpointWithoutRequest<JsonArray>
{
    private static readonly (Report Report, byte[] Json)[] Entries = ReportCatalog.All
        .Select(report => (report, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Entry(report), JsonConventions.Options)))
        .ToArray();

    public override void Configure()
    {
        Get("/v1/reports");
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var response = HttpContext.Response;
        response.ContentType = "application/json; charset=utf-8";
        var body = response.BodyWriter;
        body.Write("["u8);
        var first = true;
        foreach (var (report, json) in Entries)
        {
            if (!report.Access.Allows(caller))
            {
                continue;
            }
            if (!first)
            {
                body.Write(","u8);
            }
            first = false;
            body.Write(json);
        }
        body.Write("]"u8);
        await body.FlushAsync(ct);
    }

    private static JsonObject Entry(Report report) => new()
    {
        ["id"] = report.Id,
        ["title"] = report.Title,
        ["description"] = report.Description,
        ["permission"] = report.Access.CashSession ? null : report.Access.Permission,
        ["orientation"] = report.Landscape ? "landscape" : "portrait",
        ["params"] = new JsonArray(report.Params.Select(p => (JsonNode)p.Json()).ToArray()),
        ["columns"] = new JsonArray(report.Columns.Select(c => (JsonNode)c.Json()).ToArray()),
        ["formats"] = new JsonArray("json", "csv", "pdf"),
    };
}

public sealed class ReportPath
{
    public string? ReportId { get; init; }
}

/// <summary>
/// GET /v1/reports/{id}: the report in JSON, CSV or PDF (?format=, else by Accept), all from
/// the same query (02 §17.1)
/// </summary>
public sealed class EmitReport(AppDbContext db, AppSettings settings, ReportSlots slots, IObjectStorage storage, ILogger<EmitReport> log)
    : Endpoint<ReportPath, JsonObject>
{
    public const int MaxPeriodDays = 366;

    public override void Configure()
    {
        Get("/v1/reports/{reportId}");
    }

    public override async Task HandleAsync(ReportPath path, CancellationToken ct)
    {
        var caller = await Resolve<Authenticator>().Caller();
        var tenant = caller.Company();
        var report = ReportCatalog.Find(path.ReportId ?? "") ?? throw Problem.NotFound().ToException();
        if (!report.Access.Allows(caller))
        {
            throw Problem.Forbidden("forbidden", "Permissão necessária: " + report.Access.Required).ToException();
        }
        var query = QueryParams.Of(HttpContext.Request);
        var format = FormatOf(query.Get("format"), HttpContext.Request.Headers.Accept.ToString());
        var values = Values(report, query);
        var clock = Stopwatch.StartNew();
        ReportData data;
        ReportContext context;
        await using (var reader = new SqlReader(db, settings.TenantSqlCheck))
        {
            await reader.Begin(ct);
            context = new ReportContext(reader, caller, report, values, ct);
            data = await report.Query(context);
        }
        if (data.Rows.Count > settings.ReportMaxRows)
        {
            throw new Problem(422, "report_too_large", "Relatório muito grande",
                $"O relatório passa de {settings.ReportMaxRows} linhas; restrinja os filtros.").ToException();
        }
        var filters = FiltersOf(context);
        var totals = TotalsOf(data);
        try
        {
            switch (format)
            {
                case "csv":
                    await Download(Encoding.UTF8.GetBytes(Csv(report, data)), "text/csv; charset=UTF-8", report, context, "csv", ct);
                    return;
                case "pdf":
                    var header = await PdfHeaderOf(caller, report, filters, ct);
                    byte[] body;
                    try
                    {
                        using (await slots.Take(ct))
                        {
                            body = ReportPdf.Render(report, data, totals, header);
                        }
                    }
                    catch (ProblemException)
                    {
                        HttpContext.Response.Headers.RetryAfter = "1";
                        throw;
                    }
                    await Download(body, "application/pdf", report, context, "pdf", ct);
                    return;
            }
            var totalsJson = new JsonObject();
            foreach (var t in totals)
            {
                totalsJson[t.Key] = Cells.Json(t.Value);
            }
            await Send.OkAsync(new JsonObject
            {
                ["report"] = report.Id,
                ["title"] = report.Title,
                ["filters"] = new JsonArray(filters.Select(f => (JsonNode)JsonValue.Create(f)).ToArray()),
                ["columns"] = new JsonArray(data.Columns.Select(c => (JsonNode)c.Json()).ToArray()),
                ["rows"] = new JsonArray(data.Rows.Select(r => (JsonNode)r.Json()).ToArray()),
                ["totals"] = totalsJson,
                ["notes"] = new JsonArray(data.Lines.Select(n => (JsonNode)JsonValue.Create(n)).ToArray()),
                ["generatedAt"] = JsonConventions.Instant(Clock.Now()),
            }, ct);
        }
        finally
        {
            log.LogInformation("Report {Report} ({Format}): {Rows} rows in {Elapsed} ms, tenant {Tenant}, user {User}",
                report.Id, format, data.Rows.Count, clock.ElapsedMilliseconds, tenant, caller.UserId);
        }
    }

    private static string FormatOf(string? given, string accept)
    {
        var format = given?.Trim();
        if (string.IsNullOrEmpty(format))
        {
            return accept.Contains("application/pdf") ? "pdf" : accept.Contains("text/csv") ? "csv" : "json";
        }
        return format is "json" or "csv" or "pdf" ? format : throw Problem.Invalid("format", "Use json, csv ou pdf.").ToException();
    }

    /// <summary>The parameters by the catalog: defaults, types, allowed values; a period of dateFrom and dateTo of at most 366 days (04 §12.2)</summary>
    private static Dictionary<string, object> Values(Report report, QueryParams query)
    {
        var values = new Dictionary<string, object>();
        foreach (var param in report.Params)
        {
            var raw = (query.Get(param.Name) ?? "").Trim();
            if (raw.Length == 0 && param.Default is not null)
            {
                raw = param.Default;
            }
            if (raw.Length == 0)
            {
                if (param.Required)
                {
                    throw Problem.Invalid(param.Name, "Obrigatório.").ToException();
                }
                continue;
            }
            var invalid = Problem.Invalid(param.Name, "Valor inválido.").ToException();
            switch (param.Kind)
            {
                case ParamKind.Date or ParamKind.Month:
                    var text = param.Kind == ParamKind.Month ? raw + "-01" : raw;
                    values[param.Name] = DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                        ? day
                        : throw invalid;
                    break;
                case ParamKind.Uuid:
                    values[param.Name] = raw.Length == 36 && Guid.TryParse(raw, out var id) ? id : throw invalid;
                    break;
                case ParamKind.Boolean:
                    values[param.Name] = raw switch { "true" => true, "false" => false, _ => throw invalid };
                    break;
                case ParamKind.Decimal:
                    values[param.Name] = JsonConventions.ParseDecimal(raw) ?? throw invalid;
                    break;
                case ParamKind.Enum:
                    var allowed = param.Values ?? [];
                    values[param.Name] = allowed.Contains(raw)
                        ? raw
                        : throw Problem.Invalid(param.Name, "Use " + string.Join(", ", allowed) + ".").ToException();
                    break;
            }
        }
        if (values.GetValueOrDefault("dateFrom") is DateOnly from && values.GetValueOrDefault("dateTo") is DateOnly to)
        {
            if (to < from)
            {
                throw Problem.Invalid("dateTo", "A data final deve ser depois da inicial.").ToException();
            }
            if (to.DayNumber - from.DayNumber >= MaxPeriodDays)
            {
                throw Problem.Invalid("dateTo", $"O período é de no máximo {MaxPeriodDays} dias.").ToException();
            }
        }
        return values;
    }

    /// <summary>The period first, then what the report added</summary>
    private static List<string> FiltersOf(ReportContext c)
    {
        var filters = new List<string>();
        DateOnly? from = c.Date("dateFrom"), to = c.Date("dateTo");
        if (from is not null || to is not null)
        {
            static string Show(DateOnly? d) => d is { } day ? Cells.Day(day) : "…";
            filters.Add($"Período: {Show(from)} a {Show(to)}");
        }
        filters.AddRange(c.Filters);
        return filters;
    }

    public static List<Total> TotalsOf(ReportData data)
    {
        var totals = new List<Total> { new("count", (long)data.Rows.Count) };
        foreach (var column in data.Columns.Where(c => c.Sum))
        {
            var sum = 0m;
            foreach (var row in data.Rows)
            {
                if (Cells.Number(row[column.Key], out var n))
                {
                    sum += n;
                }
            }
            totals.Add(new(column.Key, column.Kind == ColumnKind.Integer ? (long)decimal.Truncate(sum) : sum));
        }
        return totals;
    }

    /// <summary>The CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, CRLF</summary>
    private static string Csv(Report report, ReportData data)
    {
        var out_ = Common.Http.Csv.Start();
        void Line(IEnumerable<string> values) => Common.Http.Csv.Line(out_, values);
        var grouped = report.Group is not null;
        Line((grouped ? [report.Group!] : Array.Empty<string>()).Concat(data.Columns.Select(c => c.Label)));
        foreach (var row in data.Rows)
        {
            Line((grouped ? [Cells.Text(row["group"])] : Array.Empty<string>()).Concat(data.Columns.Select(c => Cells.Text(row[c.Key]))));
        }
        return out_.ToString();
    }

    private async Task<PdfHeader> PdfHeaderOf(Caller caller, Report report, List<string> filters, CancellationToken ct)
    {
        var company = await db.Companies.AsNoTracking().Where(c => c.Id == caller.CompanyId)
            .Select(c => new { c.Id, c.LegalName, c.TradeName, c.LogoPath }).FirstAsync(ct);
        var user = await db.CustomUsers.Where(u => u.Id == caller.UserId).Select(u => u.Name).FirstOrDefaultAsync(ct);
        var name = string.IsNullOrWhiteSpace(company.TradeName) ? company.LegalName : company.TradeName;
        byte[]? logo = null;
        if (company.LogoPath is { } path)
        {
            try
            {
                logo = await storage.Read(path, ct);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "Could not read the logo {Path}", path);
            }
        }
        return new PdfHeader(name, Cells.Cnpj(company.Id), logo, report.Title, string.Join(" · ", filters), Clock.Now(), user);
    }

    /// <summary>curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission (02 §17.3)</summary>
    private async Task Download(byte[] body, string contentType, Report report, ReportContext c, string extension, CancellationToken ct)
    {
        DateOnly? from = c.Date("dateFrom"), to = c.Date("dateTo"), month = c.Date("month");
        var suffix = from is { } f && to is { } t ? $"{f:yyyy-MM-dd}-a-{t:yyyy-MM-dd}"
            : month is { } m ? $"{m:yyyy-MM}"
            : $"{Clock.Today():yyyy-MM-dd}";
        var response = HttpContext.Response;
        response.StatusCode = 200;
        response.ContentType = contentType;
        response.Headers.ContentDisposition = $"attachment; filename=\"{report.FileName}-{suffix}.{extension}\"";
        response.Headers.CacheControl = "no-store";
        await response.Body.WriteAsync(body, ct);
    }
}
