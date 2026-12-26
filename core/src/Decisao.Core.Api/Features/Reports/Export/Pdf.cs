using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private sealed record PdfHeaderData(string CompanyName, string? LogoPath, string? UserName);

    private static async Task<PdfHeaderData> ReadPdfHeaderAsync(
        NpgsqlConnection conn, CallerContext caller, CancellationToken ct)
    {
        var name = caller.CompanyId;
        string? logoPath = null;
        var company = conn.Sql("select coalesce(nullif(trade_name, ''), legal_name), logo_path from public.company where id = $1");
        await using (var reader = await company.ExecuteReaderAsync([caller.CompanyId], cancellationToken: ct))
        {
            if (await reader.ReadAsync(ct))
            {
                name = reader.GetString(0);
                logoPath = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }
        var user = conn.Sql("select name from public.custom_user where id = $1");
        var userName = await user.ExecuteScalarAsync([caller.UserId], ct) as string;
        return new PdfHeaderData(name, logoPath, userName);
    }

    private static async Task<IResult> DownloadPdfAsync(ReportCatalogEntry def, ReportDataResponse report,
        PdfHeaderData data, string companyId, string fileName, IFileStorage storage, CancellationToken ct)
    {
        // Logo retrieval and rendering can be slow. The database connection has already been returned.
        byte[]? logoBytes = null;
        if (!string.IsNullOrWhiteSpace(data.LogoPath))
        {
            try { logoBytes = await storage.ReadAsync(data.LogoPath, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* The logo is optional. */ }
        }
        var header = new PdfCompanyHeader(data.CompanyName, companyId, logoBytes, data.UserName);
        return Results.Stream(
            output => TabularReport.WriteAsync(output, report, def.Orientation == "landscape", header, ct),
            "application/pdf", fileName);
    }
}
