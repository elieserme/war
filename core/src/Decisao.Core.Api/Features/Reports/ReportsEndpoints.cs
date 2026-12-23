using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Features.Sales;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;

namespace Decisao.Core.Api.Features.Reports;

public sealed record ReportColumnDef(
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("type")] string Kind,
    [property: JsonPropertyName("sum")] bool Total = false);

public sealed record ReportParamDef(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("required")] bool Required = false,
    [property: JsonPropertyName("defaultValue")] string? DefaultValue = null,
    [property: JsonPropertyName("values")] string[]? Values = null);

public sealed record ReportCatalogEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("permission")] string Permission,
    [property: JsonPropertyName("orientation")] string Orientation,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("formats")] string[] Formats,
    [property: JsonIgnore] ReportParamDef[]? RawParams = null,
    [property: JsonIgnore] string? Slug = null)
{
    [JsonPropertyName("params")]
    public ReportParamDef[] Params => RawParams ?? [];

    [JsonIgnore]
    public string FileSlug => string.IsNullOrEmpty(Slug) ? Id : Slug;
}

public sealed record ReportDataResponse(
    [property: JsonPropertyName("report")] string Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("generatedAt")] string GeneratedAt,
    [property: JsonPropertyName("columns")] ReportColumnDef[] Columns,
    [property: JsonPropertyName("rows")] Dictionary<string, string?>[] Rows,
    [property: JsonPropertyName("totals")] Dictionary<string, string> Totals,
    [property: JsonPropertyName("filters")] string[] Filters,
    [property: JsonPropertyName("notes")] string[] Notes);

/// <summary>
/// Full parity port of backend ReportCatalog (all 16 operational, stock, sales, and financial reports +
/// legacy report IDs): zero-allocation pre-serialized catalog + JSON, RFC-4180 CSV (UTF-8 BOM), and Typst export.
/// </summary>
public static class ReportsEndpoints
{
    public const int MaxPeriodDays = 366;
    private const string SalesViewAllPermission = "sales.view_all";
    private const string ServiceOrdersViewAllPermission = "service_orders.view_all";

    private static readonly string[] SupportedFormats = ["json", "csv", "pdf"];
    private static readonly string[] StockSourceTables = ["sales_order", "purchase_receipt", "service_order", "stock_transfer", "inventory_count"];

    private static readonly (string Group, string Label)[] DreGroups =
    [
        ("gross_revenue", "Receita bruta"),
        ("deductions", "(−) Deduções"),
        ("cogs", "(−) Custo das mercadorias"),
        ("operating_expenses", "(−) Despesas operacionais"),
        ("financial_income", "(+) Receitas financeiras"),
        ("financial_expenses", "(−) Despesas financeiras"),
        ("other", "(±) Outras receitas e despesas"),
    ];

    private static readonly string[] ServiceOrderStatuses =
        ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed", "delivered", "cancelled"];

