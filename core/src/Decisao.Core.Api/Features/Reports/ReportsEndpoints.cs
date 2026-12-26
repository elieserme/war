using System.Buffers;
using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    public static void MapReportsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/reports").WithTags("Reports");

        group.MapGet("", async (HttpContext ctx, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            if (caller.Access.Owner)
                return (IResult)FullCatalog;

            var buf = new ArrayBufferWriter<byte>(8192);
            buf.GetSpan(1)[0] = (byte)'[';
            buf.Advance(1);
            var written = 0;
            for (var i = 0; i < Catalog.Length; i++)
            {
                if (!CanAccessReport(caller, Catalog[i])) continue;
                if (written > 0)
                {
                    buf.GetSpan(1)[0] = (byte)',';
                    buf.Advance(1);
                }
                var entry = CatalogEntryBytes[i];
                entry.CopyTo(buf.GetSpan(entry.Length));
                buf.Advance(entry.Length);
                written++;
            }
            buf.GetSpan(1)[0] = (byte)']';
            buf.Advance(1);
            return Results.Bytes(buf.WrittenMemory, "application/json; charset=utf-8");
        }).WithSummary("List available reports filtered by caller permissions");

        group.MapGet("/{reportId}", RunReportAsync)
            .WithSummary("Execute a report in JSON, CSV, or PDF");
    }

    private static async Task<IResult> RunReportAsync(HttpContext ctx, string reportId, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var def = FindReportDefinition(reportId) ?? throw ProblemException.NotFound("Relatório não encontrado.");
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        RequireReportAccess(caller, def);

        ctx.Response.Headers.CacheControl = "no-store";

        var query = ctx.Request.Query;
        var format = ResolveFormat(query["format"].FirstOrDefault(), ctx.Request.Headers.Accept.FirstOrDefault());
        var (from, to) = ResolvePeriod(def, query);
        var (result, pdfHeader) = def.RequiresCatalogScope
            ? await db.ReadInScopeAsync(caller, LoadReportAsync, ct)
            : await db.ReadAsync(caller.CompanyId, LoadReportAsync, ct);

        var report = BuildReport(def, result);
        if (format == "json") return Results.Ok(report);

        var day = DateTime.UtcNow.AddHours(-3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var fileName = $"{def.FileSlug}-{day}.{format}";
        if (pdfHeader is not null)
            return await DownloadPdfAsync(def, report, pdfHeader, caller.CompanyId, fileName, storage, ct);

        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{fileName}\"";
        return Results.Bytes(RenderCsv(report), "text/csv; charset=utf-8");

        async Task<(ReportQueryResult, PdfHeaderData?)> LoadReportAsync(NpgsqlConnection conn, CancellationToken token)
        {
            var rows = await ExecuteReportQueryAsync(conn, caller, def, query, from, to, token);
            var header = format == "pdf" ? await ReadPdfHeaderAsync(conn, caller, token) : null;
            return (rows, header);
        }
    }

    private static string ResolveFormat(string? queryFormat, string? accept)
    {
        var f = (queryFormat ?? string.Empty).Trim().ToLowerInvariant();
        if (f.Length == 0)
        {
            if (accept?.Contains("application/pdf", StringComparison.OrdinalIgnoreCase) == true) return "pdf";
            if (accept?.Contains("text/csv", StringComparison.OrdinalIgnoreCase) == true) return "csv";
            return "json";
        }
        if (f is "json" or "csv" or "pdf") return f;
        throw ProblemException.Invalid("format", "Use json, csv ou pdf.");
    }
}
