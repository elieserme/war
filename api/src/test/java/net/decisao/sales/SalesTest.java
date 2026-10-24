package net.decisao.sales;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;
import static org.hamcrest.Matchers.nullValue;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Sales, their stock and money, and the cash sessions (04 §8, §11.1, §11.3, §11.6)
@QuarkusTest
class SalesTest {

    static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    // A product with 10 in the default warehouse at cost 4
    static String product(Session owner, String sku, String price) {
        String unit = as(owner).get("/v1/units?code=UN").then().extract().path("[0].id");
        String id = create(owner, "/v1/products", Map.of("sku", sku, "name", "Produto " + sku, "unitId", unit,
                "salePrice", price));
        String warehouse = as(owner).get("/v1/warehouses?isDefault=true").then().extract().path("[0].id");
        as(owner).body(Map.of("warehouseId", warehouse, "reason", "initial",
                "items", List.of(Map.of("productId", id, "quantity", "10", "unitCost", "4"))))
                .when().post("/v1/stock/adjustments").then().statusCode(201);
        return id;
    }

    static String store(Session session) {
        return as(session).get("/v1/stores").then().extract().path("[0].id");
    }

    static String method(Session session, String kind) {
        return as(session).get("/v1/payment-methods?kind=" + kind).then().extract().path("[0].id");
    }

    static String cashAccount(Session session) {
        return as(session).get("/v1/payment-methods?kind=cash").then().extract().path("[0].financialAccountId");
    }

    static String openCash(Session session, String opening) {
        return as(session).body(Map.of("storeId", store(session), "financialAccountId", cashAccount(session),
                "openingAmount", opening)).when().post("/v1/cash-sessions/open").then().statusCode(201)
                .extract().path("id");
    }

    private static String quantity(Session owner, String product) {
        return as(owner).get("/v1/stock/balances?productId=" + product).then().extract().path("[0].available");
    }

    private static Map<String, Object> sale(Session session, List<Map<String, Object>> items) {
        return new HashMap<>(Map.of("storeId", store(session), "items", items));
    }

