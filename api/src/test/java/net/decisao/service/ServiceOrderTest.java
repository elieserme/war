package net.decisao.service;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;
import static org.hamcrest.Matchers.nullValue;
import static org.junit.jupiter.api.Assertions.assertEquals;

import java.awt.image.BufferedImage;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.Base64;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import javax.imageio.ImageIO;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Service orders: the states, their stock and money (04 §9, §11.4)
@QuarkusTest
class ServiceOrderTest {

    static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    private static String unit(Session owner, String code) {
        return as(owner).get("/v1/units?code=" + code).then().extract().path("[0].id");
    }

    // A part with 5 in stock at cost 20, sold for 50
    private static String part(Session owner) {
        String id = create(owner, "/v1/products", Map.of("sku", "TELA", "name", "Tela", "unitId", unit(owner, "UN"),
                "salePrice", "50"));
        String warehouse = as(owner).get("/v1/warehouses?isDefault=true").then().extract().path("[0].id");
        as(owner).body(Map.of("warehouseId", warehouse, "reason", "initial",
                "items", List.of(Map.of("productId", id, "quantity", "5", "unitCost", "20"))))
                .when().post("/v1/stock/adjustments").then().statusCode(201);
        return id;
    }

    private static String service(Session owner) {
        return create(owner, "/v1/products", Map.of("sku", "MAO", "name", "Mão de obra", "kind", "service",
                "unitId", unit(owner, "HR"), "salePrice", "80"));
    }

    private static String customer(Session owner) {
        return create(owner, "/v1/partners", Map.of("personType", "individual", "name", "Carlos",
                "phone", "11999990000"));
    }

    private static Map<String, Object> order(Session owner, String customer, List<Map<String, Object>> items) {
        String store = as(owner).get("/v1/stores").then().extract().path("[0].id");
        return new HashMap<>(Map.of("customerId", customer, "storeId", store, "reportedIssue", "Não liga",
                "equipments", List.of(Map.of("equipmentType", "Celular", "model", "X10", "serialNumber", "SN-123",
                        "passwordHint", "1234")),
                "items", items));
    }

    private static void status(Session session, String id, String status, int expected) {
        as(session).body(Map.of("status", status)).when().post("/v1/service-orders/" + id + "/status").then()
                .statusCode(expected);
    }

    private static String available(Session owner, String product) {
        return as(owner).get("/v1/stock/balances?productId=" + product).then().extract().path("[0].available");
    }

    private static String pix(Session owner) {
        return as(owner).get("/v1/payment-methods?kind=pix").then().extract().path("[0].id");
    }

    @Test
    void anOrderGoesFromOpenToDelivered() {
        Session owner = Api.signup("Loja A");
        String part = part(owner);
        String customer = customer(owner);
        String id = create(owner, "/v1/service-orders", order(owner, customer, List.of(
                Map.of("productId", part, "quantity", "1"),
                Map.of("productId", service(owner), "quantity", "1.5"))));
        as(owner).get("/v1/service-orders/" + id).then().statusCode(200)
                .body("code", equalTo("OS-000001"))
                .body("status", equalTo("open"))
                .body("contactName", equalTo("Carlos"))
                .body("items.kind", contains("product", "service"))
                .body("subtotalProducts", equalTo("50.00"))
                .body("subtotalServices", equalTo("120.00"))
                .body("total", equalTo("170.00"))
                .body("history.toStatus", contains("open"));

        status(owner, id, "diagnosing", 200);
        status(owner, id, "awaiting_approval", 200);
        // approved only by the customer's answer
        status(owner, id, "in_progress", 409);
        as(owner).body(Map.of("approved", true, "approvedByName", "Carlos", "channel", "whatsapp")).when()
                .post("/v1/service-orders/" + id + "/approval").then().statusCode(200)
                .body("status", equalTo("approved"))
                .body("approvalStatus", equalTo("approved"));

        // At work, the part is reserved; completed, it leaves the stock
        status(owner, id, "in_progress", 200);
        assertEquals("4.0000", available(owner, part));
        as(owner).body(Map.of()).when().post("/v1/service-orders/" + id + "/complete").then().statusCode(422)
                .body("errors.solution", notNullValue());
        as(owner).body(Map.of("solution", "Troca da tela", "warrantyDays", 30)).when()
                .post("/v1/service-orders/" + id + "/complete").then().statusCode(200)
                .body("status", equalTo("completed"))
                .body("warrantyUntil", notNullValue())
                .body("items[0].stockApplied", equalTo(true))
                .body("items[0].unitCost", equalTo("20.0000"));
        as(owner).get("/v1/stock/balances?productId=" + part).then().body("[0].quantity", equalTo("4.0000"))
                .body("[0].reserved", equalTo("0.0000"));

        // Delivered with the payments covering the total; services weigh more
        as(owner).body(Map.of("payments", List.of(Map.of("paymentMethodId", pix(owner), "amount", "100")))).when()
                .post("/v1/service-orders/" + id + "/deliver").then().statusCode(422);
        as(owner).body(Map.of("payments", List.of(Map.of("paymentMethodId", pix(owner), "amount", "170")))).when()
                .post("/v1/service-orders/" + id + "/deliver").then().statusCode(200)
                .body("status", equalTo("delivered"))
                .body("paidAmount", equalTo("170.00"))
                .body("history.toStatus", contains("open", "diagnosing", "awaiting_approval", "approved",
                        "in_progress", "completed", "delivered"));
        String services = as(owner).get("/v1/financial-categories?code=1.02").then().extract().path("[0].id");
        as(owner).get("/v1/financial-titles?sourceType=service_order").then()
                .body("[0].categoryId", equalTo(services))
                .body("[0].status", equalTo("paid"));
        status(owner, id, "in_progress", 409);

        as(owner).get("/v1/partners/" + customer + "/summary").then().statusCode(200)
                .body("openServiceOrders", equalTo(0))
                .body("openReceivable", equalTo("0.00"));
    }

