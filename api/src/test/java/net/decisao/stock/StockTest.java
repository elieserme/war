package net.decisao.stock;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;
import static org.hamcrest.Matchers.nullValue;
import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Callable;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Warehouses, balances, movements, adjustments, transfers and inventory counts (04 §6, §11.2)
@QuarkusTest
class StockTest {

    static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    static String product(Session session, String sku) {
        String unit = as(session).get("/v1/units?code=UN").then().statusCode(200).extract().path("[0].id");
        Map<String, Object> body = new HashMap<>(Map.of("sku", sku, "name", "Produto " + sku, "unitId", unit,
                "salePrice", "20", "costPrice", "5", "minStock", "3"));
        return create(session, "/v1/products", body);
    }

    static String defaultWarehouse(Session session) {
        return as(session).get("/v1/warehouses?isDefault=true").then().statusCode(200)
                .body("$", hasSize(1)).extract().path("[0].id");
    }

    static void adjust(Session session, String warehouse, String reason, Map<String, Object> item) {
        as(session).body(Map.of("warehouseId", warehouse, "reason", reason, "items", List.of(item)))
                .when().post("/v1/stock/adjustments").then().statusCode(201);
    }

    @Test
    void theSignupSeedsTheHeadOfficeAndItsWarehouse() {
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/stores").then().statusCode(200).body("name", contains("MATRIZ"));
        as(owner).get("/v1/warehouses").then().statusCode(200)
                .body("code", contains("D01"))
                .body("[0].isDefault", equalTo(true));
    }

    @Test
    void aNewStoreGetsItsDefaultWarehouse() {
        Session owner = Api.signup("Loja A");
        String store = create(owner, "/v1/stores", Map.of("name", "Filial"));
        String warehouse = as(owner).get("/v1/warehouses?storeId=" + store).then().statusCode(200)
                .body("code", contains("D02")).body("[0].isDefault", equalTo(true)).extract().path("[0].id");

        // The default is changed by setting another one, and is not deleted
        String other = create(owner, "/v1/warehouses", Map.of("storeId", store, "code", "d03", "name", "Fundos",
                "isDefault", true));
        as(owner).get("/v1/warehouses/" + warehouse).then().statusCode(200).body("isDefault", equalTo(false));
        as(owner).get("/v1/warehouses/" + other).then().statusCode(200)
                .body("code", equalTo("D03")).body("isDefault", equalTo(true));
        as(owner).delete("/v1/warehouses/" + other).then().statusCode(409).body("code", equalTo("default_warehouse"));

        // A warehouse with stock is not deleted
        String productId = product(owner, "P1");
        adjust(owner, warehouse, "initial", Map.of("productId", productId, "quantity", "2"));
        as(owner).delete("/v1/warehouses/" + warehouse).then().statusCode(409)
                .body("code", equalTo("warehouse_not_empty"));
    }

    @Test
    void entriesKeepTheWeightedAverageCost() {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String productId = product(owner, "P1");

        adjust(owner, warehouse, "initial", Map.of("productId", productId, "quantity", "10", "unitCost", "4"));
        adjust(owner, warehouse, "adjustment", Map.of("productId", productId, "direction", "in", "quantity", "30",
                "unitCost", "8"));
        // (10 × 4 + 30 × 8) / 40 = 7
        as(owner).get("/v1/stock/balances?productId=" + productId).then().statusCode(200)
                .body("[0].quantity", equalTo("40.0000"))
                .body("[0].averageCost", equalTo("7.0000"));
        as(owner).get("/v1/products/" + productId).then().statusCode(200).body("averageCost", equalTo("7.0000"));

        // Exits take the average cost and keep it
        adjust(owner, warehouse, "loss", Map.of("productId", productId, "quantity", "5"));
        as(owner).get("/v1/products/" + productId + "/movements").then().statusCode(200)
                .header("X-Total-Count", "3")
                .body("[0].reason", equalTo("loss"))
                .body("[0].direction", equalTo("out"))
                .body("[0].unitCost", equalTo("7.0000"))
                .body("[0].totalCost", equalTo("35.00"))
                .body("[0].balanceAfter", equalTo("35.0000"))
                .body("[0].averageCostAfter", equalTo("7.0000"));

        // newQuantity moves the difference
        adjust(owner, warehouse, "adjustment", Map.of("productId", productId, "newQuantity", "32"));
        as(owner).get("/v1/products/" + productId + "/stock").then().statusCode(200)
                .body("[0].quantity", equalTo("32.0000"))
                .body("[0].available", equalTo("32.0000"));
    }

