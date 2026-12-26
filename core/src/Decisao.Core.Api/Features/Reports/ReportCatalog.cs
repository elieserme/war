using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    // Build the entries in client display order before serializing them. Keep dependent fields in this file.
    private static readonly string[] SupportedFormats = ["json", "csv", "pdf"];

    public static readonly ReportCatalogEntry[] Catalog =
    [
        DefinePriceList(),
        DefineStockPosition(),
        DefineStockValuation(),
        DefineStockMovements(),
        DefineLowStock(),
        DefineInventoryCountSheet(),
        DefineAbcCurve(),
        DefineSalesSummary(),
        DefineSalesOrders(),
        DefineCommissions(),
        DefineServiceOrders(),
        DefineFinancialTitles(),
        DefineCashFlow(),
        DefineDreReport(),
        DefineAging(),
        DefineCashSession(),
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
    private static readonly PrecompressedDocument FullCatalog = new(BuildFullCatalogBytes());

    private static byte[][] BuildEntryBytes()
    {
        var result = new byte[Catalog.Length][];
        for (var i = 0; i < Catalog.Length; i++)
            result[i] = JsonSerializer.SerializeToUtf8Bytes(Catalog[i], AppJsonContext.Default.ReportCatalogEntry);
        return result;
    }

    private static byte[] BuildFullCatalogBytes() =>
        JsonSerializer.SerializeToUtf8Bytes(Catalog, AppJsonContext.Default.ReportCatalogEntryArray);

    private static ReportCatalogEntry? FindReportDefinition(string reportId) =>
        Catalog.FirstOrDefault(r => r.Id == reportId)
        ?? LegacyCatalog.FirstOrDefault(r => r.Id == reportId);
}
