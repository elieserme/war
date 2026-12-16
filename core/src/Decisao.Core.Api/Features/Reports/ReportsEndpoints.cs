using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public sealed record ReportColumnDef(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("total")] bool Total = false);

public sealed record ReportCatalogEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("permission")] string Permission,
    [property: JsonPropertyName("orientation")] string Orientation,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("formats")] string[] Formats);

public sealed record ReportDataResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("generatedAt")] string GeneratedAt,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("rows")] Dictionary<string, string?>[] Rows,
    [property: JsonPropertyName("totals")] Dictionary<string, string> Totals);

/// <summary>
/// Port of api/internal/reports: catalog + JSON, RFC-4180 CSV (UTF-8 BOM for pt-BR Excel), and PDFsharp 6.x tabular PDF export.
/// </summary>
public static class ReportsEndpoints
{
    private static readonly string[] SupportedFormats = ["json", "csv", "pdf"];

    public static readonly ReportCatalogEntry[] Catalog =
    [
        new("sales-by-period", "Vendas por período", "Relação de vendas concluídas no período selecionado.", "reports.sales", "landscape",
        [
            new("code", "Código", "text"),
            new("issueDate", "Data", "date"),
            new("customerName", "Cliente", "text"),
            new("subtotal", "Subtotal", "money", Total: true),
            new("discountAmount", "Desconto", "money", Total: true),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats),
        new("stock-position", "Posição de estoque", "Saldos atuais por produto e depósito.", "reports.stock", "landscape",
        [
            new("sku", "SKU", "text"),
            new("productName", "Produto", "text"),
            new("warehouseCode", "Depósito", "text"),
            new("quantity", "Quantidade", "quantity", Total: true),
            new("reserved", "Reservado", "quantity", Total: true),
            new("available", "Disponível", "quantity", Total: true)
        ], SupportedFormats),
        new("financial-installments", "Contas a receber e pagar", "Parcelas financeiras filtradas por vencimento e tipo.", "reports.financial", "landscape",
        [
            new("titleCode", "Título", "text"),
            new("kind", "Tipo", "text"),
            new("description", "Descrição", "text"),
            new("dueDate", "Vencimento", "date"),
            new("status", "Situação", "text"),
            new("amount", "Valor", "money", Total: true),
            new("paidAmount", "Pago", "money", Total: true)
        ], SupportedFormats),
        new("dre-summary", "DRE simplificado", "Receitas e despesas agrupadas por grupo DRE no período.", "reports.financial", "portrait",
        [
            new("dreGroup", "Grupo DRE", "text"),
            new("categoryName", "Categoria", "text"),
            new("kind", "Natureza", "text"),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats)
    ];

    public static void MapReportsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/reports").WithTags("Reports");

        group.MapGet("", async (HttpContext ctx, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            var allowed = Catalog.Where(r => caller.Can(r.Permission)).ToArray();
            return Results.Ok(allowed);
        }).WithSummary("List available reports filtered by caller permissions");

        group.MapGet("/{reportId}", RunReportAsync)
            .WithSummary("Execute a report in JSON, CSV, or PDF (PDFsharp 6.x)");
    }

    private static async Task<IResult> RunReportAsync(HttpContext ctx, string reportId, DbSession db, CancellationToken ct)
    {
        var def = Catalog.FirstOrDefault(r => r.Id == reportId) ?? throw ProblemException.NotFound("Relatório não encontrado.");
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, def.Permission, ct);

        var format = ResolveFormat(ctx.Request.Query["format"].FirstOrDefault(), ctx.Request.Headers.Accept.FirstOrDefault());
        var to = ParseDate(ctx.Request.Query["dateTo"].FirstOrDefault()) ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var from = ParseDate(ctx.Request.Query["dateFrom"].FirstOrDefault()) ?? to.AddDays(-29);

        var rows = await db.ReadAsync(caller.CompanyId, (conn, token) =>
            ExecuteReportQueryAsync(conn, caller, def.Id, from, to, token), ct);

        var totals = ComputeTotals(def.Columns, rows);
        var report = new ReportDataResponse(
            def.Id,
            def.Title,
            DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            def.Columns,
            rows,
            totals);

        return format switch
        {
            "csv" => Results.File(RenderCsv(report), "text/csv; charset=utf-8", $"{def.Id}.csv"),
            "pdf" => Results.File(PdfDocumentRenderer.RenderTabularReport(report, def.Orientation == "landscape"), "application/pdf", $"{def.Id}.pdf"),
            _ => Results.Ok(report)
        };
    }

    public static byte[] RenderCsv(ReportDataResponse report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(';', report.Columns.Select(c => EscapeCsv(c.Label))));
        foreach (var row in report.Rows)
            sb.AppendLine(string.Join(';', report.Columns.Select(c => EscapeCsv(row.TryGetValue(c.Key, out var v) ? v ?? string.Empty : string.Empty))));