    @Test
    void anExitNeedsStock() {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String productId = product(owner, "P1");
        adjust(owner, warehouse, "initial", Map.of("productId", productId, "quantity", "2"));

        as(owner).body(Map.of("warehouseId", warehouse, "reason", "loss",
                "items", List.of(Map.of("productId", productId, "quantity", "3"))))
                .when().post("/v1/stock/adjustments").then().statusCode(409)
                .body("code", equalTo("insufficient_stock"))
                .body("errors.'items[0]'", notNullValue());
        // loss only goes out
        as(owner).body(Map.of("warehouseId", warehouse, "reason", "loss",
                "items", List.of(Map.of("productId", productId, "direction", "in", "quantity", "1"))))
                .when().post("/v1/stock/adjustments").then().statusCode(422);
        as(owner).get("/v1/stock/balances?productId=" + productId).then().body("[0].quantity", equalTo("2.0000"));
    }

    @Test
    void concurrentExitsNeverTakeTheBalanceBelowZero() throws Exception {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String productId = product(owner, "P1");
        adjust(owner, warehouse, "initial", Map.of("productId", productId, "quantity", "10"));

        List<Callable<Integer>> exits = new ArrayList<>();
        for (int i = 0; i < 20; i++) {
            exits.add(() -> as(owner).body(Map.of("warehouseId", warehouse, "reason", "internal_use",
                    "items", List.of(Map.of("productId", productId, "quantity", "1"))))
                    .when().post("/v1/stock/adjustments").statusCode());
        }
        List<Integer> statuses = new ArrayList<>();
        try (var pool = Executors.newFixedThreadPool(10)) {
            for (Future<Integer> status : pool.invokeAll(exits)) {
                statuses.add(status.get());
            }
        }
        assertEquals(10, statuses.stream().filter(status -> status == 201).count(), statuses.toString());
        assertEquals(10, statuses.stream().filter(status -> status == 409).count(), statuses.toString());
        as(owner).get("/v1/stock/balances?productId=" + productId).then().body("[0].quantity", equalTo("0.0000"));
    }

    @Test
    void aManualMovementIsReversedOnce() {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String productId = product(owner, "P1");
        String movement = as(owner).body(Map.of("warehouseId", warehouse, "reason", "initial",
                "items", List.of(Map.of("productId", productId, "quantity", "4", "unitCost", "2"))))
                .when().post("/v1/stock/adjustments").then().statusCode(201)
                .body("movements", hasSize(1))
                .extract().path("movements[0].id");

        as(owner).post("/v1/stock/movements/" + movement + "/reverse").then().statusCode(200)
                .body("reason", equalTo("reversal"))
                .body("direction", equalTo("out"))
                .body("reversalOf", equalTo(movement));
        as(owner).post("/v1/stock/movements/" + movement + "/reverse").then().statusCode(409)
                .body("code", equalTo("already_reversed"));
        as(owner).get("/v1/stock/balances?productId=" + productId).then().body("[0].quantity", equalTo("0.0000"));
    }

    @Test
    void lowStockComparesToTheMinimum() {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String low = product(owner, "P1");
        String ok = product(owner, "P2");
        adjust(owner, warehouse, "initial", Map.of("productId", low, "quantity", "2"));
        adjust(owner, warehouse, "initial", Map.of("productId", ok, "quantity", "5"));

        as(owner).get("/v1/products?lowStock=true").then().statusCode(200).body("id", contains(low));
        as(owner).get("/v1/stock/balances?belowMin=true").then().statusCode(200).body("productId", contains(low));
        as(owner).get("/v1/stock/balances?q=p2").then().statusCode(200).body("productId", contains(ok));
    }

    @Test
    void theCostOfTheStockIsOnlyForWhoMaySeeIt() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String warehouse = defaultWarehouse(owner);
        String productId = product(owner, "P1");
        adjust(owner, warehouse, "initial", Map.of("productId", productId, "quantity", "2", "unitCost", "3"));

