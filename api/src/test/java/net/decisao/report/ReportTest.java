package net.decisao.report;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.not;
import static org.hamcrest.Matchers.startsWith;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.List;
import java.util.Map;

import org.apache.pdfbox.Loader;
import org.apache.pdfbox.pdmodel.PDDocument;
import org.apache.pdfbox.text.PDFTextStripper;
import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Reports in JSON, CSV and PDF from the same query (04 §12.2, 02 §17)
@QuarkusTest
class ReportTest {

    static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    static String unit(Session owner, String code) {
        return as(owner).get("/v1/units?code=" + code).then().extract().path("[0].id");
    }

    // The text of a PDF report, as a reader would show it
    static String pdf(Session session, String path) {
        byte[] body = as(session).get(path).then().statusCode(200)
                .header("Content-Type", startsWith("application/pdf"))
                .header("Cache-Control", "no-store")
                .extract().asByteArray();
        String start = new String(body, 0, Math.min(body.length, 200), StandardCharsets.ISO_8859_1);
        assertTrue(start.startsWith("%PDF-"), start);
        try (PDDocument document = Loader.loadPDF(body)) {
            return new PDFTextStripper().getText(document);
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
    }

    @Test
    void thePriceListInTheThreeFormats() {
        Session owner = Api.signup("Loja A");
        String category = create(owner, "/v1/product-categories", Map.of("name", "Acessórios"));
        create(owner, "/v1/products", Map.of("sku", "CAPA", "name", "Capa de silicone", "unitId", unit(owner, "UN"),
                "categoryId", category, "salePrice", "1234.5", "costPrice", "10"));
        create(owner, "/v1/products", Map.of("sku", "PEL", "name", "Película", "unitId", unit(owner, "UN"),
                "salePrice", "20"));

        as(owner).get("/v1/reports").then().statusCode(200)
                .body("id", hasItem("price-list"))
                .body("find { it.id == 'price-list' }.params.name", hasItem("categoryId"));
        as(owner).get("/v1/reports/price-list").then().statusCode(200)
                .body("rows.name", contains("Capa de silicone", "Película"))
                .body("rows.group", contains("Acessórios", "Sem categoria"))
                .body("rows[0].salePrice", equalTo("1234.50"))
                .body("columns.key", not(hasItem("cost")))
                .body("totals.count", equalTo(2));
        as(owner).get("/v1/reports/price-list?withCost=true").then()
                .body("columns.key", hasItem("margin"));

        String csv = as(owner).get("/v1/reports/price-list?format=csv").then().statusCode(200)
                .header("Content-Disposition", startsWith("attachment; filename=\"lista-de-precos-"))
                .extract().asString();
        assertTrue(csv.startsWith("﻿Categoria;SKU;"), csv);
        assertTrue(csv.contains("Acessórios;CAPA;;Capa de silicone;UN;1234,50;"), csv);

        String text = pdf(owner, "/v1/reports/price-list?format=pdf&categoryId=" + category);
        assertTrue(text.contains("Lista de preços"), text);
        assertTrue(text.contains("Categoria: Acessórios"), text);
        assertTrue(text.contains("Capa de silicone"), text);
        assertTrue(text.contains("R$ 1.234,50"), text);
        assertTrue(text.contains("Página 1 de 1"), text);
        assertTrue(!text.contains("Película"), text);
    }

    @Test
    void anEmptyReportIsAPdfWithTheMessage() {
        Session owner = Api.signup("Loja A");
        String text = pdf(owner, "/v1/reports/price-list?format=pdf&kind=service");
        assertTrue(text.contains("Nenhum registro encontrado para os filtros informados."), text);
    }

    @Test
    void theParametersAreChecked() {
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/reports/price-list?kind=nada").then().statusCode(422).body("errors.kind", notNull());
        as(owner).get("/v1/reports/price-list?categoryId=x").then().statusCode(422);
        as(owner).get("/v1/reports/price-list?format=xls").then().statusCode(422);
        as(owner).get("/v1/reports/nada").then().statusCode(404);
        Session seller = Api.member(owner, "technician");
        as(seller).get("/v1/reports").then().statusCode(200).body("id", not(hasItem("stock-position")));
    }

    // A product with 10 in the default warehouse at cost 4
    static String product(Session owner, String sku, String price) {
        String id = create(owner, "/v1/products", Map.of("sku", sku, "name", "Produto " + sku, "unitId",
                unit(owner, "UN"), "salePrice", price, "minStock", "20"));
        as(owner).body(Map.of("warehouseId", warehouse(owner), "reason", "initial",
                "items", List.of(Map.of("productId", id, "quantity", "10", "unitCost", "4"))))
                .when().post("/v1/stock/adjustments").then().statusCode(201);
        return id;
    }

    static String warehouse(Session owner) {
        return as(owner).get("/v1/warehouses?isDefault=true").then().extract().path("[0].id");
    }

    static String method(Session session, String kind) {
        return as(session).get("/v1/payment-methods?kind=" + kind).then().extract().path("[0].id");
    }

    static String store(Session session) {
        return as(session).get("/v1/stores").then().extract().path("[0].id");
    }

    // A completed sale paid by pix, in the open cash of the session
    static String sale(Session session, String product, String quantity, String amount) {
        return create(session, "/v1/sales-orders", Map.of("storeId", store(session), "complete", true,
                "items", List.of(Map.of("productId", product, "quantity", quantity)),
                "payments", List.of(Map.of("paymentMethodId", method(session, "pix"), "amount", amount))));
    }

    static String openCash(Session session) {
        String account = as(session).get("/v1/payment-methods?kind=cash").then().extract()
                .path("[0].financialAccountId");
        return as(session).body(Map.of("storeId", store(session), "financialAccountId", account, "openingAmount",
                "50")).when().post("/v1/cash-sessions/open").then().statusCode(201).extract().path("id");
    }

    @Test
    @SuppressWarnings("unchecked")
    void everyReportRunsInTheThreeFormats() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "50");
        String b = product(owner, "B", "20");
        String session = openCash(owner);
        sale(owner, a, "2", "100");
        sale(owner, b, "1", "20");
        String count = create(owner, "/v1/inventory-counts", Map.of("warehouseId", warehouse(owner), "scope", "full"));
        as(owner).post("/v1/inventory-counts/" + count + "/start").then().statusCode(200);

