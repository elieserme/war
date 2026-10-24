package net.decisao.purchase;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import io.restassured.path.json.JsonPath;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Purchase orders and receipts (04 §7, §11.1, §11.5)
@QuarkusTest
class PurchaseTest {

    private static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    private static String supplier(Session session) {
        return create(session, "/v1/partners", Map.of("personType", "company", "document", Api.numericCnpj(),
                "name", "Fornecedor", "isSupplier", true));
    }

    private static String product(Session session, String sku) {
        String unit = as(session).get("/v1/units?code=UN").then().statusCode(200).extract().path("[0].id");
        return create(session, "/v1/products", Map.of("sku", sku, "name", "Produto " + sku, "unitId", unit,
                "salePrice", "20"));
    }

    private static String store(Session session) {
        return as(session).get("/v1/stores").then().statusCode(200).extract().path("[0].id");
    }

    private static Map<String, Object> order(String supplier, String store, List<Map<String, Object>> items) {
        Map<String, Object> body = new HashMap<>(Map.of("supplierId", supplier, "storeId", store, "items", items));
        body.put("freightAmount", "10");
        return body;
    }

    @Test
    void theOrderTotalsAreComputedByTheServer() {
        Session owner = Api.signup("Loja A");
        String a = product(owner, "A");
        String b = product(owner, "B");
        Map<String, Object> body = order(supplier(owner), store(owner), List.of(
                Map.of("productId", a, "quantity", "3", "unitCost", "3.3333", "discountAmount", "1"),
                Map.of("productId", b, "quantity", "2", "unitCost", "5")));
        body.put("total", "1");
        body.put("status", "received");
        String id = create(owner, "/v1/purchase-orders", body);

        // 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
        as(owner).get("/v1/purchase-orders/" + id).then().statusCode(200)
                .body("code", equalTo("PC-000001"))
                .body("status", equalTo("draft"))
                .body("warehouseId", notNullValue())
                .body("subtotal", equalTo("20.00"))
                .body("discountAmount", equalTo("1.00"))
                .body("total", equalTo("29.00"))
                .body("items.line", contains(1, 2))
                .body("items[0].total", equalTo("9.00"))
                .body("items[0].description", equalTo("Produto A"));

        // A discount over the value of the item is refused
        as(owner).body(order(supplier(owner), store(owner), List.of(
                Map.of("productId", a, "quantity", "1", "unitCost", "2", "discountAmount", "3"))))
                .when().post("/v1/purchase-orders").then().statusCode(422)
                .body("errors.'items[0].discountAmount'", notNullValue());
    }