    public static readonly ReportCatalogEntry[] Catalog =
    [
        new("price-list", "Lista de preços", "Preços de venda e promocionais por categoria.", "products.read", "portrait",
        [
            new("group", "Categoria", "text"),
            new("sku", "SKU", "text"),
            new("barcode", "Código de barras", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("salePrice", "Preço", "money"),
            new("promoPrice", "Promoção", "money"),
            new("available", "Disponível", "quantity"),
            new("cost", "Custo médio", "money"),
            new("margin", "Margem %", "percent")
        ], SupportedFormats,
        [
            new("categoryId", "Categoria", "uuid"),
            new("brandId", "Marca", "uuid"),
            new("kind", "Tipo", "enum", false, "all", ["product", "service", "all"]),
            new("activeOnly", "Somente ativos", "boolean", false, "true"),
            new("withStock", "Com estoque", "boolean", false, "false"),
            new("storeId", "Loja (estoque)", "uuid"),
            new("withCost", "Com custo", "boolean", false, "false"),
            new("orderBy", "Ordem", "enum", false, "name", ["name", "sku", "category"])
        ], "lista-de-precos"),

        new("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito.", "reports.stock", "landscape",
        [
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("warehouse", "Depósito", "text"),
            new("quantity", "Físico", "quantity", Total: true),
            new("reserved", "Reservado", "quantity", Total: true),
            new("available", "Disponível", "quantity", Total: true),
            new("minStock", "Mínimo", "quantity"),
            new("location", "Localização", "text")
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid"),
            new("categoryId", "Categoria", "uuid"),
            new("nonZero", "Sem saldo zero", "boolean", false, "true"),
            new("belowMin", "Abaixo do mínimo", "boolean", false, "false")
        ], "posicao-de-estoque"),

        new("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria.", "reports.stock", "portrait",
        [
            new("group", "Categoria", "text"),
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("quantity", "Quantidade", "quantity", Total: true),
            new("averageCost", "Custo médio", "money"),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid"),
            new("categoryId", "Categoria", "uuid")
        ], "valorizacao-do-estoque"),

        new("stock-movements", "Movimentação de estoque (kardex)", "Saldo inicial, movimentos e saldo final.", "reports.stock", "landscape",
        [
            new("group", "Produto · depósito", "text"),
            new("occurredAt", "Data", "datetime"),
            new("reason", "Motivo", "text"),
            new("document", "Documento", "text"),
            new("notes", "Observação", "text"),
            new("in", "Entrada", "quantity"),
            new("out", "Saída", "quantity"),
            new("balance", "Saldo", "quantity"),
            new("averageCost", "Custo médio", "money")
        ], SupportedFormats,
        [
            new("productId", "Produto", "uuid"),
            new("warehouseId", "Depósito", "uuid"),
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("reason", "Motivo", "enum")
        ], "movimentacao-de-estoque"),

        new("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra.", "reports.stock", "portrait",
        [
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("available", "Disponível", "quantity"),
            new("minStock", "Mínimo", "quantity"),
            new("maxStock", "Máximo", "quantity"),
            new("suggestion", "Comprar", "quantity", Total: true)
        ], SupportedFormats,
        [
            new("warehouseId", "Depósito", "uuid")
        ], "estoque-baixo"),

        new("inventory-count-sheet", "Folha de contagem", "Itens do inventário para a contagem manual.", "stock.inventory", "portrait",
        [
            new("sku", "SKU", "text"),
            new("barcode", "Código de barras", "text"),
            new("name", "Produto", "text"),
            new("unit", "Un.", "text"),
            new("location", "Localização", "text"),
            new("counted", "Contado", "text")
        ], SupportedFormats,
        [
            new("countId", "Inventário", "uuid", Required: true)
        ], "folha-de-contagem"),

        new("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C.", "reports.sales", "landscape",
        [
            new("rank", "#", "integer"),
            new("sku", "SKU", "text"),
            new("name", "Produto", "text"),
            new("quantity", "Quantidade", "quantity", Total: true),
            new("revenue", "Faturamento", "money", Total: true),
            new("margin", "Margem", "money", Total: true),
            new("percent", "%", "percent"),
            new("cumulative", "% acumulado", "percent"),
            new("abcClass", "Classe", "text")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("criterion", "Critério", "enum", false, "revenue", ["revenue", "quantity", "margin"]),
            new("storeId", "Loja", "uuid"),
            new("categoryId", "Categoria", "uuid"),
            new("thresholdA", "Limite A (%)", "decimal", false, "80"),
            new("thresholdB", "Limite B (%)", "decimal", false, "95"),
            new("includeZero", "Incluir sem venda", "boolean", false, "false")
        ], "curva-abc"),

        new("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros.", "reports.sales", "landscape",
        [
            new("label", "Descrição", "text"),
            new("count", "Vendas", "integer", Total: true),
            new("quantity", "Quantidade", "quantity"),
            new("total", "Total", "money", Total: true),
            new("cost", "Custo", "money", Total: true),
            new("margin", "Margem", "money", Total: true),
            new("marginPercent", "Margem %", "percent")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("groupBy", "Agrupar por", "enum", false, "day", ["day", "product", "category", "seller", "customer", "payment_method"]),
            new("storeId", "Loja", "uuid")
        ], "vendas"),

        new("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos.", "reports.sales", "landscape",
        [
            new("code", "Número", "text"),
            new("issueDate", "Data", "date"),
            new("customer", "Cliente", "text"),
            new("seller", "Vendedor", "text"),
            new("status", "Situação", "text"),
            new("methods", "Pagamento", "text"),
            new("discount", "Desconto", "money", Total: true),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("status", "Situação", "enum"),
            new("sellerId", "Vendedor", "uuid"),
            new("customerId", "Cliente", "uuid"),
            new("storeId", "Loja", "uuid")
        ], "vendas-detalhadas"),

        new("commissions", "Comissões", "Comissões de vendedores e técnicos no período.", "reports.sales", "portrait",
        [
            new("person", "Nome", "text"),
            new("role", "Função", "text"),
            new("documents", "Documentos", "integer", Total: true),
            new("base", "Base", "money", Total: true),
            new("percent", "% médio", "percent"),
            new("commission", "Comissão", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("userId", "Vendedor ou técnico", "uuid")
        ], "comissoes"),

        new("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento.", "reports.sales", "portrait",
        [
            new("status", "Situação", "text"),
            new("count", "Quantidade", "integer", Total: true),
            new("total", "Valor", "money", Total: true)
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("technicianId", "Técnico", "uuid")
        ], "ordens-de-servico"),

        new("financial-titles", "Contas a pagar e receber", "Parcelas por vencimento, com totais por situação.", "reports.financial", "landscape",
        [
            new("group", "Situação", "text"),
            new("dueDate", "Vencimento", "date"),
            new("partner", "Parceiro", "text"),
            new("code", "Título", "text"),
            new("document", "Documento", "text"),
            new("description", "Descrição", "text"),
            new("amount", "Valor", "money", Total: true),
            new("paid", "Pago", "money", Total: true),
            new("remaining", "Saldo", "money", Total: true)
        ], SupportedFormats,
        [
            new("kind", "Tipo", "enum", Required: true, Values: ["receivable", "payable"]),
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("status", "Situação", "enum", false, Values: ["open", "partial", "paid", "cancelled"]),
            new("partnerId", "Parceiro", "uuid")
        ], "contas"),

        new("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia.", "reports.financial", "portrait",
        [
            new("date", "Data", "date"),
            new("inflow", "Entradas", "money", Total: true),
            new("outflow", "Saídas", "money", Total: true),
            new("net", "Resultado", "money", Total: true),
            new("balance", "Saldo", "money")
        ], SupportedFormats,
        [
            new("dateFrom", "De", "date", Required: true),
            new("dateTo", "Até", "date", Required: true),
            new("accountId", "Conta", "uuid"),
            new("mode", "Modo", "enum", false, "realized", ["realized", "projected"])
        ], "fluxo-de-caixa"),

        new("dre", "DRE simplificado", "Demonstração do resultado por competência.", "reports.financial", "portrait",
        [
            new("line", "Conta", "text"),
            new("amount", "Valor", "money"),
            new("percent", "% da receita", "percent")
        ], SupportedFormats,
        [
            new("month", "Mês", "month"),
            new("dateFrom", "De", "date"),
            new("dateTo", "Até", "date")
        ], "dre"),

        new("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso.", "reports.financial", "portrait",
        [
            new("partner", "Parceiro", "text"),
            new("days30", "1–30 dias", "money", Total: true),
            new("days60", "31–60 dias", "money", Total: true),
            new("days90", "61–90 dias", "money", Total: true),
            new("over90", "Mais de 90", "money", Total: true),
            new("total", "Total", "money", Total: true)
        ], SupportedFormats,
        [
            new("kind", "Tipo", "enum", Required: true, Values: ["receivable", "payable"])
        ], "vencidos-por-faixa"),

        new("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro.", "cash_sessions.open", "portrait",
        [
            new("method", "Forma de pagamento", "text"),
            new("amount", "Valor", "money", Total: true)
        ], SupportedFormats,
        [
            new("sessionId", "Sessão de caixa", "uuid", Required: true)
        ], "fechamento-de-caixa"),
    ];

    // Legacy report IDs preserved for backward compatibility with existing Core API clients
    private static readonly ReportCatalogEntry[] LegacyCatalog =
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

    private static readonly byte[][] CatalogEntryBytes = BuildEntryBytes();
    private static readonly byte[] FullCatalogBytes = BuildFullCatalogBytes();

    private static byte[][] BuildEntryBytes()
    {
        var result = new byte[Catalog.Length][];
        for (var i = 0; i < Catalog.Length; i++)
            result[i] = JsonSerializer.SerializeToUtf8Bytes(Catalog[i], AppJsonContext.Default.ReportCatalogEntry);
        return result;
    }

    private static byte[] BuildFullCatalogBytes() =>
        JsonSerializer.SerializeToUtf8Bytes(Catalog, AppJsonContext.Default.ReportCatalogEntryArray);

    private static bool CanAccessReport(CallerContext caller, ReportCatalogEntry entry) => entry.Id switch
    {
        "stock-valuation" => caller.Can("reports.stock") && caller.Can(ProductsEndpoints.ViewCostPermission),
        "cash-session" => caller.Can("cash_sessions.open") || caller.Can(CashSessionsEndpoints.ReadAllPermission),
        _ => caller.Can(entry.Permission)
    };

    private static void RequireReportAccess(CallerContext caller, ReportCatalogEntry entry)
    {
        if (entry.Id == "stock-valuation")
        {
            caller.Require("reports.stock");
            caller.Require(ProductsEndpoints.ViewCostPermission);
            return;
        }
        if (entry.Id == "cash-session")
        {
            if (!CanAccessReport(caller, entry))
                throw ProblemException.Forbidden("forbidden", "Permissão necessária: cash_sessions.open ou cash_sessions.read_all.");
            return;
        }
        caller.Require(entry.Permission);
    }

    private static ReportCatalogEntry? FindReportDefinition(string reportId) =>
        Catalog.FirstOrDefault(r => r.Id == reportId)
        ?? LegacyCatalog.FirstOrDefault(r => r.Id == reportId);

    public static void MapReportsEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/reports").WithTags("Reports");

        group.MapGet("", async (HttpContext ctx, CancellationToken ct) =>
        {
            var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
            if (caller.Access.Owner)
                return Results.Bytes(FullCatalogBytes, "application/json; charset=utf-8");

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
            .WithSummary("Execute a report in JSON, CSV, or PDF (Typst)");
    }

    private static readonly HashSet<string> PeriodReports = new(StringComparer.Ordinal)
    {
        "stock-movements", "abc-curve", "sales", "sales-orders", "commissions", "service-orders", "financial-titles", "cash-flow"
    };

    private sealed record ReportQueryResult(
        ReportColumnDef[] Columns,
        Dictionary<string, string?>[] Rows,
        List<string>? Filters = null,
        List<string>? Notes = null,
        Dictionary<string, string>? ExtraTotals = null);

    private static async Task<IResult> RunReportAsync(HttpContext ctx, string reportId, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var def = FindReportDefinition(reportId) ?? throw ProblemException.NotFound("Relatório não encontrado.");
        var caller = await AuthHelpers.AuthenticateAsync(ctx, ct);
        RequireReportAccess(caller, def);

        ctx.Response.Headers.CacheControl = "no-store";

        var query = ctx.Request.Query;
        var format = ResolveFormat(query["format"].FirstOrDefault(), ctx.Request.Headers.Accept.FirstOrDefault());

        var explicitFrom = ParseDate(query["dateFrom"].FirstOrDefault(), "dateFrom");
        var explicitTo = ParseDate(query["dateTo"].FirstOrDefault(), "dateTo");

        if (PeriodReports.Contains(def.Id))
        {
            if (!explicitFrom.HasValue)
                throw ProblemException.Invalid("dateFrom", "Obrigatório.");
            if (!explicitTo.HasValue)
                throw ProblemException.Invalid("dateTo", "Obrigatório.");
        }
        else if (def.Id == "dre")
        {
            var monthRaw = query["month"].FirstOrDefault()?.Trim();
            if (string.IsNullOrEmpty(monthRaw))
            {
                if (!explicitFrom.HasValue && !explicitTo.HasValue)
                    throw ProblemException.Invalid("month", "Informe o mês ou o período.");
                if (!explicitFrom.HasValue)
                    throw ProblemException.Invalid("dateFrom", "Obrigatório.");
                if (!explicitTo.HasValue)
                    throw ProblemException.Invalid("dateTo", "Obrigatório.");
            }
        }

        if (explicitFrom.HasValue && explicitTo.HasValue)
        {
            if (explicitTo.Value < explicitFrom.Value)
                throw ProblemException.Invalid("dateTo", "A data final deve ser depois da inicial.");
            if (explicitTo.Value.DayNumber - explicitFrom.Value.DayNumber >= MaxPeriodDays)
                throw ProblemException.Invalid("dateTo", $"O período é de no máximo {MaxPeriodDays} dias.");
        }

        var to = explicitTo ?? DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        var from = explicitFrom ?? to.AddDays(-29);

        var (result, companyName, logoPath, userName) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var qr = await ExecuteReportQueryAsync(conn, caller, def, query, from, to, token);
            string cName = caller.CompanyId;
            string? cLogo = null;
            string? uName = null;
            if (format == "pdf")
            {
                await using (var cCmd = new NpgsqlCommand(
                    "select coalesce(nullif(trade_name, ''), legal_name), logo_path from public.company where id = $1", conn))
                {
                    cCmd.Parameters.AddWithValue(caller.CompanyId);
                    await using var r = await cCmd.ExecuteReaderAsync(token);
                    if (await r.ReadAsync(token))
                    {
                        cName = r.GetString(0);
                        cLogo = r.IsDBNull(1) ? null : r.GetString(1);
                    }
                }
                await using (var uCmd = new NpgsqlCommand("select name from public.custom_user where id = $1", conn))
                {
                    uCmd.Parameters.AddWithValue(caller.UserId);
                    uName = await uCmd.ExecuteScalarAsync(token) as string;
                }
            }
            return (qr, cName, cLogo, uName);
        }, ct);

        var totals = ComputeTotals(result.Columns, result.Rows);
        if (result.ExtraTotals is not null)
        {
            foreach (var (k, v) in result.ExtraTotals)
                totals[k] = v;
        }

        var report = new ReportDataResponse(
            def.Id,
            def.Title,
            DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            result.Columns,
            result.Rows,
            totals,
            result.Filters?.ToArray() ?? [],
            result.Notes?.ToArray() ?? []);

        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (format == "csv")
        {
            ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{def.FileSlug}-{today}.csv\"";
            return Results.Bytes(RenderCsv(report), "text/csv; charset=utf-8");
        }

        if (format == "pdf")
        {
            byte[]? logoBytes = null;
            if (!string.IsNullOrWhiteSpace(logoPath))
            {
                try { logoBytes = await storage.ReadAsync(logoPath, ct); } catch { logoBytes = null; }
            }
            var header = new PdfCompanyHeader(companyName, caller.CompanyId, logoBytes, userName);
            return Results.Stream(
                output => TabularReport.WriteAsync(output, report, def.Orientation == "landscape", header, ct),
                "application/pdf",
                $"{def.FileSlug}-{today}.pdf");
        }

        return Results.Ok(report);
    }

    public static byte[] RenderCsv(ReportDataResponse report)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(';', report.Columns.Select(c => EscapeCsv(c.Label)))).Append("\r\n");
        foreach (var row in report.Rows)
        {
            sb.Append(string.Join(';', report.Columns.Select(c =>
            {
                var raw = row.TryGetValue(c.Key, out var v) ? v : null;
                return EscapeCsv(Cells.FormatCsvCell(raw, c.Kind));
            }))).Append("\r\n");
        }