        String today = java.time.LocalDate.now(java.time.ZoneId.of("America/Sao_Paulo")).toString();
        String month = today.substring(0, 7);
        Map<String, String> values = Map.of("dateFrom", today, "dateTo", today, "kind", "receivable", "sessionId",
                session, "countId", count, "month", month);
        List<Map<String, Object>> catalog = as(owner).get("/v1/reports").then().statusCode(200).extract().path("$");
        assertEquals(16, catalog.size());
        for (Map<String, Object> report : catalog) {
            StringBuilder query = new StringBuilder("/v1/reports/" + report.get("id") + "?");
            for (Map<String, Object> param : (List<Map<String, Object>>) report.get("params")) {
                String value = values.get((String) param.get("name"));
                if (value != null && (Boolean.TRUE.equals(param.get("required")) || "dre".equals(report.get("id")))) {
                    query.append(param.get("name")).append('=').append(value).append('&');
                }
            }
            as(owner).get(query + "format=json").then().statusCode(200).body("report", equalTo(report.get("id")));
            as(owner).get(query + "format=csv").then().statusCode(200);
            assertTrue(pdf(owner, query + "format=pdf").contains("Loja A"), (String) report.get("id"));
        }

        // The stock at cost: 8 × 4 + 9 × 4
        as(owner).get("/v1/reports/stock-valuation").then().statusCode(200)
                .body("totals.total", equalTo("68.00"));
        String valuation = pdf(owner, "/v1/reports/stock-valuation?format=pdf");
        assertTrue(valuation.contains("R$ 68,00"), valuation);

        // A takes 83,33% (A, the first is always A); B closes the 100,00% (C, after 95%)
        as(owner).get("/v1/reports/abc-curve?dateFrom=" + today + "&dateTo=" + today).then().statusCode(200)
                .body("rows.sku", contains("A", "B"))
                .body("rows.percent", contains("83.33", "16.67"))
                .body("rows.cumulative", contains("83.33", "100.00"))
                .body("rows.abcClass", contains("A", "C"))
                .body("notes[0]", equalTo("Classe A: 1 produto (50,00% dos itens, 83,33% do valor)"));
        String abc = pdf(owner, "/v1/reports/abc-curve?format=pdf&dateFrom=" + today + "&dateTo=" + today);
        assertTrue(abc.contains("83,33%") && abc.contains("100,00%") && abc.contains("Critério: faturamento"), abc);

