using Decisao.Api.Features.Enums;
using static Decisao.Api.Features.Reports.ColumnKind;
using static Decisao.Api.Features.Reports.Param;

namespace Decisao.Api.Features.Reports;

/// <summary>The catalog of 04 §12.2, in its order</summary>
public static class ReportCatalog
{
    public const string SalesViewAll = "sales.view_all";
    public const string ViewCost = "products.view_cost";

    private static Column C(string key, string label) => new(key, label);

    private static Column T(string key, string label, ColumnKind kind) => new(key, label, kind);

    private static Column M(string key, string label) => Column.Money(key, label);

    public static readonly IReadOnlyList<Report> All =
    [
        new("price-list", "Lista de preços", "Preços de venda e promocionais por categoria", "lista-de-precos",
            new("products.read"),
            [C("sku", "SKU"), C("barcode", "Código de barras"), C("name", "Produto"), C("unit", "Un."),
                T("salePrice", "Preço", Money), T("promoPrice", "Promoção", Money), T("available", "Disponível", Quantity),
                T("cost", "Custo médio", Money), T("margin", "Margem %", Percent)],
            [Of("categoryId", "Categoria", ParamKind.Uuid), Of("brandId", "Marca", ParamKind.Uuid),
                Choice("kind", "Tipo", "all", "product", "service", "all"), Flag("activeOnly", "Somente ativos", true),
                Flag("withStock", "Com estoque", false), Of("storeId", "Loja (estoque)", ParamKind.Uuid),
                Flag("withCost", "Com custo", false), Choice("orderBy", "Ordem", "name", "name", "sku", "category")],
            StockReports.PriceList, Group: "Categoria"),
        new("stock-position", "Posição de estoque", "Físico, reservado e disponível por depósito", "posicao-de-estoque",
            new("reports.stock"),
            [C("sku", "SKU"), C("name", "Produto"), C("unit", "Un."), C("warehouse", "Depósito"), T("quantity", "Físico", Quantity),
                T("reserved", "Reservado", Quantity), T("available", "Disponível", Quantity), T("minStock", "Mínimo", Quantity),
                C("location", "Localização")],
            [Of("warehouseId", "Depósito", ParamKind.Uuid), Of("categoryId", "Categoria", ParamKind.Uuid),
                Flag("nonZero", "Sem saldo zero", true), Flag("belowMin", "Abaixo do mínimo", false)],
            StockReports.Position, Landscape: true),
        new("stock-valuation", "Valorização do estoque", "Estoque ao custo médio, por categoria", "valorizacao-do-estoque",
            new("reports.stock", WithCost: true),
            [C("sku", "SKU"), C("name", "Produto"), C("unit", "Un."), T("quantity", "Quantidade", Quantity),
                T("averageCost", "Custo médio", Money), M("total", "Total")],
            [Of("warehouseId", "Depósito", ParamKind.Uuid), Of("categoryId", "Categoria", ParamKind.Uuid)],
            StockReports.Valuation, Group: "Categoria"),
        new("stock-movements", "Movimentação de estoque (kardex)", "Saldo inicial, movimentos e saldo final", "movimentacao-de-estoque",
            new("reports.stock"),
            [T("occurredAt", "Data", ColumnKind.DateTime), C("reason", "Motivo"), C("document", "Documento"), C("notes", "Observação"),
                T("in", "Entrada", Quantity), T("out", "Saída", Quantity), T("balance", "Saldo", Quantity),
                T("averageCost", "Custo médio", Money)],
            [Of("productId", "Produto", ParamKind.Uuid), Of("warehouseId", "Depósito", ParamKind.Uuid),
                Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date),
                Enumerated("reason", "Motivo", false, "stockMovementReason")],
            StockReports.Movements, Landscape: true, Group: "Produto · depósito"),
        new("low-stock", "Estoque baixo", "Abaixo do mínimo, com sugestão de compra", "estoque-baixo",
            new("reports.stock"),
            [C("sku", "SKU"), C("name", "Produto"), C("unit", "Un."), T("available", "Disponível", Quantity),
                T("minStock", "Mínimo", Quantity), T("maxStock", "Máximo", Quantity), T("suggestion", "Comprar", Quantity)],
            [Of("warehouseId", "Depósito", ParamKind.Uuid)],
            StockReports.Low),
        new("inventory-count-sheet", "Folha de contagem", "Itens do inventário para a contagem manual", "folha-de-contagem",
            new("stock.inventory"),
            [C("sku", "SKU"), C("barcode", "Código de barras"), C("name", "Produto"), C("unit", "Un."), C("location", "Localização"),
                C("counted", "Contado")],
            [Need("countId", "Inventário", ParamKind.Uuid)],
            StockReports.CountSheet),
        new("abc-curve", "Curva ABC", "Produtos por faturamento, quantidade ou margem, nas classes A, B e C", "curva-abc",
            new("reports.sales"),
            [T("rank", "#", Integer), C("sku", "SKU"), C("name", "Produto"), Column.Summed("quantity", "Quantidade", Quantity),
                M("revenue", "Faturamento"), M("margin", "Margem"), T("percent", "%", Percent), T("cumulative", "% acumulado", Percent),
                C("abcClass", "Classe")],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date),
                Choice("criterion", "Critério", "revenue", "revenue", "quantity", "margin"),
                Of("storeId", "Loja", ParamKind.Uuid), Of("categoryId", "Categoria", ParamKind.Uuid),
                Number("thresholdA", "Limite A (%)", "80"), Number("thresholdB", "Limite B (%)", "95"),
                Flag("includeZero", "Incluir sem venda", false)],
            SalesReports.AbcCurve, Landscape: true),
        new("sales", "Vendas", "Vendas concluídas agregadas por dia, produto, vendedor e outros", "vendas",
            new("reports.sales"),
            [C("label", "Descrição"), Column.Summed("count", "Vendas", Integer), T("quantity", "Quantidade", Quantity),
                M("total", "Total"), M("cost", "Custo"), M("margin", "Margem"), T("marginPercent", "Margem %", Percent)],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date),
                Choice("groupBy", "Agrupar por", "day", "day", "product", "category", "seller", "customer", "payment_method"),
                Of("storeId", "Loja", ParamKind.Uuid)],
            SalesReports.Sales, Landscape: true),
        new("sales-orders", "Vendas detalhadas", "Cada venda com cliente, vendedor e pagamentos", "vendas-detalhadas",
            new("reports.sales"),
            [C("code", "Número"), T("issueDate", "Data", Date), C("customer", "Cliente"), C("seller", "Vendedor"),
                C("status", "Situação"), C("methods", "Pagamento"), M("discount", "Desconto"), M("total", "Total")],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date),
                Enumerated("status", "Situação", false, "salesOrderStatus"), Of("sellerId", "Vendedor", ParamKind.Uuid),
                Of("customerId", "Cliente", ParamKind.Uuid), Of("storeId", "Loja", ParamKind.Uuid)],
            SalesReports.Orders, Landscape: true),
        new("commissions", "Comissões", "Comissões de vendedores e técnicos no período", "comissoes",
            new("reports.sales"),
            [C("person", "Nome"), C("role", "Função"), Column.Summed("documents", "Documentos", Integer), M("base", "Base"),
                T("percent", "% médio", Percent), M("commission", "Comissão")],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date),
                Of("userId", "Vendedor ou técnico", ParamKind.Uuid)],
            SalesReports.Commissions),
        new("service-orders", "Ordens de serviço", "OS por situação, tempo médio e faturamento", "ordens-de-servico",
            new("reports.sales"),
            [C("status", "Situação"), Column.Summed("count", "Quantidade", Integer), M("total", "Valor")],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date), Of("technicianId", "Técnico", ParamKind.Uuid)],
            SalesReports.ServiceOrders),
        new("financial-titles", "Contas a pagar e receber", "Parcelas por vencimento, com totais por situação", "contas",
            new("reports.financial"),
            [T("dueDate", "Vencimento", Date), C("partner", "Parceiro"), C("code", "Título"), C("document", "Documento"),
                C("description", "Descrição"), M("amount", "Valor"), M("paid", "Pago"), M("remaining", "Saldo")],
            [Listed("kind", "Tipo", true, "receivable", "payable"), Need("dateFrom", "De", ParamKind.Date),
                Need("dateTo", "Até", ParamKind.Date), Listed("status", "Situação", false, "open", "partial", "paid", "cancelled"),
                Of("partnerId", "Parceiro", ParamKind.Uuid)],
            FinancialReports.Titles, Landscape: true, Group: "Situação"),
        new("cash-flow", "Fluxo de caixa", "Entradas, saídas e saldo por dia", "fluxo-de-caixa",
            new("reports.financial"),
            [T("date", "Data", Date), M("inflow", "Entradas"), M("outflow", "Saídas"), M("net", "Resultado"), T("balance", "Saldo", Money)],
            [Need("dateFrom", "De", ParamKind.Date), Need("dateTo", "Até", ParamKind.Date), Of("accountId", "Conta", ParamKind.Uuid),
                Choice("mode", "Modo", "realized", "realized", "projected")],
            FinancialReports.CashFlow),
        new("dre", "DRE simplificado", "Demonstração do resultado por competência", "dre",
            new("reports.financial"),
            [C("line", "Conta"), T("amount", "Valor", Money), T("percent", "% da receita", Percent)],
            [Of("month", "Mês", ParamKind.Month), Of("dateFrom", "De", ParamKind.Date), Of("dateTo", "Até", ParamKind.Date)],
            FinancialReports.Dre),
        new("aging", "Vencidos por faixa", "Saldo vencido por parceiro, por dias de atraso", "vencidos-por-faixa",
            new("reports.financial"),
            [C("partner", "Parceiro"), M("days30", "1–30 dias"), M("days60", "31–60 dias"), M("days90", "61–90 dias"),
                M("over90", "Mais de 90"), M("total", "Total")],
            [Listed("kind", "Tipo", true, "receivable", "payable")],
            FinancialReports.Aging),
        new("cash-session", "Fechamento de caixa", "Vendas por forma de pagamento e conferência do dinheiro", "fechamento-de-caixa",
            new("", CashSession: true),
            [C("method", "Forma de pagamento"), M("amount", "Valor")],
            [Need("sessionId", "Sessão de caixa", ParamKind.Uuid)],
            FinancialReports.CashSession),
    ];

    public static Report? Find(string id) => All.FirstOrDefault(r => r.Id == id);

    /// <summary>The columns of the report less the keys</summary>
    public static List<Column> Without(IEnumerable<Column> columns, params string[] keys) =>
        columns.Where(c => !keys.Contains(c.Key)).ToList();

    public static string? Label(string name, string? value) => value is null ? null : EnumCatalog.Label(name, value);

    public static object? LabelOf(string name, object? value) => value is string s ? EnumCatalog.Label(name, s) : null;

    /// <summary>
    /// Completed in the period, in the store; without sales.view_all, only the user's own
    /// sales
    /// </summary>
    public static ReportSql CompletedSales(this ReportSql sql, ReportContext c) =>
        sql.And("o.completed_at >= ?", c.Start).And("o.completed_at < ?", c.End).And("o.store_id = ?", c.Uuid("storeId"))
            .And("o.seller_id = ?", c.Can(SalesViewAll) ? null : c.UserId);

    /// <summary>part of whole as 12,34%</summary>
    public static string Share(decimal part, decimal whole) =>
        (whole == 0 ? 0.00m : Cells.PercentOf(part, whole)).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
            .Replace('.', ',') + "%";
}