        var utf8Bom = Encoding.UTF8.GetPreamble();
        var bodyBytes = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[utf8Bom.Length + bodyBytes.Length];
        Buffer.BlockCopy(utf8Bom, 0, result, 0, utf8Bom.Length);
        Buffer.BlockCopy(bodyBytes, 0, result, utf8Bom.Length, bodyBytes.Length);
        return result;
    }

    private static string EscapeCsv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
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
            totals[col.Key] = col.Kind switch
            {
                "quantity" => Math.Round(sum, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture),
                "integer" => ((long)decimal.Truncate(sum)).ToString(CultureInfo.InvariantCulture),
                _ => FinanceLedgerService.Scale2(sum).ToString("0.00", CultureInfo.InvariantCulture)
            };
        }
        return totals;
    }

    private static async Task<ReportQueryResult> ExecuteReportQueryAsync(
        NpgsqlConnection conn,
        CallerContext caller,
        ReportCatalogEntry def,
        IQueryCollection query,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var periodFilter = $"Período: {Cells.Day(from)} a {Cells.Day(to)}";
        return def.Id switch
        {
            "price-list" => await QueryPriceListAsync(conn, caller, def.Columns, query, ct),
            "stock-position" => new(def.Columns, await QueryStockPositionAsync(conn, caller, query, ct)),
            "stock-valuation" => new(def.Columns, await QueryStockValuationAsync(conn, caller, query, ct)),
            "stock-movements" => Wrap(await QueryStockMovementsAsync(conn, caller, def.Columns, query, from, to, ct), [periodFilter]),
            "low-stock" => new(def.Columns, await QueryLowStockAsync(conn, caller, query, ct)),
            "inventory-count-sheet" => new(def.Columns, await QueryInventoryCountSheetAsync(conn, caller, query, ct)),
            "abc-curve" => await QueryAbcCurveAsync(conn, caller, def.Columns, query, from, to, ct),
            "sales" => Wrap(await QuerySalesAsync(conn, caller, def.Columns, query, from, to, ct), [periodFilter]),
            "sales-orders" => new(def.Columns, await QuerySalesOrdersAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "commissions" => new(def.Columns, await QueryCommissionsAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "service-orders" => new(def.Columns, await QueryServiceOrdersAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "financial-titles" => new(def.Columns, await QueryFinancialTitlesAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "cash-flow" => new(def.Columns, await QueryCashFlowAsync(conn, caller, query, from, to, ct), [periodFilter]),
            "dre" => await QueryDreAsync(conn, caller, def.Columns, query, from, to, ct),
            "aging" => new(def.Columns, await QueryAgingAsync(conn, caller, query, ct)),
            "cash-session" => await QueryCashSessionAsync(conn, caller, def.Columns, query, ct),
            "sales-by-period" => new(def.Columns, await QueryLegacySalesByPeriodAsync(conn, caller, from, to, ct), [periodFilter]),
            "financial-installments" => new(def.Columns, await QueryLegacyFinancialInstallmentsAsync(conn, caller, from, to, ct), [periodFilter]),
            "dre-summary" => new(def.Columns, await QueryLegacyDreSummaryAsync(conn, caller, from, to, ct), [periodFilter]),
            _ => new(def.Columns, [])
        };
    }

    private static ReportQueryResult Wrap((ReportColumnDef[] Cols, Dictionary<string, string?>[] Rows) tuple, List<string> filters) =>
        new(tuple.Cols, tuple.Rows, filters);

    // ---- 1. price-list

    private static async Task<ReportQueryResult> QueryPriceListAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, CancellationToken ct)
    {
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var brandId = ParseGuid(query["brandId"].FirstOrDefault(), "brandId");
        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var kind = (query["kind"].FirstOrDefault() ?? "all").Trim().ToLowerInvariant();
        if (kind is not ("all" or "product" or "service"))
            throw ProblemException.Invalid("kind", "Use all, product ou service.");

        var activeOnly = ParseBool(query["activeOnly"].FirstOrDefault(), "activeOnly", defaultValue: true);
        var withStock = ParseBool(query["withStock"].FirstOrDefault(), "withStock", defaultValue: false);
        var withCost = ParseBool(query["withCost"].FirstOrDefault(), "withCost", defaultValue: false)
            && caller.Can(ProductsEndpoints.ViewCostPermission);
        var orderBy = (query["orderBy"].FirstOrDefault() ?? "name").Trim().ToLowerInvariant();
        var orderCol = orderBy == "sku" ? "p.sku" : "p.name";

        var qb = new SqlQueryBuilder("""
            select coalesce(c.name, 'Sem categoria'), p.sku, p.barcode, p.name, coalesce(u.code, 'UN'),
                   p.sale_price,
                   case when p.promo_price is not null
                         and (p.promo_starts_at is null or p.promo_starts_at <= now())
                         and (p.promo_ends_at is null or p.promo_ends_at > now())
                        then p.promo_price else p.sale_price end,
                   p.kind, p.average_cost, p.id
            from active_product p
            left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id = 
            """).BindTenant(caller, "p.");

        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller.CompanyId, categoryId.Value);
        }
        if (brandId.HasValue) qb.Push(" and p.brand_id = ").Bind(brandId.Value);
        if (kind != "all") qb.Push(" and p.kind = ").Bind(kind);
        if (activeOnly) qb.Push(" and p.active");
        qb.Push($" order by c.name is null, c.name, {orderCol} limit 20000");

        var availableByProduct = new Dictionary<Guid, decimal>();
        if (withStock)
        {
            var sqb = new SqlQueryBuilder("""
                select b.product_id, sum(b.quantity - b.reserved_quantity)
                from stock_balance b
                join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
                where b.tenant_id = 
                """).BindTenant(caller, "b.");
            if (storeId.HasValue) sqb.Push(" and w.store_id = ").Bind(storeId.Value);
            else if (caller.HasStoreRestriction) sqb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            sqb.Push(" group by b.product_id");

            await using var scmd = sqb.BuildCommand(conn);
            await using var sr = await scmd.ExecuteReaderAsync(ct);
            while (await sr.ReadAsync(ct))
                availableByProduct[sr.GetGuid(0)] = sr.GetDecimal(1);
        }

        var rows = new List<Dictionary<string, string?>>();
        await using (var cmd = qb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var salePrice = r.GetDecimal(5);
                var activePrice = r.GetDecimal(6);
                var prodKind = r.GetString(7);
                var avgCost = r.GetDecimal(8);
                var pid = r.GetGuid(9);

                var row = new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["group"] = r.GetString(0),
                    ["sku"] = r.GetString(1),
                    ["barcode"] = r.IsDBNull(2) ? null : r.GetString(2),
                    ["name"] = r.GetString(3),
                    ["unit"] = r.GetString(4),
                    ["salePrice"] = Money(salePrice),
                    ["promoPrice"] = activePrice != salePrice ? Money(activePrice) : null
                };

                if (withStock)
                    row["available"] = prodKind == "service" ? null : Qty(availableByProduct.GetValueOrDefault(pid, 0m));

                if (withCost)
                {
                    row["cost"] = Money(avgCost);
                    row["margin"] = activePrice != 0m ? Percent(activePrice - avgCost, activePrice) : null;
                }

                rows.Add(row);
            }
        }

        var filters = new List<string>();
        if (categoryId.HasValue)
        {
            await using var catCmd = new NpgsqlCommand("select name from active_product_category where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn);
            catCmd.Parameters.AddWithValue(caller.CompanyId);
            catCmd.Parameters.AddWithValue(categoryId.Value);
            if (await catCmd.ExecuteScalarAsync(ct) is string catName)
                filters.Add($"Categoria: {catName}");
        }

        var hidden = new HashSet<string>(StringComparer.Ordinal);
        if (!withStock) hidden.Add("available");
        if (!withCost) { hidden.Add("cost"); hidden.Add("margin"); }
        var cols = hidden.Count == 0 ? allColumns : allColumns.Where(c => !hidden.Contains(c.Key)).ToArray();
        var extraTotals = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["count"] = rows.Count.ToString(CultureInfo.InvariantCulture)
        };
        return new(cols, [.. rows], filters, null, extraTotals);
    }

    // ---- 2. stock-position

    private static async Task<Dictionary<string, string?>[]> QueryStockPositionAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var nonZero = ParseBool(query["nonZero"].FirstOrDefault(), "nonZero", defaultValue: true);
        var belowMin = ParseBool(query["belowMin"].FirstOrDefault(), "belowMin", defaultValue: false);

        var qb = new SqlQueryBuilder("""
            select p.sku, p.name, coalesce(u.code, 'UN'), w.name, b.quantity, b.reserved_quantity, p.min_stock, p.location
            from stock_balance b
            join active_product p on p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where b.tenant_id = 
            """).BindTenant(caller, "b.");

        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller.CompanyId, categoryId.Value);
        }
        if (nonZero) qb.Push(" and b.quantity <> 0");
        if (belowMin) qb.Push(" and p.min_stock > 0 and b.quantity - b.reserved_quantity < p.min_stock");
        qb.Push(" order by p.name, w.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = qb.BuildCommand(conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var qty = r.GetDecimal(4);
            var res = r.GetDecimal(5);
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["name"] = r.GetString(1),
                ["unit"] = r.GetString(2),
                ["warehouse"] = r.GetString(3),
                ["quantity"] = Qty(qty),
                ["reserved"] = Qty(res),
                ["available"] = Qty(qty - res),
                ["minStock"] = Qty(r.GetDecimal(6)),
                ["location"] = r.IsDBNull(7) ? null : r.GetString(7)
            });
        }
        return [.. rows];
    }

    // ---- 3. stock-valuation

    private static async Task<Dictionary<string, string?>[]> QueryStockValuationAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");

        var qb = new SqlQueryBuilder("""
            select coalesce(c.name, 'Sem categoria'), p.sku, p.name, coalesce(u.code, 'UN'),
                   sum(b.quantity), sum(b.quantity * b.average_cost)
            from stock_balance b
            join active_product p on p.company_uuid = b.company_uuid and p.id = b.product_id
            join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
            left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where b.tenant_id = 
            """).BindTenant(caller, "b.").Push(" and b.quantity > 0");

        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller.CompanyId, categoryId.Value);
        }
        qb.Push(" group by c.name, p.id, p.sku, p.name, u.code order by c.name nulls last, p.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = qb.BuildCommand(conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var qty = r.GetDecimal(4);
            var tot = FinanceLedgerService.Scale2(r.GetDecimal(5));
            var avg = qty > 0m ? Math.Round(tot / qty, 4, MidpointRounding.AwayFromZero) : 0m;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = r.GetString(0),
                ["sku"] = r.GetString(1),
                ["name"] = r.GetString(2),
                ["unit"] = r.GetString(3),
                ["quantity"] = Qty(qty),
                ["averageCost"] = avg.ToString("F4", CultureInfo.InvariantCulture),
                ["total"] = Money(tot)
            });
        }
        return [.. rows];
    }

    // ---- 4. stock-movements (kardex)

    private static async Task<(ReportColumnDef[], Dictionary<string, string?>[])> QueryStockMovementsAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var productId = ParseGuid(query["productId"].FirstOrDefault(), "productId");
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");
        var reason = query["reason"].FirstOrDefault()?.Trim();
        var showCost = caller.Can(ProductsEndpoints.ViewCostPermission);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select m.product_id, m.warehouse_id, m.direction, m.reason, m.quantity, m.balance_after,
                   m.average_cost_after, m.source_type, m.source_id, m.notes, m.occurred_at,
                   p.sku, p.name, w.name
            from stock_movement m
            join active_product p on p.company_uuid = m.company_uuid and p.id = m.product_id
            join active_warehouse w on w.company_uuid = m.company_uuid and w.id = m.warehouse_id
            where m.tenant_id = 
            """).BindTenant(caller, "m.")
              .Push(" and m.occurred_at >= ").Bind(startTs)
              .Push(" and m.occurred_at < ").Bind(endTs);

        if (productId.HasValue) qb.Push(" and m.product_id = ").Bind(productId.Value);
        if (warehouseId.HasValue) qb.Push(" and m.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (!string.IsNullOrEmpty(reason)) qb.Push(" and m.reason = ").Bind(reason);
        qb.Push(" order by p.name, w.name, m.occurred_at, m.id limit 20000");

        var moves = new List<(Guid Pid, Guid Wid, string Dir, string Reason, decimal Qty, decimal BalAfter, decimal CostAfter, string? SrcType, Guid? SrcId, string? Notes, DateTimeOffset At, string Sku, string PName, string WName)>();
        await using (var cmd = qb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                moves.Add((
                    r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3),
                    r.GetDecimal(4), r.GetDecimal(5), r.GetDecimal(6),
                    r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetGuid(8),
                    r.IsDBNull(9) ? null : r.GetString(9), r.GetFieldValue<DateTimeOffset>(10),
                    r.GetString(11), r.GetString(12), r.GetString(13)));
            }
        }

        // Resolve source document codes
        var docCodes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tbl in StockSourceTables)
        {
            var ids = moves.Where(m => m.SrcType == tbl && m.SrcId.HasValue).Select(m => m.SrcId!.Value).Distinct().ToArray();
            if (ids.Length == 0) continue;
            await using var cmd = new NpgsqlCommand($"select id, code from {tbl} where deleted_at is null and tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = any($2)", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(ids);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                docCodes[$"{tbl}/{r.GetGuid(0)}"] = r.GetString(1);
        }

        // Opening balances before period start
        var obQb = new SqlQueryBuilder("""
            select distinct on (product_id, warehouse_id) product_id, warehouse_id, balance_after
            from stock_movement
            where tenant_id = 
            """).BindTenant(caller).Push(" and occurred_at < ").Bind(startTs);
        if (productId.HasValue) obQb.Push(" and product_id = ").Bind(productId.Value);
        if (warehouseId.HasValue) obQb.Push(" and warehouse_id = ").Bind(warehouseId.Value);
        obQb.Push(" order by product_id, warehouse_id, occurred_at desc, id desc");

        var opening = new Dictionary<string, decimal>(StringComparer.Ordinal);
        await using (var cmd = obQb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                opening[$"{r.GetGuid(0)}/{r.GetGuid(1)}"] = r.GetDecimal(2);
        }

        var rows = new List<Dictionary<string, string?>>();
        string? currentGroup = null;
        string? lastBal = null;

        void AppendClosing()
        {
            if (currentGroup is null || lastBal is null) return;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = currentGroup,
                ["reason"] = "Saldo final",
                ["balance"] = lastBal
            });
        }

        foreach (var m in moves)
        {
            var key = $"{m.Pid}/{m.Wid}";
            var group = $"{m.Sku} — {m.PName} · {m.WName}";
            if (currentGroup != group)
            {
                AppendClosing();
                currentGroup = group;
                var openBal = opening.GetValueOrDefault(key, 0m);
                rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["group"] = group,
                    ["reason"] = "Saldo inicial",
                    ["balance"] = Qty(openBal)
                });
            }

            var isIn = m.Dir == "in";
            var balStr = Qty(m.BalAfter);
            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = group,
                ["occurredAt"] = m.At.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["reason"] = TranslateStockReason(m.Reason),
                ["document"] = m.SrcType is not null && m.SrcId.HasValue ? docCodes.GetValueOrDefault($"{m.SrcType}/{m.SrcId}") : null,
                ["notes"] = m.Notes,
                ["in"] = isIn ? Qty(m.Qty) : null,
                ["out"] = isIn ? null : Qty(m.Qty),
                ["balance"] = balStr
            };
            if (showCost) row["averageCost"] = m.CostAfter.ToString("F4", CultureInfo.InvariantCulture);
            rows.Add(row);
            lastBal = balStr;
        }
        AppendClosing();

        var cols = showCost ? allColumns : allColumns.Where(c => c.Key != "averageCost").ToArray();
        return (cols, [.. rows]);
    }

    // ---- 5. low-stock

    private static async Task<Dictionary<string, string?>[]> QueryLowStockAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var warehouseId = ParseGuid(query["warehouseId"].FirstOrDefault(), "warehouseId");

        var qb = new SqlQueryBuilder("""
            select p.sku, p.name, coalesce(u.code, 'UN'), p.min_stock, p.max_stock,
                   coalesce((select sum(b.quantity - b.reserved_quantity)
                             from stock_balance b
                             join active_warehouse w on w.company_uuid = b.company_uuid and w.id = b.warehouse_id
                             where b.company_uuid = p.company_uuid and b.product_id = p.id
            """);
        if (warehouseId.HasValue) qb.Push(" and b.warehouse_id = ").Bind(warehouseId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and w.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push("""
                   ), 0)
            from active_product p
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id = 
            """).BindTenant(caller, "p.")
              .Push(" and p.active and p.controls_stock and p.kind = 'product' and p.min_stock > 0 order by p.name limit 20000");

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = qb.BuildCommand(conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var min = r.GetDecimal(3);
            var max = r.IsDBNull(4) ? (decimal?)null : r.GetDecimal(4);
            var avail = r.GetDecimal(5);
            if (avail >= min) continue;
            var target = max ?? min;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["name"] = r.GetString(1),
                ["unit"] = r.GetString(2),
                ["available"] = Qty(avail),
                ["minStock"] = Qty(min),
                ["maxStock"] = max.HasValue ? Qty(max.Value) : null,
                ["suggestion"] = Qty(Math.Max(target - avail, 0m))
            });
        }
        return [.. rows];
    }

    // ---- 6. inventory-count-sheet

    private static async Task<Dictionary<string, string?>[]> QueryInventoryCountSheetAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var countId = ParseGuid(query["countId"].FirstOrDefault(), "countId")
            ?? throw ProblemException.Invalid("countId", "Obrigatório.");

        await using (var chk = new NpgsqlCommand(
            "select 1 from active_inventory_count where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn))
        {
            chk.Parameters.AddWithValue(caller.CompanyId);
            chk.Parameters.AddWithValue(countId);
            if (await chk.ExecuteScalarAsync(ct) is null)
                throw ProblemException.NotFound("Inventário não encontrado.");
        }

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = new NpgsqlCommand("""
            select p.sku, p.barcode, p.name, coalesce(u.code, 'UN'), p.location
            from active_inventory_count_item i
            join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.inventory_count_id = $2
            order by p.location nulls last, p.name
            limit 20000
            """, conn);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(countId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["sku"] = r.GetString(0),
                ["barcode"] = r.IsDBNull(1) ? null : r.GetString(1),
                ["name"] = r.GetString(2),
                ["unit"] = r.GetString(3),
                ["location"] = r.IsDBNull(4) ? null : r.GetString(4),
                ["counted"] = "_______________"
            });
        }
        return [.. rows];
    }

    // ---- 7. abc-curve

    private static async Task<ReportQueryResult> QueryAbcCurveAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var criterion = (query["criterion"].FirstOrDefault() ?? "revenue").Trim().ToLowerInvariant();
        if (criterion is not ("revenue" or "quantity" or "margin"))
            throw ProblemException.Invalid("criterion", "Use revenue, quantity ou margin.");

        var canCost = caller.Can(ProductsEndpoints.ViewCostPermission);
        if (criterion == "margin" && !canCost)
            throw ProblemException.Forbidden("forbidden", "Permissão necessária: products.view_cost");

        var thresholdA = ParseDecimal(query["thresholdA"].FirstOrDefault(), "thresholdA", 80m);
        var thresholdB = ParseDecimal(query["thresholdB"].FirstOrDefault(), "thresholdB", 95m);
        if (thresholdA <= 0m || thresholdA > thresholdB || thresholdB > 100m)
            throw ProblemException.Invalid("thresholdB", "Use 0 < thresholdA <= thresholdB <= 100.");

        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);
        var categoryId = ParseGuid(query["categoryId"].FirstOrDefault(), "categoryId");
        var includeZero = ParseBool(query["includeZero"].FirstOrDefault(), "includeZero", defaultValue: false);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount),
                   sum(i.total - i.apportioned_discount - i.quantity * i.unit_cost)
            from active_sales_order o
            join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
            join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
            where o.tenant_id = 
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'completed' and o.completed_at >= ").Bind(startTs)
              .Push(" and o.completed_at < ").Bind(endTs);

        if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
        else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        if (!caller.Can(SalesViewAllPermission)) qb.Push(" and o.seller_id = ").Bind(caller.UserId);
        if (categoryId.HasValue)
        {
            qb.Push(" and p.category_id in ");
            ProductsEndpoints.PushSubcategoriesSql(qb, caller.CompanyId, categoryId.Value);
        }
        qb.Push(" group by p.id, p.sku, p.name");

        var items = new List<(Guid Id, string Sku, string Name, decimal Qty, decimal Rev, decimal Margin)>();
        var seen = new HashSet<Guid>();
        await using (var cmd = qb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var pid = r.GetGuid(0);
                seen.Add(pid);
                items.Add((pid, r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetDecimal(4), FinanceLedgerService.Scale2(r.GetDecimal(5))));
            }
        }

        if (includeZero)
        {
            var zeroQb = new SqlQueryBuilder("select p.id, p.sku, p.name from active_product p where p.tenant_id = ")
                .BindTenant(caller, "p.").Push(" and p.active");
            if (categoryId.HasValue)
            {
                zeroQb.Push(" and p.category_id in ");
                ProductsEndpoints.PushSubcategoriesSql(zeroQb, caller.CompanyId, categoryId.Value);
            }
            await using var zcmd = zeroQb.BuildCommand(conn);
            await using var zr = await zcmd.ExecuteReaderAsync(ct);
            while (await zr.ReadAsync(ct))
            {
                var pid = zr.GetGuid(0);
                if (seen.Add(pid))
                    items.Add((pid, zr.GetString(1), zr.GetString(2), 0m, 0m, 0m));
            }
        }

        decimal Metric((Guid Id, string Sku, string Name, decimal Qty, decimal Rev, decimal Margin) x) => criterion switch
        {
            "quantity" => x.Qty,
            "margin" => x.Margin,
            _ => x.Rev
        };

        items = items.OrderByDescending(Metric).ThenByDescending(x => x.Qty).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var total = items.Sum(Metric);
        var lastNonZero = Math.Max(items.Count - 1, 0);
        while (lastNonZero > 0 && Metric(items[lastNonZero]) == 0m) lastNonZero--;

        var aCount = 0;
        var aSum = 0m;
        var cumulative = 0m;
        var rows = new List<Dictionary<string, string?>>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            var val = Metric(it);
            var pct = total == 0m || i > lastNonZero
                ? 0m
                : i == lastNonZero
                    ? Math.Round(100m - cumulative, 2, MidpointRounding.AwayFromZero)
                    : Math.Round((val * 100m) / total, 2, MidpointRounding.AwayFromZero);
            cumulative = Math.Round(cumulative + pct, 2, MidpointRounding.AwayFromZero);
            var abc = val == 0m ? "C" : (i == 0 || cumulative <= thresholdA ? "A" : cumulative <= thresholdB ? "B" : "C");
            if (abc == "A")
            {
                aCount++;
                aSum += val;
            }

            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["rank"] = (i + 1).ToString(CultureInfo.InvariantCulture),
                ["sku"] = it.Sku,
                ["name"] = it.Name,
                ["quantity"] = Qty(it.Qty),
                ["revenue"] = Money(it.Rev),
                ["percent"] = pct.ToString("0.00", CultureInfo.InvariantCulture),
                ["cumulative"] = cumulative.ToString("0.00", CultureInfo.InvariantCulture),
                ["abcClass"] = abc
            };
            if (canCost) row["margin"] = Money(it.Margin);
            rows.Add(row);
        }

        var criterionLabel = criterion switch
        {
            "quantity" => "quantidade",
            "margin" => "margem",
            _ => "faturamento"
        };
        var filters = new List<string>
        {
            $"Período: {Cells.Day(from)} a {Cells.Day(to)}",
            $"Critério: {criterionLabel}"
        };
        var notes = new List<string>();
        if (items.Count > 0 && aCount > 0)
        {
            var noun = aCount == 1 ? "produto" : "produtos";
            notes.Add($"Classe A: {aCount} {noun} ({Cells.Share(aCount, items.Count)} dos itens, {Cells.Share(aSum, total)} do valor)");
        }

        var cols = canCost ? allColumns : allColumns.Where(c => c.Key != "margin").ToArray();
        return new(cols, [.. rows], filters, notes);
    }

    // ---- 8. sales (aggregated)

    private static async Task<(ReportColumnDef[], Dictionary<string, string?>[])> QuerySalesAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] allColumns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var groupBy = (query["groupBy"].FirstOrDefault() ?? "day").Trim().ToLowerInvariant();
        if (groupBy is not ("day" or "product" or "category" or "seller" or "customer" or "payment_method"))
            throw ProblemException.Invalid("groupBy", "Use day, product, category, seller, customer ou payment_method.");

        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var showCost = caller.Can(ProductsEndpoints.ViewCostPermission) && groupBy != "payment_method";

        void AppendSalesScope(SqlQueryBuilder qb)
        {
            qb.Push(" and o.completed_at >= ").Bind(startTs).Push(" and o.completed_at < ").Bind(endTs);
            if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
            else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
            if (!caller.Can(SalesViewAllPermission)) qb.Push(" and o.seller_id = ").Bind(caller.UserId);
        }

        var lines = new List<(string Label, string SortKey, long Count, decimal? Qty, decimal Total, decimal? Cost)>();

        if (groupBy is "product" or "category")
        {
            var grpKey = groupBy == "product" ? "p.id, p.sku || ' — ' || p.name" : "c.id, coalesce(c.name, 'Sem categoria')";
            var qb = new SqlQueryBuilder($"""
                select {grpKey}, count(distinct o.id), sum(i.quantity),
                       sum(i.total - i.apportioned_discount), sum(i.quantity * i.unit_cost)
                from active_sales_order o
                join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
                join active_product p on p.company_uuid = i.company_uuid and p.id = i.product_id
                left join active_product_category c on c.company_uuid = p.company_uuid and c.id = p.category_id
                where o.tenant_id = 
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);
            qb.Push(" group by " + grpKey);

            await using var cmd = qb.BuildCommand(conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                lines.Add((r.GetString(1), r.GetString(1), r.GetInt64(2), r.GetDecimal(3), r.GetDecimal(4), FinanceLedgerService.Scale2(r.GetDecimal(5))));
        }
        else if (groupBy == "payment_method")
        {
            var qb = new SqlQueryBuilder("""
                select m.id, m.name, count(distinct o.id), sum(pay.amount)
                from active_sales_order o
                join active_sales_order_payment pay on pay.company_uuid = o.company_uuid and pay.sales_order_id = o.id
                join active_payment_method m on m.company_uuid = pay.company_uuid and m.id = pay.payment_method_id
                where o.tenant_id = 
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);
            qb.Push(" group by m.id, m.name");

            await using var cmd = qb.BuildCommand(conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                lines.Add((r.GetString(1), r.GetString(1), r.GetInt64(2), null, r.GetDecimal(3), null));
        }
        else
        {
            var qb = new SqlQueryBuilder("""
                select o.completed_at, o.seller_id, coalesce(u.name, 'Sem vendedor'),
                       coalesce(nullif(o.customer_name, ''), 'Consumidor final'), o.total, o.total_cost
                from active_sales_order o
                left join custom_user u on u.id = o.seller_id
                where o.tenant_id = 
                """).BindTenant(caller, "o.").Push(" and o.status = 'completed'");
            AppendSalesScope(qb);

            var agg = new Dictionary<string, (string Label, long Count, decimal Total, decimal Cost)>(StringComparer.Ordinal);
            await using var cmd = qb.BuildCommand(conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var day = DateOnly.FromDateTime(r.GetFieldValue<DateTimeOffset>(0).UtcDateTime);
                var dayStr = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var (k, label) = groupBy switch
                {
                    "seller" => (r.IsDBNull(1) ? "" : r.GetGuid(1).ToString(), r.GetString(2)),
                    "customer" => (r.GetString(3), r.GetString(3)),
                    _ => (dayStr, dayStr)
                };

                var cur = agg.TryGetValue(k, out var existing) ? existing : (label, 0L, 0m, 0m);
                agg[k] = (cur.Item1, cur.Item2 + 1, cur.Item3 + r.GetDecimal(4), cur.Item4 + r.GetDecimal(5));
            }

            foreach (var (k, v) in agg)
                lines.Add((v.Label, k, v.Count, null, v.Total, v.Cost));
        }

        lines = groupBy == "day"
            ? lines.OrderBy(l => l.SortKey, StringComparer.Ordinal).ToList()
            : lines.OrderByDescending(l => l.Total).ToList();

        var rows = new List<Dictionary<string, string?>>(lines.Count);
        foreach (var l in lines)
        {
            var row = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["label"] = l.Label,
                ["count"] = l.Count.ToString(CultureInfo.InvariantCulture),
                ["quantity"] = l.Qty.HasValue ? Qty(l.Qty.Value) : null,
                ["total"] = Money(l.Total)
            };
            if (showCost && l.Cost.HasValue)
            {
                var margin = l.Total - l.Cost.Value;
                row["cost"] = Money(l.Cost.Value);
                row["margin"] = Money(margin);
                row["marginPercent"] = l.Total != 0m ? Percent(margin, l.Total) : null;
            }
            rows.Add(row);
        }

        var title = groupBy switch
        {
            "product" => "Produto",
            "category" => "Categoria",
            "seller" => "Vendedor",
            "customer" => "Cliente",
            "payment_method" => "Forma de pagamento",
            _ => "Dia"
        };
        var cols = (showCost ? allColumns : allColumns.Where(c => c.Key is not ("cost" or "margin" or "marginPercent")))
            .Select(c => c.Key == "label" ? c with { Label = title } : c)
            .ToArray();

        return (cols, [.. rows]);
    }

    // ---- 9. sales-orders (detailed)

    private static async Task<Dictionary<string, string?>[]> QuerySalesOrdersAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var status = query["status"].FirstOrDefault()?.Trim();
        var sellerId = caller.Can(SalesViewAllPermission)
            ? ParseGuid(query["sellerId"].FirstOrDefault(), "sellerId")
            : caller.UserId;
        var customerId = ParseGuid(query["customerId"].FirstOrDefault(), "customerId");
        var storeId = ParseGuid(query["storeId"].FirstOrDefault(), "storeId");
        if (storeId.HasValue) caller.RequireStoreAccess(storeId.Value);

        var qb = new SqlQueryBuilder("""
            select o.id, o.code, o.issue_date, coalesce(nullif(o.customer_name, ''), 'Consumidor final'),
                   u.name, o.status, o.discount_amount, o.total
            from active_sales_order o
            left join custom_user u on u.id = o.seller_id
            where o.tenant_id = 
            """).BindTenant(caller, "o.")
              .Push(" and o.issue_date >= ").Bind(from)
              .Push(" and o.issue_date <= ").Bind(to);

        if (!string.IsNullOrEmpty(status)) qb.Push(" and o.status = ").Bind(status);
        if (sellerId.HasValue) qb.Push(" and o.seller_id = ").Bind(sellerId.Value);
        if (customerId.HasValue) qb.Push(" and o.customer_id = ").Bind(customerId.Value);
        if (storeId.HasValue) qb.Push(" and o.store_id = ").Bind(storeId.Value);
        else if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push(" order by o.issue_date, o.number limit 20000");

        var orders = new List<(Guid Id, string Code, DateOnly Date, string Customer, string? Seller, string Status, decimal Disc, decimal Total)>();
        await using (var cmd = qb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                orders.Add((
                    r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2),
                    r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetString(5), r.GetDecimal(6), r.GetDecimal(7)));
            }
        }

        var methodsByOrder = new Dictionary<Guid, List<string>>();
        if (orders.Count > 0)
        {
            var ids = orders.Select(o => o.Id).ToArray();
            await using var pCmd = new NpgsqlCommand("""
                select p.sales_order_id, m.name
                from active_sales_order_payment p
                join active_payment_method m on m.company_uuid = p.company_uuid and m.id = p.payment_method_id
                where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and p.sales_order_id = any($2)
                order by m.sort_order, m.name
                """, conn);
            pCmd.Parameters.AddWithValue(caller.CompanyId);
            pCmd.Parameters.AddWithValue(ids);
            await using var pr = await pCmd.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var oid = pr.GetGuid(0);
                var mName = pr.GetString(1);
                if (!methodsByOrder.TryGetValue(oid, out var list))
                    methodsByOrder[oid] = list = [];
                if (!list.Contains(mName)) list.Add(mName);
            }
        }

        var rows = new List<Dictionary<string, string?>>(orders.Count);
        foreach (var o in orders)
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["code"] = o.Code,
                ["issueDate"] = o.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["customer"] = o.Customer,
                ["seller"] = o.Seller,
                ["status"] = TranslateSalesStatus(o.Status),
                ["methods"] = methodsByOrder.TryGetValue(o.Id, out var list) ? string.Join(", ", list) : string.Empty,
                ["discount"] = Money(o.Disc),
                ["total"] = Money(o.Total)
            });
        }
        return [.. rows];
    }

    // ---- 10. commissions

    private static async Task<Dictionary<string, string?>[]> QueryCommissionsAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var reqUser = ParseGuid(query["userId"].FirstOrDefault(), "userId");
        var sellerFilter = caller.Can(SalesViewAllPermission) ? reqUser : caller.UserId;
        var techFilter = caller.Can(ServiceOrdersViewAllPermission) ? reqUser : caller.UserId;

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var memberPercents = new Dictionary<Guid, decimal>();
        var userNames = new Dictionary<Guid, string>();
        await using (var mCmd = new NpgsqlCommand("""
            select m.user_id, m.commission_percent, u.name
            from membership m
            join custom_user u on u.id = m.user_id
            where m.tenant_id = public.core_tenant($1) and m.company_uuid = public.core_company($1)
            """, conn))
        {
            mCmd.Parameters.AddWithValue(caller.CompanyId);
            await using var r = await mCmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var uid = r.GetGuid(0);
                memberPercents[uid] = r.GetDecimal(1);
                userNames[uid] = r.GetString(2);
            }
        }

        var earned = new Dictionary<string, (string Person, string Role, HashSet<Guid> Docs, decimal Base, decimal Comm)>(StringComparer.Ordinal);
        void Accumulate(string role, Guid userId, Guid docId, decimal amount, decimal pct)
        {
            var key = $"{role}/{userId}";
            if (!earned.TryGetValue(key, out var e))
                e = (userNames.GetValueOrDefault(userId, userId.ToString()), role, [], 0m, 0m);
            e.Docs.Add(docId);
            var comm = Math.Round(amount * pct / 100m, 6, MidpointRounding.AwayFromZero);
            earned[key] = (e.Person, e.Role, e.Docs, e.Base + amount, e.Comm + comm);
        }

        // Seller commissions from completed sales
        var sQb = new SqlQueryBuilder("""
            select o.seller_id, o.id, i.total - i.apportioned_discount, i.commission_percent
            from active_sales_order o
            join active_sales_order_item i on i.company_uuid = o.company_uuid and i.sales_order_id = o.id
            where o.tenant_id = 
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'completed' and o.seller_id is not null and o.completed_at >= ").Bind(startTs)
              .Push(" and o.completed_at < ").Bind(endTs);
        if (sellerFilter.HasValue) sQb.Push(" and o.seller_id = ").Bind(sellerFilter.Value);
        if (caller.HasStoreRestriction) sQb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");

        await using (var cmd = sQb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var seller = r.GetGuid(0);
                var docId = r.GetGuid(1);
                var baseAmt = r.GetDecimal(2);
                var itemPct = r.GetDecimal(3);
                var pct = itemPct > 0m ? itemPct : memberPercents.GetValueOrDefault(seller);
                Accumulate("Vendedor", seller, docId, baseAmt, pct);
            }
        }

        // Technician commissions from delivered service orders
        var tQb = new SqlQueryBuilder("""
            select coalesce(i.technician_id, o.technician_id), o.id, i.total
            from active_service_order o
            join active_service_order_item i on i.company_uuid = o.company_uuid and i.service_order_id = o.id
            where o.tenant_id = 
            """).BindTenant(caller, "o.")
              .Push(" and o.status = 'delivered' and i.kind = 'service' and coalesce(i.technician_id, o.technician_id) is not null")
              .Push(" and o.delivered_at >= ").Bind(startTs)
              .Push(" and o.delivered_at < ").Bind(endTs);
        if (techFilter.HasValue) tQb.Push(" and coalesce(i.technician_id, o.technician_id) = ").Bind(techFilter.Value);
        if (caller.HasStoreRestriction) tQb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");

        await using (var cmd = tQb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
            {
                var tech = r.GetGuid(0);
                var docId = r.GetGuid(1);
                var baseAmt = r.GetDecimal(2);
                Accumulate("Técnico", tech, docId, baseAmt, memberPercents.GetValueOrDefault(tech));
            }
        }

        return earned.Values
            .OrderBy(e => e.Person, StringComparer.Ordinal)
            .ThenBy(e => e.Role, StringComparer.Ordinal)
            .Select(e =>
            {
                var comm = FinanceLedgerService.Scale2(e.Comm);
                return new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["person"] = e.Person,
                    ["role"] = e.Role,
                    ["documents"] = e.Docs.Count.ToString(CultureInfo.InvariantCulture),
                    ["base"] = Money(e.Base),
                    ["percent"] = e.Base != 0m ? Percent(comm, e.Base) : null,
                    ["commission"] = Money(comm)
                };
            })
            .ToArray();
    }

    // ---- 11. service-orders

    private static async Task<Dictionary<string, string?>[]> QueryServiceOrdersAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var techId = caller.Can(ServiceOrdersViewAllPermission)
            ? ParseGuid(query["technicianId"].FirstOrDefault(), "technicianId")
            : caller.UserId;

        var startTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
        var endTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();

        var qb = new SqlQueryBuilder("""
            select o.status, count(*), coalesce(sum(o.total), 0)
            from active_service_order o
            where o.tenant_id = 
            """).BindTenant(caller, "o.")
              .Push(" and o.opened_at >= ").Bind(startTs)
              .Push(" and o.opened_at < ").Bind(endTs);

        if (techId.HasValue) qb.Push(" and o.technician_id = ").Bind(techId.Value);
        if (caller.HasStoreRestriction) qb.Push(" and o.store_id = any(").Bind(caller.Access.StoreIds).Push(")");
        qb.Push(" group by o.status");

        var byStatus = new Dictionary<string, (long Count, decimal Total)>(StringComparer.Ordinal);
        await using (var cmd = qb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                byStatus[r.GetString(0)] = (r.GetInt64(1), r.GetDecimal(2));
        }

        var rows = new List<Dictionary<string, string?>>();
        foreach (var st in ServiceOrderStatuses)
        {
            if (!byStatus.TryGetValue(st, out var val) || val.Count == 0) continue;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["status"] = TranslateServiceOrderStatus(st),
                ["count"] = val.Count.ToString(CultureInfo.InvariantCulture),
                ["total"] = Money(val.Total)
            });
        }
        return [.. rows];
    }

    // ---- 12. financial-titles

    private static async Task<Dictionary<string, string?>[]> QueryFinancialTitlesAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var kind = query["kind"].FirstOrDefault()?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(kind) && kind is not ("receivable" or "payable"))
            throw ProblemException.Invalid("kind", "Use receivable ou payable.");

        var status = query["status"].FirstOrDefault()?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(status) && status is not ("open" or "partial" or "paid" or "cancelled"))
            throw ProblemException.Invalid("status", "Use open, partial, paid ou cancelled.");

        var partnerId = ParseGuid(query["partnerId"].FirstOrDefault(), "partnerId");

        var qb = new SqlQueryBuilder("""
            select i.status, i.due_date, p.name, t.code, i.installment_number, i.installments_count,
                   t.document_number, t.description, i.amount, i.paid_amount, i.credited_amount
            from active_financial_title t
            join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
            left join active_partner p on p.company_uuid = t.company_uuid and p.id = t.partner_id
            where t.tenant_id = 
            """).BindTenant(caller, "t.")
              .Push(" and i.due_date >= ").Bind(from)
              .Push(" and i.due_date <= ").Bind(to);

        if (!string.IsNullOrEmpty(kind)) qb.Push(" and t.kind = ").Bind(kind);
        if (!string.IsNullOrEmpty(status)) qb.Push(" and i.status = ").Bind(status);
        else qb.Push(" and i.status <> 'cancelled'");
        if (partnerId.HasValue) qb.Push(" and t.partner_id = ").Bind(partnerId.Value);

        qb.Push("""
             order by case i.status when 'open' then 0 when 'partial' then 1 when 'paid' then 2 else 3 end,
                      i.due_date, t.number, i.installment_number
             limit 20000
            """);

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = qb.BuildCommand(conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var st = r.GetString(0);
            var amt = r.GetDecimal(8);
            var paid = r.GetDecimal(9);
            var rem = st == "cancelled" ? 0m : amt - paid - r.GetDecimal(10);
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["group"] = TranslateFinancialStatus(st),
                ["dueDate"] = r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["partner"] = r.IsDBNull(2) ? null : r.GetString(2),
                ["code"] = $"{r.GetString(3)} {r.GetInt16(4)}/{r.GetInt16(5)}",
                ["document"] = r.IsDBNull(6) ? null : r.GetString(6),
                ["description"] = r.GetString(7),
                ["amount"] = Money(amt),
                ["paid"] = Money(paid),
                ["remaining"] = Money(rem)
            });
        }
        return [.. rows];
    }

    // ---- 13. cash-flow

    private static async Task<Dictionary<string, string?>[]> QueryCashFlowAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accountId = ParseGuid(query["accountId"].FirstOrDefault(), "accountId");
        var mode = (query["mode"].FirstOrDefault() ?? "realized").Trim().ToLowerInvariant();
        if (mode is not ("realized" or "projected"))
            throw ProblemException.Invalid("mode", "Use realized ou projected.");

        var openQb = new SqlQueryBuilder("select coalesce(sum(a.opening_balance), 0) from active_financial_account a where a.tenant_id = ")
            .BindTenant(caller, "a.");
        if (accountId.HasValue) openQb.Push(" and a.id = ").Bind(accountId.Value);

        decimal opening;
        await using (var cmd = openQb.BuildCommand(conn))
            opening = (decimal)(await cmd.ExecuteScalarAsync(ct) ?? 0m);

        var beforeQb = new SqlQueryBuilder("""
            select coalesce(sum(case when t.direction = 'credit' then t.amount else -t.amount end), 0)
            from financial_transaction t
            where t.tenant_id = 
            """).BindTenant(caller, "t.").Push(" and t.transaction_date < ").Bind(from);
        if (accountId.HasValue) beforeQb.Push(" and t.account_id = ").Bind(accountId.Value);
        else beforeQb.Push(" and t.kind <> 'transfer'");

        await using (var cmd = beforeQb.BuildCommand(conn))
            opening += (decimal)(await cmd.ExecuteScalarAsync(ct) ?? 0m);

        var days = new SortedDictionary<DateOnly, (decimal In, decimal Out)>();
        void AddDay(DateOnly d, decimal inflow, decimal outflow)
        {
            var cur = days.TryGetValue(d, out var v) ? v : (0m, 0m);
            days[d] = (cur.Item1 + inflow, cur.Item2 + outflow);
        }

        var periodQb = new SqlQueryBuilder("""
            select t.transaction_date,
                   sum(case when t.direction = 'credit' then t.amount else 0 end),
                   sum(case when t.direction = 'debit' then t.amount else 0 end)
            from financial_transaction t
            where t.tenant_id = 
            """).BindTenant(caller, "t.")
              .Push(" and t.transaction_date >= ").Bind(from)
              .Push(" and t.transaction_date <= ").Bind(to);
        if (accountId.HasValue) periodQb.Push(" and t.account_id = ").Bind(accountId.Value);
        else periodQb.Push(" and t.kind <> 'transfer'");
        periodQb.Push(" group by t.transaction_date");

        await using (var cmd = periodQb.BuildCommand(conn))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                AddDay(r.GetFieldValue<DateOnly>(0), r.GetDecimal(1), r.GetDecimal(2));
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (mode == "projected" && to >= today)
        {
            var projStart = today > from ? today : from;
            await using var pCmd = new NpgsqlCommand("""
                select i.due_date, t.kind, sum(i.amount - i.paid_amount - i.credited_amount)
                from active_financial_title t
                join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
                where t.tenant_id = public.core_tenant($1) and t.company_uuid = public.core_company($1) and i.status in ('open', 'partial')
                  and i.due_date >= $2 and i.due_date <= $3
                group by i.due_date, t.kind
                """, conn);
            pCmd.Parameters.AddWithValue(caller.CompanyId);
            pCmd.Parameters.AddWithValue(projStart);
            pCmd.Parameters.AddWithValue(to);
            await using var pr = await pCmd.ExecuteReaderAsync(ct);
            while (await pr.ReadAsync(ct))
            {
                var d = pr.GetFieldValue<DateOnly>(0);
                var amt = pr.GetDecimal(2);
                if (pr.GetString(1) == "receivable") AddDay(d, amt, 0m);
                else AddDay(d, 0m, amt);
            }
        }

        var balance = opening;
        var rows = new List<Dictionary<string, string?>>(days.Count);
        foreach (var (d, flow) in days)
        {
            var net = flow.In - flow.Out;
            balance += net;
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["date"] = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["inflow"] = Money(flow.In),
                ["outflow"] = Money(flow.Out),
                ["net"] = Money(net),
                ["balance"] = Money(balance)
            });
        }
        return [.. rows];
    }

    // ---- 14. dre

    private static async Task<ReportQueryResult> QueryDreAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] columns, IQueryCollection query, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var monthRaw = query["month"].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(monthRaw))
        {
            if (!DateOnly.TryParseExact(monthRaw + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
                throw ProblemException.Invalid("month", "Informe o mês (AAAA-MM).");
            from = m;
            to = m.AddMonths(1).AddDays(-1);
        }

        var categories = new List<(Guid Id, string Code, string Name, string Kind, string? Group)>();
        await using (var cmd = new NpgsqlCommand("""
            select id, coalesce(code, ''), name, kind, dre_group
            from active_financial_category
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and parent_id is not null
            order by code, name
            """, conn))
        {
            cmd.Parameters.AddWithValue(caller.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                categories.Add((r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
        }

        var amounts = new Dictionary<Guid, decimal>();
        await using (var cmd = new NpgsqlCommand("""
            select category_id, sum(total_amount)
            from active_financial_title
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and status <> 'cancelled'
              and coalesce(competence_date, issue_date) between $2 and $3
            group by category_id
            """, conn))
        {
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(from);
            cmd.Parameters.AddWithValue(to);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var cid = r.GetGuid(0);
                amounts[cid] = amounts.GetValueOrDefault(cid) + r.GetDecimal(1);
            }
        }

        await using (var cmd = new NpgsqlCommand("""
            select t.category_id, c.kind, sum(case when t.direction = 'credit' then t.amount else -t.amount end)
            from financial_transaction t
            join active_financial_category c on c.company_uuid = t.company_uuid and c.id = t.category_id
            where t.tenant_id = public.core_tenant($1) and t.company_uuid = public.core_company($1) and t.kind <> 'settlement'
              and not exists (
                  select 1 from financial_transaction rev
                  where rev.tenant_id = public.core_tenant($1) and rev.company_uuid = public.core_company($1) and rev.id = t.reversal_of and rev.kind = 'settlement'
              )
              and t.transaction_date between $2 and $3
            group by t.category_id, c.kind
            """, conn))
        {
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(from);
            cmd.Parameters.AddWithValue(to);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var cid = r.GetGuid(0);
                var signed = r.GetDecimal(2);
                var delta = r.GetString(1) != "income" ? -signed : signed;
                amounts[cid] = amounts.GetValueOrDefault(cid) + delta;
            }
        }

        var groupTotals = DreGroups.ToDictionary(g => g.Group, _ => 0m, StringComparer.Ordinal);
        var groupLines = DreGroups.ToDictionary(g => g.Group, _ => new List<(string Label, decimal Amount)>(), StringComparer.Ordinal);

        foreach (var cat in categories)
        {
            if (!amounts.TryGetValue(cat.Id, out var amt) || amt == 0m) continue;
            var grp = cat.Group is not null && groupTotals.ContainsKey(cat.Group) ? cat.Group : "other";
            var signedAmt = cat.Kind != "income" ? -amt : amt;
            groupTotals[grp] += signedAmt;
            groupLines[grp].Add(($"    {cat.Code} {cat.Name}".TrimEnd(), signedAmt));
        }

        var gross = groupTotals["gross_revenue"];
        var rows = new List<Dictionary<string, string?>>();
        void PushLine(string label, decimal amount)
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["line"] = label,
                ["amount"] = Money(amount),
                ["percent"] = gross == 0m ? null : Percent(amount, gross)
            });
        }

        var running = 0m;
        foreach (var (grp, label) in DreGroups)
        {
            PushLine(label, groupTotals[grp]);
            foreach (var (catLabel, catAmt) in groupLines[grp])
                PushLine(catLabel, catAmt);

            running += groupTotals[grp];
            switch (grp)
            {
                case "deductions": PushLine("= Receita líquida", running); break;
                case "cogs": PushLine("= Lucro bruto", running); break;
                case "operating_expenses": PushLine("= Resultado operacional", running); break;
            }
        }
        PushLine("= Resultado líquido", running);

        return new(columns, [.. rows], [$"Período: {Cells.Day(from)} a {Cells.Day(to)}"]);
    }

    // ---- 15. aging

    private static async Task<Dictionary<string, string?>[]> QueryAgingAsync(
        NpgsqlConnection conn, CallerContext caller, IQueryCollection query, CancellationToken ct)
    {
        var kind = (query["kind"].FirstOrDefault() ?? "receivable").Trim().ToLowerInvariant();
        if (kind is not ("receivable" or "payable"))
            throw ProblemException.Invalid("kind", "Use receivable ou payable.");

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await using var cmd = new NpgsqlCommand("""
            select coalesce(p.name, 'Sem parceiro'), i.due_date, i.amount - i.paid_amount - i.credited_amount
            from active_financial_title t
            join active_financial_installment i on i.company_uuid = t.company_uuid and i.title_id = t.id
            left join active_partner p on p.company_uuid = t.company_uuid and p.id = t.partner_id
            where t.tenant_id = public.core_tenant($1) and t.company_uuid = public.core_company($1) and i.status in ('open', 'partial') and t.kind = $2 and i.due_date < $3
            """, conn);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.AddWithValue(today);

        var buckets = new Dictionary<string, (decimal D30, decimal D60, decimal D90, decimal Over90)>(StringComparer.Ordinal);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var partner = r.GetString(0);
            var due = r.GetFieldValue<DateOnly>(1);
            var rem = r.GetDecimal(2);
            var late = today.DayNumber - due.DayNumber;
            var cur = buckets.TryGetValue(partner, out var b) ? b : (D30: 0m, D60: 0m, D90: 0m, Over90: 0m);
            buckets[partner] = late <= 30
                ? (cur.D30 + rem, cur.D60, cur.D90, cur.Over90)
                : late <= 60
                    ? (cur.D30, cur.D60 + rem, cur.D90, cur.Over90)
                    : late <= 90
                        ? (cur.D30, cur.D60, cur.D90 + rem, cur.Over90)
                        : (cur.D30, cur.D60, cur.D90, cur.Over90 + rem);
        }

        return buckets
            .Select(kv => (Partner: kv.Key, kv.Value.D30, kv.Value.D60, kv.Value.D90, kv.Value.Over90, Total: kv.Value.D30 + kv.Value.D60 + kv.Value.D90 + kv.Value.Over90))
            .OrderByDescending(x => x.Total)
            .Select(x => new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["partner"] = x.Partner,
                ["days30"] = Money(x.D30),
                ["days60"] = Money(x.D60),
                ["days90"] = Money(x.D90),
                ["over90"] = Money(x.Over90),
                ["total"] = Money(x.Total)
            })
            .ToArray();
    }

    // ---- 16. cash-session

    private static async Task<ReportQueryResult> QueryCashSessionAsync(
        NpgsqlConnection conn, CallerContext caller, ReportColumnDef[] columns, IQueryCollection query, CancellationToken ct)
    {
        var sessionId = ParseGuid(query["sessionId"].FirstOrDefault(), "sessionId")
            ?? throw ProblemException.Invalid("sessionId", "Obrigatório.");

        Guid storeId, operatorId;
        decimal openingAmount;
        await using (var sCmd = new NpgsqlCommand(
            "select store_id, operator_id, opening_amount from cash_session where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2", conn))
        {
            sCmd.Parameters.AddWithValue(caller.CompanyId);
            sCmd.Parameters.AddWithValue(sessionId);
            await using var r = await sCmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Sessão de caixa não encontrada.");
            storeId = r.GetGuid(0);
            operatorId = r.GetGuid(1);
            openingAmount = r.GetDecimal(2);
        }

        caller.RequireStoreAccess(storeId);
        if (operatorId != caller.UserId && !caller.Can(CashSessionsEndpoints.ReadAllPermission))
            throw ProblemException.Forbidden("forbidden", "Sem acesso a este caixa.");

        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = new NpgsqlCommand("""
            select pm.name, coalesce(sum(p.amount), 0)
            from active_sales_order_payment p
            join active_sales_order o on o.company_uuid = p.company_uuid and o.id = p.sales_order_id
            join active_payment_method pm on pm.company_uuid = p.company_uuid and pm.id = p.payment_method_id
            where p.tenant_id = public.core_tenant($1) and p.company_uuid = public.core_company($1) and o.cash_session_id = $2 and o.status = 'completed'
            group by pm.id, pm.name, pm.sort_order
            order by pm.sort_order, pm.name
            """, conn);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(sessionId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["method"] = reader.GetString(0),
                ["amount"] = Money(reader.GetDecimal(1))
            });
        }
        return new(columns, [.. rows], null, [$"Abertura: {Cells.Brl(openingAmount)}"]);
    }

    // ---- Legacy report queries preserved

    private static async Task<Dictionary<string, string?>[]> QueryLegacySalesByPeriodAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = new NpgsqlCommand("""
            select code, issue_date, coalesce(customer_name, 'Consumidor Final'), subtotal, discount_amount, total
            from active_sales_order
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and status = 'completed' and issue_date >= $2 and issue_date <= $3
            order by issue_date, code
            limit 20000
            """, conn);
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
        return [.. rows];
    }

    private static async Task<Dictionary<string, string?>[]> QueryLegacyFinancialInstallmentsAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = new NpgsqlCommand("""
            select t.code, t.kind, t.description, i.due_date, i.status, i.amount, i.paid_amount, i.credited_amount
            from active_financial_installment i
            join active_financial_title t on t.company_uuid = i.company_uuid and t.id = i.title_id
            where i.tenant_id = public.core_tenant($1) and i.company_uuid = public.core_company($1) and i.due_date >= $2 and i.due_date <= $3
            order by i.due_date, t.code
            limit 20000
            """, conn);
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
                ["paidAmount"] = Money(r.GetDecimal(6)),
                ["creditedAmount"] = Money(r.GetDecimal(7))
            });
        }
        return [.. rows];
    }

    private static async Task<Dictionary<string, string?>[]> QueryLegacyDreSummaryAsync(
        NpgsqlConnection conn, CallerContext caller, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = new List<Dictionary<string, string?>>();
        await using var cmd = new NpgsqlCommand("""
            select coalesce(c.dre_group, 'other'), c.name, c.kind, coalesce(sum(t.amount), 0)
            from financial_transaction t
            join active_financial_category c on c.company_uuid = t.company_uuid and c.id = t.category_id
            where t.tenant_id = public.core_tenant($1) and t.company_uuid = public.core_company($1) and t.reversed_at is null and t.transaction_date >= $2 and t.transaction_date <= $3
            group by c.dre_group, c.name, c.kind
            order by c.kind desc, c.name
            """, conn);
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
        return [.. rows];
    }

    // ---- Parsing & Formatting helpers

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

    private static DateOnly? ParseDate(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            throw ProblemException.Invalid(field, "Informe a data (AAAA-MM-DD).");
        return d;
    }

    private static Guid? ParseGuid(string? raw, string field)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!Guid.TryParse(raw.Trim(), out var id))
            throw ProblemException.Invalid(field, "Valor inválido.");
        return id;
    }

    private static bool ParseBool(string? raw, string field, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        return raw.Trim().ToLowerInvariant() switch
        {
            "true" => true,
            "false" => false,
            _ => throw ProblemException.Invalid(field, "Use true ou false.")
        };
    }

    private static decimal ParseDecimal(string? raw, string field, decimal defaultValue)
    {
        if (string.IsNullOrWhiteSpace(raw)) return defaultValue;
        if (!decimal.TryParse(raw.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
            throw ProblemException.Invalid(field, "Valor inválido.");
        return d;
    }

    private static string Money(decimal v) => FinanceLedgerService.Scale2(v).ToString("0.00", CultureInfo.InvariantCulture);
    private static string Qty(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture);
    private static string Percent(decimal part, decimal whole) =>
        whole == 0m ? "0.00" : Math.Round((part * 100m) / whole, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    private static string TranslateSalesStatus(string s) => s switch
    {
        "draft" => "Rascunho",
        "quote" => "Orçamento",
        "confirmed" => "Confirmado",
        "completed" => "Concluído",
        "cancelled" => "Cancelado",
        "expired" => "Expirado",
        _ => s
    };

    private static string TranslateServiceOrderStatus(string s) => s switch
    {
        "open" => "Aberta",
        "diagnosing" => "Em diagnóstico",
        "awaiting_approval" => "Aguardando aprovação",
        "approved" => "Aprovada",
        "in_progress" => "Em execução",
        "awaiting_parts" => "Aguardando peças",
        "completed" => "Concluída",
        "delivered" => "Entregue",
        "cancelled" => "Cancelada",
        _ => s
    };

    private static string TranslateFinancialStatus(string s) => s switch
    {
        "open" => "Em aberto",
        "partial" => "Parcial",
        "paid" => "Pago",
        "cancelled" => "Cancelado",
        _ => s
    };

    private static string TranslateStockReason(string s) => s switch
    {
        "initial" => "Saldo inicial",
        "purchase" => "Compra",
        "sale" => "Venda",
        "sale_return" => "Devolução de venda",
        "service_order" => "Ordem de serviço",
        "service_order_return" => "Estorno de OS",
        "adjustment" => "Ajuste",
        "transfer_in" => "Transferência (entrada)",
        "transfer_out" => "Transferência (saída)",
        "inventory" => "Inventário",
        "loss" => "Perda",
        "internal_use" => "Uso interno",
        "reversal" => "Estorno",
        _ => s
    };
}