        as(seller).get("/v1/stock/balances").then().statusCode(200)
                .body("[0].quantity", equalTo("2.0000"))
                .body("[0].averageCost", nullValue());
        as(seller).get("/v1/stock/movements").then().statusCode(200).body("[0].unitCost", nullValue());
        as(seller).body(Map.of("warehouseId", warehouse, "reason", "initial",
                "items", List.of(Map.of("productId", productId, "quantity", "1"))))
                .when().post("/v1/stock/adjustments").then().statusCode(403);
    }

    @Test
    void aTransferMovesTheStockAtTheOriginCost() {
        Session owner = Api.signup("Loja A");
        String from = defaultWarehouse(owner);
        String store = as(owner).get("/v1/stores").then().extract().path("[0].id");
        String to = create(owner, "/v1/warehouses", Map.of("storeId", store, "code", "D02", "name", "Vitrine"));
        String productId = product(owner, "P1");
        adjust(owner, from, "initial", Map.of("productId", productId, "quantity", "10", "unitCost", "6"));

        String transfer = create(owner, "/v1/stock/transfers", Map.of("fromWarehouseId", from, "toWarehouseId", to,
                "items", List.of(Map.of("productId", productId, "quantity", "4"))));
        as(owner).get("/v1/stock/transfers/" + transfer).then().statusCode(200)
                .body("code", equalTo("TRF-000001"))
                .body("status", equalTo("draft"));
        as(owner).post("/v1/stock/transfers/" + transfer + "/complete").then().statusCode(200)
                .body("status", equalTo("completed"))
                .body("completedAt", notNullValue());

        as(owner).get("/v1/stock/balances?productId=" + productId + "&warehouseId=" + to).then()
                .body("[0].quantity", equalTo("4.0000"))
                .body("[0].averageCost", equalTo("6.0000"));
        as(owner).get("/v1/stock/balances?productId=" + productId + "&warehouseId=" + from).then()
                .body("[0].quantity", equalTo("6.0000"));
        as(owner).get("/v1/stock/movements?sourceId=" + transfer).then()
                .body("reason", org.hamcrest.Matchers.containsInAnyOrder("transfer_out", "transfer_in"));

        // Done is done
        as(owner).post("/v1/stock/transfers/" + transfer + "/cancel").then().statusCode(409)
                .body("code", equalTo("invalid_status"));
        as(owner).delete("/v1/stock/transfers/" + transfer).then().statusCode(409);
        as(owner).body(Map.of("fromWarehouseId", from, "toWarehouseId", from,
                "items", List.of(Map.of("productId", productId, "quantity", "1"))))
                .when().post("/v1/stock/transfers").then().statusCode(422);
    }

    @Test
    void anInventoryCountAdjustsTheDifferences() {
        Session owner = Api.signup("Loja A");
        String warehouse = defaultWarehouse(owner);
        String more = product(owner, "P1");
        String less = product(owner, "P2");
        String same = product(owner, "P3");
        adjust(owner, warehouse, "initial", Map.of("productId", more, "quantity", "5"));
        adjust(owner, warehouse, "initial", Map.of("productId", less, "quantity", "5"));
        adjust(owner, warehouse, "initial", Map.of("productId", same, "quantity", "5"));

        String count = create(owner, "/v1/inventory-counts", Map.of("warehouseId", warehouse, "scope", "full"));
        as(owner).post("/v1/inventory-counts/" + count + "/start").then().statusCode(200)
                .body("status", equalTo("counting"))
                .body("items", hasSize(3))
                .body("items.find { it.productId == '" + more + "' }.expectedQuantity", equalTo("5.0000"));
        as(owner).body(Map.of("items", List.of(Map.of("productId", more, "countedQuantity", "7"),
                Map.of("productId", less, "countedQuantity", "1"), Map.of("productId", same, "countedQuantity", "5"))))
                .when().put("/v1/inventory-counts/" + count + "/items").then().statusCode(200)
                .body("items.find { it.productId == '" + less + "' }.difference", equalTo("-4.0000"))
                .body("items.find { it.productId == '" + less + "' }.countedBy", notNullValue());
        as(owner).post("/v1/inventory-counts/" + count + "/close").then().statusCode(200)
                .body("status", equalTo("closed"));

        as(owner).get("/v1/stock/balances?productId=" + more).then().body("[0].quantity", equalTo("7.0000"));
        as(owner).get("/v1/stock/balances?productId=" + less).then().body("[0].quantity", equalTo("1.0000"));
        as(owner).get("/v1/stock/movements?sourceId=" + count).then().statusCode(200)
                .body("$", hasSize(2))
                .body("reason", contains("inventory", "inventory"));
        as(owner).post("/v1/inventory-counts/" + count + "/cancel").then().statusCode(409);
    }
}