        as(owner).get("/v1/reports/sales?groupBy=payment_method&dateFrom=" + today + "&dateTo=" + today).then()
                .body("rows[0].label", equalTo("PIX"))
                .body("rows[0].total", equalTo("120.00"));
        as(owner).get("/v1/reports/low-stock").then().body("rows.sku", contains("A", "B"))
                .body("rows.suggestion", contains("12.0000", "11.0000"));
        as(owner).get("/v1/reports/cash-session?sessionId=" + session).then().statusCode(200)
                .body("notes[0]", equalTo("Abertura: R$ 50,00"));
    }

    @Test
    void aCompanySeesOnlyItsData() {
        Session first = Api.signup("Loja A");
        create(first, "/v1/products", Map.of("sku", "SEGREDO", "name", "Produto secreto", "unitId", unit(first, "UN"),
                "salePrice", "10"));
        Session second = Api.signup("Loja B");
        String text = pdf(second, "/v1/reports/price-list?format=pdf");
        assertTrue(text.contains("Loja B") && !text.contains("Produto secreto") && !text.contains("Loja A"), text);
    }

    @Test
    void thePeriodIsLimited() {
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/reports/sales?dateFrom=2026-01-01").then().statusCode(422).body("errors.dateTo", notNull());
        as(owner).get("/v1/reports/sales?dateFrom=2025-01-01&dateTo=2026-01-02").then().statusCode(422)
                .body("errors.dateTo", notNull());
        as(owner).get("/v1/reports/sales?dateFrom=2026-02-01&dateTo=2026-01-01").then().statusCode(422);
        as(owner).get("/v1/reports/dre").then().statusCode(422).body("errors.month", notNull());
        as(owner).get("/v1/reports/sales?dateFrom=2026-01-01&dateTo=2026-01-31").then().statusCode(200)
                .body("filters[0]", equalTo("Período: 01/01/2026 a 31/01/2026"));
    }

    @Test
    void aSellerSeesOnlyTheirSales() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "50");
        Session seller = Api.member(owner, "seller");
        openCash(owner);
        openCash(seller);
        sale(owner, a, "1", "50");
        sale(seller, a, "2", "100");
        String today = java.time.LocalDate.now(java.time.ZoneId.of("America/Sao_Paulo")).toString();
        String period = "dateFrom=" + today + "&dateTo=" + today;
        as(owner).get("/v1/reports/sales-orders?" + period).then().body("totals.total", equalTo("150.00"));
        as(seller).get("/v1/reports/sales-orders?" + period).then().statusCode(200)
                .body("totals.total", equalTo("100.00"));
        // Without products.view_cost, no cost columns
        as(seller).get("/v1/reports/sales?" + period).then().body("columns.key", not(hasItem("margin")));
        as(seller).get("/v1/reports/stock-position").then().statusCode(403);
    }

    @Test
    void theDashboardSumsThePeriod() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "50");
        openCash(owner);
        sale(owner, a, "2", "100");
        sale(owner, a, "1", "50");
        as(owner).get("/v1/dashboard/summary?period=7d").then().statusCode(200)
                .body("sales.current.count", equalTo(2))
                .body("sales.current.total", equalTo("150.00"))
                .body("sales.current.averageTicket", equalTo("75.00"))
                .body("sales.previous.count", equalTo(0))
                .body("serviceOrders.status[0]", equalTo("open"))
                .body("receivable.overdue", equalTo("0.00"))
                .body("accounts.name", hasItem("Conta bancária"))
                .body("lowStock", equalTo(1))
                .body("topProducts[0].sku", equalTo("A"))
                .body("topProducts[0].quantity", equalTo("3.0000"));
        as(owner).get("/v1/dashboard/sales-chart?period=7d").then().statusCode(200)
                .body("size()", equalTo(7))
                .body("[6].total", equalTo("150.00"));
        as(owner).get("/v1/dashboard/sales-chart?period=month&groupBy=month").then().body("size()", equalTo(1));
        as(owner).get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01").then().statusCode(422);
        // A technician sees the dashboard, but not the money
        Session technician = Api.member(owner, "technician");
        as(technician).get("/v1/dashboard/summary").then().statusCode(200)
                .body("sales.current.count", equalTo(0))
                .body("accounts", org.hamcrest.Matchers.nullValue());
    }

    private static org.hamcrest.Matcher<Object> notNull() {
        return org.hamcrest.Matchers.notNullValue();
    }

    static List<String> lines(String text) {
        return List.of(text.split("\\R"));
    }
}