        var utf8Bom = Encoding.UTF8.GetPreamble();
        var bodyBytes = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[utf8Bom.Length + bodyBytes.Length];
        Buffer.BlockCopy(utf8Bom, 0, result, 0, utf8Bom.Length);
        Buffer.BlockCopy(bodyBytes, 0, result, utf8Bom.Length, bodyBytes.Length);
        return result;
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        return value;
    }

    private static Dictionary<string, string> ComputeTotals(ReportColumnDef[] columns, Dictionary<string, string?>[] rows)
    {
        var totals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var col in columns.Where(c => c.Total))
        {
            var sum = 0m;
            foreach (var row in rows)
            {
                if (row.TryGetValue(col.Key, out var raw) &&
                    decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var num))
                {
                    sum += num;
                }
            }
            totals[col.Key] = col.Kind == "quantity"
                ? Math.Round(sum, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture)
                : FinanceLedgerService.Scale2(sum).ToString("0.00", CultureInfo.InvariantCulture);
        }
        return totals;
    }

    private static async Task<Dictionary<string, string?>[]> ExecuteReportQueryAsync(
        NpgsqlConnection conn, CallerContext caller, string reportId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();

        switch (reportId)
        {
            case "sales-by-period":
                await using (var cmd = new NpgsqlCommand("""
                    select code, issue_date, coalesce(customer_name, 'Consumidor Final'), subtotal, discount_amount, total
                    from sales_order
                    where tenant_id = $1 and status = 'completed' and issue_date >= $2 and issue_date <= $3
                    order by issue_date, code
                    limit 20000
                    """, conn))
                {
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    cmd.Parameters.AddWithValue(from);
                    cmd.Parameters.AddWithValue(to);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["code"] = r.GetString(0),
                            ["issueDate"] = r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            ["customerName"] = r.GetString(2),
                            ["subtotal"] = Money(r.GetDecimal(3)),
                            ["discountAmount"] = Money(r.GetDecimal(4)),
                            ["total"] = Money(r.GetDecimal(5))
                        });
                    }
                }
                break;

            case "stock-position":
                await using (var cmd = new NpgsqlCommand("""
                    select p.sku, p.name, w.code, b.quantity, b.reserved_quantity
                    from stock_balance b
                    join product p on p.tenant_id = b.tenant_id and p.id = b.product_id
                    join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id
                    where b.tenant_id = $1
                    order by p.name, w.code
                    limit 20000
                    """, conn))
                {
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        var qty = r.GetDecimal(3);
                        var res = r.GetDecimal(4);
                        rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["sku"] = r.GetString(0),
                            ["productName"] = r.GetString(1),
                            ["warehouseCode"] = r.GetString(2),
                            ["quantity"] = qty.ToString("F4", CultureInfo.InvariantCulture),
                            ["reserved"] = res.ToString("F4", CultureInfo.InvariantCulture),
                            ["available"] = (qty - res).ToString("F4", CultureInfo.InvariantCulture)
                        });
                    }
                }
                break;

            case "financial-installments":
                await using (var cmd = new NpgsqlCommand("""
                    select t.code, t.kind, t.description, i.due_date, i.status, i.amount, i.paid_amount
                    from financial_installment i
                    join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id
                    where i.tenant_id = $1 and i.due_date >= $2 and i.due_date <= $3
                    order by i.due_date, t.code
                    limit 20000
                    """, conn))
                {
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    cmd.Parameters.AddWithValue(from);
                    cmd.Parameters.AddWithValue(to);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["titleCode"] = r.GetString(0),
                            ["kind"] = r.GetString(1),
                            ["description"] = r.GetString(2),
                            ["dueDate"] = r.GetFieldValue<DateOnly>(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            ["status"] = r.GetString(4),
                            ["amount"] = Money(r.GetDecimal(5)),
                            ["paidAmount"] = Money(r.GetDecimal(6))
                        });
                    }
                }
                break;

            case "dre-summary":
                await using (var cmd = new NpgsqlCommand("""
                    select coalesce(c.dre_group, 'other'), c.name, c.kind, coalesce(sum(t.amount), 0)
                    from financial_transaction t
                    join financial_category c on c.tenant_id = t.tenant_id and c.id = t.category_id
                    where t.tenant_id = $1 and t.reversed_at is null and t.transaction_date >= $2 and t.transaction_date <= $3
                    group by c.dre_group, c.name, c.kind
                    order by c.kind desc, c.name
                    """, conn))
                {
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    cmd.Parameters.AddWithValue(from);
                    cmd.Parameters.AddWithValue(to);
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    while (await r.ReadAsync(ct))
                    {
                        rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["dreGroup"] = r.GetString(0),
                            ["categoryName"] = r.GetString(1),
                            ["kind"] = r.GetString(2),
                            ["total"] = Money(r.GetDecimal(3))
                        });
                    }
                }
                break;
        }

        return [.. rows];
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

    private static DateOnly? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid("date", "Informe a data (AAAA-MM-DD).");
        return d;
    }

    private static string Money(decimal v) => FinanceLedgerService.Scale2(v).ToString("0.00", CultureInfo.InvariantCulture);
}