    @Test
    void aQuickSaleTakesTheStockAndTheMoney() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "19.90");
        String b = product(owner, "B", "149");
        Map<String, Object> body = sale(owner, List.of(Map.of("productId", a, "quantity", "2"),
                Map.of("productId", b, "quantity", "1", "discountPercent", "5")));
        body.put("channel", "mobile");
        body.put("complete", true);
        body.put("payments", List.of(Map.of("paymentMethodId", method(owner, "pix"), "amount", "100.00"),
                Map.of("paymentMethodId", method(owner, "cash"), "amount", "81.35", "receivedAmount", "100")));

        // Cash needs the operator's open session
        as(owner).body(body).when().post("/v1/sales-orders").then().statusCode(409)
                .body("code", equalTo("cash_session_required"));
        String session = openCash(owner, "50");

        // 2 × 19.90 + 149 − 7.45 = 181.35
        String id = create(owner, "/v1/sales-orders", body);
        as(owner).get("/v1/sales-orders/" + id).then().statusCode(200)
                .body("code", equalTo("PV-000001"))
                .body("status", equalTo("completed"))
                .body("subtotal", equalTo("188.80"))
                .body("discountAmount", equalTo("7.45"))
                .body("total", equalTo("181.35"))
                .body("changeAmount", equalTo("18.65"))
                .body("totalCost", equalTo("12.00"))
                .body("cashSessionId", equalTo(session))
                .body("items[0].unitCost", equalTo("4.0000"));
        org.junit.jupiter.api.Assertions.assertEquals("8.0000", quantity(owner, a));

        // Each payment is a receivable already paid in its account
        as(owner).get("/v1/financial-installments?sourceType=sales_order").then()
                .body("status", contains("paid", "paid"));
        as(owner).get("/v1/cash-sessions/" + session + "/summary").then().statusCode(200)
                .body("cashSales", equalTo("81.35"))
                .body("expected", equalTo("131.35"))
                .body("methods.kind", contains("cash", "pix"));
    }

    @Test
    void theGeneralDiscountIsApportionedAndLimited() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String a = product(owner, "A", "10");
        String b = product(owner, "B", "30");
        Map<String, Object> body = sale(owner, List.of(Map.of("productId", a, "quantity", "1"),
                Map.of("productId", b, "quantity", "1")));
        body.put("generalDiscountAmount", "3.33");
        as(owner).body(body).when().post("/v1/sales-orders/calculate").then().statusCode(200)
                .body("total", equalTo("36.67"))
                .body("items.apportionedDiscount", contains("0.83", "2.50"))
                .body("items.unitCode", contains("UN", "UN"));

        // Above 10% needs sales.discount_override
        body.put("generalDiscountAmount", "5");
        as(seller).body(body).when().post("/v1/sales-orders").then().statusCode(403)
                .body("code", equalTo("discount_requires_approval"));
        String id = create(owner, "/v1/sales-orders", body);
        as(owner).get("/v1/sales-orders/" + id).then().body("approvedDiscountBy", notNullValue());
    }

    @Test
    void aConfirmedSaleReservesTheStock() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "10");
        String id = create(owner, "/v1/sales-orders", sale(owner, List.of(Map.of("productId", a, "quantity", "4"))));
        as(owner).post("/v1/sales-orders/" + id + "/quote").then().statusCode(200)
                .body("status", equalTo("quote"))
                .body("validUntil", notNullValue());
        as(owner).post("/v1/sales-orders/" + id + "/confirm").then().statusCode(200).body("status", equalTo("confirmed"));
        org.junit.jupiter.api.Assertions.assertEquals("6.0000", quantity(owner, a));

        // Changing the items moves the reservation; more than available is refused
        Map<String, Object> more = sale(owner, List.of(Map.of("productId", a, "quantity", "11")));
        as(owner).body(more).when().put("/v1/sales-orders/" + id).then().statusCode(409)
                .body("code", equalTo("insufficient_stock"));
        as(owner).body(sale(owner, List.of(Map.of("productId", a, "quantity", "7")))).when()
                .put("/v1/sales-orders/" + id).then().statusCode(204);
        org.junit.jupiter.api.Assertions.assertEquals("3.0000", quantity(owner, a));

        as(owner).body(Map.of("reason", "Desistiu")).when().post("/v1/sales-orders/" + id + "/cancel").then()
                .statusCode(200).body("status", equalTo("cancelled"));
        org.junit.jupiter.api.Assertions.assertEquals("10.0000", quantity(owner, a));
        as(owner).post("/v1/sales-orders/" + id + "/confirm").then().statusCode(409);
    }

    @Test
    void storeCreditMakesAnOpenReceivable() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "100");
        Map<String, Object> body = sale(owner, List.of(Map.of("productId", a, "quantity", "1")));
        String credit = method(owner, "store_credit");
        body.put("complete", true);
        body.put("payments", List.of(Map.of("paymentMethodId", credit, "amount", "100", "installments", 3)));
        as(owner).body(body).when().post("/v1/sales-orders").then().statusCode(422)
                .body("errors.customerId", notNullValue());

        String customer = create(owner, "/v1/partners", Map.of("personType", "individual", "name", "Maria"));
        body.put("customerId", customer);
        String id = create(owner, "/v1/sales-orders", body);
        as(owner).get("/v1/sales-orders/" + id).then().body("customerName", equalTo("Maria"));
        as(owner).get("/v1/financial-installments?partnerId=" + customer).then()
                .body("amount", contains("33.34", "33.33", "33.33"))
                .body("status", contains("open", "open", "open"));

        // Once a part is paid, the sale is only cancelled after reversing it
        String installment = as(owner).get("/v1/financial-installments?partnerId=" + customer).then()
                .extract().path("[0].id");
        as(owner).body(Map.of("accountId", cashAccount(owner))).when()
                .post("/v1/financial-installments/" + installment + "/settle").then().statusCode(200);
        as(owner).body(Map.of("reason", "Devolução")).when().post("/v1/sales-orders/" + id + "/cancel").then()
                .statusCode(409).body("code", equalTo("title_has_settlements"));
    }

    @Test
    void cancellingACompletedSaleUndoesIt() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "50");
        openCash(owner, "0");
        Map<String, Object> body = sale(owner, List.of(Map.of("productId", a, "quantity", "2")));
        body.put("complete", true);
        body.put("payments", List.of(Map.of("paymentMethodId", method(owner, "cash"), "amount", "100")));
        String id = create(owner, "/v1/sales-orders", body);
        String account = cashAccount(owner);
        as(owner).get("/v1/financial-accounts/" + account).then().body("currentBalance", equalTo("100.00"));

        as(owner).body(Map.of("reason", "Devolução")).when().post("/v1/sales-orders/" + id + "/cancel").then()
                .statusCode(200)
                .body("status", equalTo("cancelled"))
                .body("cancelReason", equalTo("Devolução"));
        org.junit.jupiter.api.Assertions.assertEquals("10.0000", quantity(owner, a));
        as(owner).get("/v1/financial-accounts/" + account).then().body("currentBalance", equalTo("0.00"));
        as(owner).get("/v1/financial-titles?sourceType=sales_order").then().body("status", contains("cancelled"));
        as(owner).get("/v1/stock/movements?sourceId=" + id).then().body("reason", contains("sale_return", "sale"));
    }

    @Test
    void theCashIsClosedWithTheDifference() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String a = product(owner, "A", "30");
        String session = openCash(seller, "100");
        as(seller).body(Map.of("storeId", store(seller), "financialAccountId", cashAccount(seller)))
                .when().post("/v1/cash-sessions/open").then().statusCode(409).body("code", equalTo("cash_session_open"));
        as(seller).get("/v1/cash-sessions/current?storeId=" + store(seller)).then().statusCode(200)
                .body("id", equalTo(session));

        Map<String, Object> body = sale(seller, List.of(Map.of("productId", a, "quantity", "1")));
        body.put("complete", true);
        body.put("payments", List.of(Map.of("paymentMethodId", method(seller, "cash"), "amount", "30",
                "receivedAmount", "50")));
        create(seller, "/v1/sales-orders", body);
        as(seller).body(Map.of("amount", "20", "description", "Troco")).when()
                .post("/v1/cash-sessions/" + session + "/supply").then().statusCode(200)
                .body("kind", equalTo("cash_supply"));
        as(seller).body(Map.of("amount", "40")).when().post("/v1/cash-sessions/" + session + "/withdrawal").then()
                .statusCode(200).body("kind", equalTo("cash_withdrawal"));

        // 100 + 30 + 20 − 40 = 110; counted 108
        as(seller).body(Map.of("closingAmountDeclared", "108")).when()
                .post("/v1/cash-sessions/" + session + "/close").then().statusCode(200)
                .body("status", equalTo("closed"))
                .body("closingAmountExpected", equalTo("110.00"))
                .body("difference", equalTo("-2.00"))
                .body("closingSummary[0].amount", equalTo("30.00"));
        as(owner).get("/v1/financial-transactions?cashSessionId=" + session + "&kind=cash_closing_adjustment").then()
                .body("$", hasSize(1)).body("[0].direction", equalTo("debit"));
        as(seller).get("/v1/cash-sessions/current?storeId=" + store(seller)).then().statusCode(404);
    }

    @Test
    void aSellerSeesOnlyTheirSales() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String a = product(owner, "A", "10");
        String mine = create(seller, "/v1/sales-orders", sale(seller, List.of(Map.of("productId", a, "quantity", "1"))));
        String others = create(owner, "/v1/sales-orders", sale(owner, List.of(Map.of("productId", a, "quantity", "1"))));
        as(seller).get("/v1/sales-orders").then().statusCode(200).body("id", contains(mine));
        as(seller).get("/v1/sales-orders/" + others).then().statusCode(404);
        as(seller).get("/v1/sales-orders/" + mine).then().body("totalCost", nullValue());
        as(owner).get("/v1/sales-orders").then().body("$", hasSize(2));
    }

    @Test
    void aSaleIsDuplicatedAndPrinted() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "90.25");
        String id = create(owner, "/v1/sales-orders", sale(owner, List.of(Map.of("productId", a, "quantity", "2",
                "unitPrice", "90"))));
        String copy = as(owner).post("/v1/sales-orders/" + id + "/duplicate").then().statusCode(201)
                .body("status", equalTo("draft"))
                .body("code", equalTo("PV-000002"))
                .extract().path("id");
        as(owner).get("/v1/sales-orders/" + copy).then().body("items[0].unitPrice", equalTo("90.25"));
        as(owner).get("/v1/sales-orders/" + copy + "/print").then().statusCode(200)
                .body("company.document", equalTo(owner.companyId()))
                .body("customer.name", equalTo("Consumidor final"))
                .body("totalInWords", equalTo("cento e oitenta reais e cinquenta centavos"));
    }

    @Test
    void aCardFeeIsAnExpense() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A", "200");
        String card = method(owner, "credit_card");
        Map<String, Object> methodBody = new HashMap<>(as(owner).get("/v1/payment-methods/" + card).then()
                .extract().jsonPath().getMap(""));
        methodBody.put("feePercent", "3.5");
        as(owner).body(methodBody).when().put("/v1/payment-methods/" + card).then().statusCode(204);

        Map<String, Object> body = sale(owner, List.of(Map.of("productId", a, "quantity", "1")));
        body.put("complete", true);
        body.put("payments", List.of(Map.of("paymentMethodId", card, "amount", "200", "installments", 3)));
        create(owner, "/v1/sales-orders", body);
        String account = (String) methodBody.get("financialAccountId");
        as(owner).get("/v1/financial-transactions?accountId=" + account).then()
                .body("kind", contains("fee", "settlement"))
                .body("[0].amount", equalTo("7.00"));
        as(owner).get("/v1/financial-accounts/" + account).then().body("currentBalance", equalTo("193.00"));
    }
}