    @Test
    void aReceiptOfAnOrderMovesTheStockAndTheCosts() {
        Session owner = Api.signup("Loja A");
        String supplier = supplier(owner);
        String a = product(owner, "A");
        String b = product(owner, "B");
        String id = create(owner, "/v1/purchase-orders", order(supplier, store(owner), List.of(
                Map.of("productId", a, "quantity", "10", "unitCost", "3"),
                Map.of("productId", b, "quantity", "5", "unitCost", "2"))));

        // Only a sent order is received
        as(owner).post("/v1/purchase-orders/" + id + "/receive").then().statusCode(409);
        as(owner).post("/v1/purchase-orders/" + id + "/send").then().statusCode(200).body("status", equalTo("sent"));
        as(owner).body(order(supplier, store(owner), List.of(Map.of("productId", a, "quantity", "1", "unitCost", "1"))))
                .when().put("/v1/purchase-orders/" + id).then().statusCode(409);

        JsonPath receipt = as(owner).post("/v1/purchase-orders/" + id + "/receive").then().statusCode(201)
                .body("code", equalTo("REC-000001"))
                .body("status", equalTo("draft"))
                .body("items", hasSize(2))
                .extract().jsonPath();
        String receiptId = receipt.getString("id");

        // Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
        Map<String, Object> body = new HashMap<>(Map.of("purchaseOrderId", id, "supplierId", supplier,
                "warehouseId", receipt.getString("warehouseId"), "freightAmount", "10", "invoiceKey",
                "3526 1011 4447 7700 0161 5500 1000 0000 0110 0000 0019".replace(" ", ""),
                "items", List.of(Map.of("purchaseOrderItemId", receipt.getString("items[0].purchaseOrderItemId"),
                        "productId", a, "quantity", "4", "unitCost", "3", "updateSalePrice", true,
                        "newSalePrice", "25"))));
        as(owner).body(body).when().put("/v1/purchase-receipts/" + receiptId).then().statusCode(204);
        as(owner).get("/v1/purchase-receipts/" + receiptId).then()
                .body("total", equalTo("22.00"))
                .body("items[0].apportionedCosts", equalTo("10.00"));

        as(owner).post("/v1/purchase-receipts/" + receiptId + "/confirm").then().statusCode(200)
                .body("status", equalTo("confirmed"))
                .body("receivedAt", notNullValue());

        // (12 + 10) / 4 = 5.5
        as(owner).get("/v1/stock/balances?productId=" + a).then()
                .body("[0].quantity", equalTo("4.0000"))
                .body("[0].averageCost", equalTo("5.5000"));
        as(owner).get("/v1/products/" + a).then()
                .body("costPrice", equalTo("5.5000"))
                .body("salePrice", equalTo("25.00"));
        as(owner).get("/v1/purchase-orders/" + id).then()
                .body("status", equalTo("partially_received"))
                .body("items[0].receivedQuantity", equalTo("4.0000"));

        // A second receipt gets what is left, without the freight; receiving more is refused
        JsonPath second = as(owner).post("/v1/purchase-orders/" + id + "/receive").then().statusCode(201)
                .body("freightAmount", equalTo("0.00"))
                .body("items.quantity", contains("6.0000", "5.0000"))
                .extract().jsonPath();
        Map<String, Object> more = new HashMap<>(second.getMap(""));
        List<Map<String, Object>> items = second.getList("items");
        Map<String, Object> first = new HashMap<>(items.get(0));
        first.put("quantity", "7");
        more.put("items", List.of(first, items.get(1)));
        as(owner).body(more).when().put("/v1/purchase-receipts/" + second.getString("id")).then().statusCode(204);
        as(owner).post("/v1/purchase-receipts/" + second.getString("id") + "/confirm").then().statusCode(422)
                .body("errors.'items[0].quantity'", notNullValue());
        more.put("items", items);
        as(owner).body(more).when().put("/v1/purchase-receipts/" + second.getString("id")).then().statusCode(204);
        as(owner).post("/v1/purchase-receipts/" + second.getString("id") + "/confirm").then().statusCode(200);
        as(owner).get("/v1/purchase-orders/" + id).then().body("status", equalTo("received"));

        // Cancelling takes the goods back out and reopens the order
        as(owner).post("/v1/purchase-receipts/" + second.getString("id") + "/cancel").then().statusCode(200)
                .body("status", equalTo("cancelled"));
        as(owner).get("/v1/purchase-orders/" + id).then().body("status", equalTo("partially_received"));
        as(owner).get("/v1/stock/balances?productId=" + b).then().body("[0].quantity", equalTo("0.0000"));
        // With a confirmed receipt the order is no longer cancelled
        as(owner).body(Map.of("reason", "Desistência")).when().post("/v1/purchase-orders/" + id + "/cancel").then()
                .statusCode(409);
    }

    @Test
    void anInvoiceIsReceivedOnce() {
        Session owner = Api.signup("Loja A");
        String supplier = supplier(owner);
        String a = product(owner, "A");
        String warehouse = as(owner).get("/v1/warehouses").then().extract().path("[0].id");
        Map<String, Object> body = Map.of("supplierId", supplier, "warehouseId", warehouse,
                "invoiceKey", "35261011444777000161550010000000011000000019",
                "items", List.of(Map.of("productId", a, "quantity", "1", "unitCost", "2")));
        String id = create(owner, "/v1/purchase-receipts", body);
        as(owner).body(body).when().post("/v1/purchase-receipts").then().statusCode(409);

        // Once cancelled, the invoice may be received again
        as(owner).post("/v1/purchase-receipts/" + id + "/cancel").then().statusCode(200);
        create(owner, "/v1/purchase-receipts", body);
    }