    @Test
    void aRejectedQuoteIsCompletedWithTheDiagnosis() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/service-orders", order(owner, customer(owner), List.of()));
        status(owner, id, "diagnosing", 200);
        status(owner, id, "awaiting_approval", 200);
        as(owner).body(Map.of("approved", false)).when().post("/v1/service-orders/" + id + "/approval").then()
                .statusCode(200)
                .body("status", equalTo("awaiting_approval"))
                .body("approvalStatus", equalTo("rejected"));
        as(owner).body(Map.of("diagnosis", "Placa queimada")).when().post("/v1/service-orders/" + id + "/complete")
                .then().statusCode(200).body("status", equalTo("completed"));
        // Nothing to charge: delivered without payments
        as(owner).body(Map.of()).when().post("/v1/service-orders/" + id + "/deliver").then().statusCode(200)
                .body("status", equalTo("delivered"));
    }

    @Test
    void reopeningAndCancellingGiveThePartsBack() {
        Session owner = Api.signup("Loja A");
        String part = part(owner);
        String id = create(owner, "/v1/service-orders", order(owner, customer(owner), List.of(
                Map.of("productId", part, "quantity", "2"))));
        status(owner, id, "in_progress", 200);
        as(owner).body(Map.of("solution", "Feito")).when().post("/v1/service-orders/" + id + "/complete").then()
                .statusCode(200);
        assertEquals("3.0000", available(owner, part));

        // Reopened: the parts come back and are reserved again
        status(owner, id, "in_progress", 200);
        as(owner).get("/v1/stock/balances?productId=" + part).then()
                .body("[0].quantity", equalTo("5.0000"))
                .body("[0].reserved", equalTo("2.0000"));
        // Items change while at work; the reservation follows
        as(owner).body(Map.of("items", List.of(Map.of("productId", part, "quantity", "1")))).when()
                .put("/v1/service-orders/" + id + "/items").then().statusCode(200)
                .body("total", equalTo("50.00"));
        assertEquals("4.0000", available(owner, part));

        as(owner).body(Map.of("reason", "Cliente desistiu")).when().post("/v1/service-orders/" + id + "/cancel")
                .then().statusCode(200)
                .body("status", equalTo("cancelled"))
                .body("stockReserved", equalTo(false));
        assertEquals("5.0000", available(owner, part));
        as(owner).get("/v1/stock/movements?sourceId=" + id).then()
                .body("reason", contains("service_order_return", "service_order"));
    }

    @Test
    void aPaymentTermMakesAnOpenReceivable() {
        Session owner = Api.signup("Loja A");
        String customer = customer(owner);
        String id = create(owner, "/v1/service-orders", order(owner, customer, List.of(
                Map.of("productId", service(owner), "quantity", "1"))));
        status(owner, id, "in_progress", 200);
        as(owner).body(Map.of("solution", "Feito")).when().post("/v1/service-orders/" + id + "/complete").then()
                .statusCode(200);
        as(owner).body(Map.of()).when().post("/v1/service-orders/" + id + "/deliver").then().statusCode(422)
                .body("errors.payments", notNullValue());
        String term = as(owner).get("/v1/payment-terms?name=30/60").then().extract().path("[0].id");
        as(owner).body(Map.of("paymentTermId", term)).when().post("/v1/service-orders/" + id + "/deliver").then()
                .statusCode(200);
        as(owner).get("/v1/financial-installments?partnerId=" + customer).then()
                .body("amount", contains("40.00", "40.00"))
                .body("status", contains("open", "open"));
        as(owner).get("/v1/partners/" + customer + "/summary").then().body("openReceivable", equalTo("80.00"));
    }

    @Test
    void eachOneSeesTheirOrders() {
        Session owner = Api.signup("Loja A");
        Session technician = Api.member(owner, "technician");
        Session other = Api.member(owner, "technician");
        Session seller = Api.member(owner, "seller");
        String id = create(seller, "/v1/service-orders", order(seller, customer(owner), List.of()));
        as(owner).body(Map.of("technicianId", technician.userId())).when()
                .post("/v1/service-orders/" + id + "/assign").then().statusCode(200);
        as(seller).body(Map.of("technicianId", technician.userId())).when()
                .post("/v1/service-orders/" + id + "/assign").then().statusCode(403);

        // The technician sees the password; the seller who opened it does not; another technician not at all
        as(technician).get("/v1/service-orders/" + id).then().statusCode(200)
                .body("equipments[0].passwordHint", equalTo("1234"));
        as(seller).get("/v1/service-orders/" + id).then().statusCode(200)
                .body("equipments[0].passwordHint", nullValue());
        as(other).get("/v1/service-orders/" + id).then().statusCode(404);
        as(other).get("/v1/service-orders").then().body("$", hasSize(0));
        as(technician).get("/v1/service-orders/board").then().statusCode(200)
                .body("find { it.status == 'open' }.count", equalTo(1));
        as(other).get("/v1/service-orders/board").then().body("find { it.status == 'open' }.count", equalTo(0));
    }

    @Test
    void ordersAreSearchedByTheEquipment() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/service-orders", order(owner, customer(owner), List.of()));
        as(owner).get("/v1/service-orders?q=sn-12").then().statusCode(200).body("id", contains(id));
        as(owner).get("/v1/service-orders?q=carl").then().body("id", contains(id));
        as(owner).get("/v1/service-orders?q=nada").then().body("$", hasSize(0));
        as(owner).body(Map.of("equipments", List.of(Map.of("equipmentType", "Notebook", "serialNumber", "ABC")))).when()
                .put("/v1/service-orders/" + id + "/equipments").then().statusCode(200)
                .body("equipments.equipmentType", contains("Notebook"));
        as(owner).get("/v1/service-orders/" + id + "/print").then().statusCode(200)
                .body("customer.name", equalTo("Carlos"))
                .body("order.code", equalTo("OS-000001"));
    }

    @Test
    void theCustomerSignsOnDelivery() throws IOException {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/service-orders", order(owner, customer(owner), List.of()));
        as(owner).given().contentType("multipart/form-data").multiPart("file", "tecnico.png", png(), "image/png")
                .multiPart("kind", "technician").when().put("/v1/service-orders/" + id + "/signature").then()
                .statusCode(200).body("technicianSignatureUrl", notNullValue());
        status(owner, id, "in_progress", 200);
        as(owner).body(Map.of("solution", "Feito")).when().post("/v1/service-orders/" + id + "/complete").then()
                .statusCode(200);
        as(owner).body(Map.of("signature", "data:image/png;base64," + Base64.getEncoder().encodeToString(png())))
                .when().post("/v1/service-orders/" + id + "/deliver").then().statusCode(200)
                .body("status", equalTo("delivered"))
                .body("customerSignatureUrl", notNullValue());
        as(owner).get("/v1/service-orders/" + id + "/revisions").then().statusCode(200)
                .body("type", hasItem("update"));
    }

    private static byte[] png() throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        ImageIO.write(new BufferedImage(60, 20, BufferedImage.TYPE_INT_RGB), "png", out);
        return out.toByteArray();
    }
}
