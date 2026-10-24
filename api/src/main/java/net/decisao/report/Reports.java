package net.decisao.report;

import java.util.List;

/**
 * The catalog of 04 §12.2, in its order. Each report has the template {id}.jrxml in
 * src/main/jasperreports.
 */
final class Reports {

    static final List<Report> ALL = List.of(new PriceListReport(), new StockPositionReport(),
            new StockValuationReport(), new StockMovementsReport(), new LowStockReport(),
            new InventoryCountSheetReport(), new AbcCurveReport(), new SalesReport(), new SalesOrdersReport(),
            new CommissionsReport(), new ServiceOrdersReport(), new FinancialTitlesReport(), new CashFlowReport(),
            new DreReport(), new AgingReport(), new CashSessionReport());

    private Reports() {
    }
}