    @Test
    void aConfirmedReceiptMakesThePayable() {
        Session owner = Api.signup("Loja A");
        String supplier = supplier(owner);
        String warehouse = as(owner).get("/v1/warehouses").then().extract().path("[0].id");
        String term = as(owner).get("/v1/payment-terms?name=30/60").then().extract().path("[0].id");
        Map<String, Object> body = new HashMap<>(Map.of("supplierId", supplier, "warehouseId", warehouse,
                "invoiceNumber", "123", "invoiceDate", "2026-10-01", "paymentTermId", term, "freightAmount", "0.01",
                "items", List.of(Map.of("productId", product(owner, "A"), "quantity", "10", "unitCost", "10"))));
        String id = create(owner, "/v1/purchase-receipts", body);
        as(owner).post("/v1/purchase-receipts/" + id + "/confirm").then().statusCode(200);

        as(owner).get("/v1/financial-titles?sourceType=purchase_receipt").then().statusCode(200)
                .body("[0].kind", equalTo("payable"))
                .body("[0].partnerId", equalTo(supplier))
                .body("[0].totalAmount", equalTo("100.01"))
                .body("[0].documentNumber", equalTo("123"))
                .body("[0].installments.amount", contains("50.01", "50.00"))
                .body("[0].installments.dueDate", contains("2026-10-31", "2026-11-30"));

        // Paid in part, the receipt is only cancelled after reversing the settlement
        String installment = as(owner).get("/v1/financial-installments?sourceType=purchase_receipt").then()
                .extract().path("[0].id");
        String bank = create(owner, "/v1/financial-accounts", Map.of("name", "Banco", "kind", "checking"));
        as(owner).body(Map.of("accountId", bank, "amount", "10")).when()
                .post("/v1/financial-installments/" + installment + "/settle").then().statusCode(200)
                .body("status", equalTo("partial"));
        as(owner).post("/v1/purchase-receipts/" + id + "/cancel").then().statusCode(409)
                .body("code", equalTo("title_has_settlements"));
        String transaction = as(owner).get("/v1/financial-transactions?accountId=" + bank).then()
                .extract().path("[0].id");
        as(owner).post("/v1/financial-transactions/" + transaction + "/reverse").then().statusCode(200);
        as(owner).post("/v1/purchase-receipts/" + id + "/cancel").then().statusCode(200);
        as(owner).get("/v1/financial-titles?sourceType=purchase_receipt").then()
                .body("[0].status", equalTo("cancelled"));
    }

    @Test
    void anOrderIsCancelledWithAReason() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/purchase-orders", order(supplier(owner), store(owner), List.of(
                Map.of("productId", product(owner, "A"), "quantity", "1", "unitCost", "1"))));
        as(owner).body(Map.of("reason", "Fornecedor sem estoque")).when()
                .post("/v1/purchase-orders/" + id + "/cancel").then().statusCode(200)
                .body("status", equalTo("cancelled"))
                .body("cancelReason", equalTo("Fornecedor sem estoque"));
        as(owner).post("/v1/purchase-orders/" + id + "/send").then().statusCode(409);
        as(owner).delete("/v1/purchase-orders/" + id).then().statusCode(409);
    }

    @Test
    void theSupplierMustBeOne() {
        Session owner = Api.signup("Loja A");
        String customer = create(owner, "/v1/partners", Map.of("personType", "individual", "name", "Maria",
                "isCustomer", true));
        as(owner).body(order(customer, store(owner), List.of(
                Map.of("productId", product(owner, "A"), "quantity", "1", "unitCost", "1"))))
                .when().post("/v1/purchase-orders").then().statusCode(422)
                .body("errors.supplierId", notNullValue());
    }

    @Test
    void purchasesNeedTheirPermissions() {
        Session owner = Api.signup("Loja A");
        Session keeper = Api.member(owner, "stock_keeper");
        Session seller = Api.member(owner, "seller");
        String id = create(keeper, "/v1/purchase-orders", order(supplier(owner), store(owner), List.of(
                Map.of("productId", product(owner, "A"), "quantity", "1", "unitCost", "1"))));
        // The stock keeper orders but does not approve
        as(keeper).post("/v1/purchase-orders/" + id + "/send").then().statusCode(403);
        as(seller).get("/v1/purchase-orders").then().statusCode(403);
    }
}
