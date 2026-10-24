package net.decisao.finance;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;

import java.time.LocalDate;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Titles, installments, settlements, entries, transfers and statements (04 §10, §11.6)
@QuarkusTest
class FinanceTest {

    static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    static String category(Session session, String code) {
        return as(session).get("/v1/financial-categories?code=" + code).then().statusCode(200)
                .extract().path("[0].id");
    }

    static String account(Session session, String name) {
        return create(session, "/v1/financial-accounts", Map.of("name", name, "kind", "checking",
                "openingBalance", "1000"));
    }

    private static LocalDate today() {
        return LocalDate.now(Finance.ZONE);
    }

    private static String balance(Session session, String account) {
        return as(session).get("/v1/financial-accounts/" + account).then().statusCode(200)
                .extract().path("currentBalance");
    }

    @Test
    void aTitleIsSplitByTheTermWithTheCentsInTheFirst() {
        Session owner = Api.signup("Loja A");
        String term = as(owner).get("/v1/payment-terms?name=30/60/90").then().extract().path("[0].id");
        LocalDate first = LocalDate.of(2026, 11, 1);
        String id = create(owner, "/v1/financial-titles", Map.of("kind", "payable", "description", "Aluguel",
                "categoryId", category(owner, "2.05"), "totalAmount", "100", "paymentTermId", term,
                "firstDueDate", first.toString()));
        as(owner).get("/v1/financial-titles/" + id).then().statusCode(200)
                .body("code", equalTo("TIT-000001"))
                .body("status", equalTo("open"))
                .body("sourceType", equalTo("manual"))
                .body("installments.amount", contains("33.34", "33.33", "33.33"))
                .body("installments.dueDate", contains("2026-12-01", "2026-12-31", "2027-01-30"))
                .body("installments[0].installmentsCount", equalTo(3));

        // The installments given must add up to the total; the category must be of the kind
        as(owner).body(Map.of("kind", "payable", "description", "Luz", "categoryId", category(owner, "2.06"),
                "totalAmount", "100", "installments", List.of(Map.of("dueDate", "2026-11-10", "amount", "90"))))
                .when().post("/v1/financial-titles").then().statusCode(422)
                .body("errors.installments", notNullValue());
        as(owner).body(Map.of("kind", "receivable", "description", "Luz", "categoryId", category(owner, "2.06"),
                "totalAmount", "100")).when().post("/v1/financial-titles").then().statusCode(422)
                .body("errors.categoryId", notNullValue());
    }

    @Test
    void settlementsPayTheInstallmentsAndMoveTheAccount() {
        Session owner = Api.signup("Loja A");
        String bank = account(owner, "Banco");
        String id = create(owner, "/v1/financial-titles", Map.of("kind", "receivable", "description", "Serviço",
                "categoryId", category(owner, "1.02"), "totalAmount", "300",
                "installments", List.of(Map.of("dueDate", today().minusDays(10).toString(), "amount", "100"),
                        Map.of("dueDate", today().plusDays(30).toString(), "amount", "200"))));
        List<String> installments = as(owner).get("/v1/financial-titles/" + id).then()
                .extract().path("installments.id");

        // A past due installment is overdue; a part of it is settled with interest
        as(owner).get("/v1/financial-installments?overdue=true").then().statusCode(200)
                .body("id", contains(installments.get(0)));
        as(owner).body(Map.of("accountId", bank, "amount", "40", "interest", "2"))
                .when().post("/v1/financial-installments/" + installments.get(0) + "/settle").then().statusCode(200)
                .body("status", equalTo("partial"))
                .body("remaining", equalTo("60.00"));
        assertBalance(owner, bank, "1042.00");
        as(owner).get("/v1/financial-titles/" + id).then().body("status", equalTo("partial"));

        // More than what is left is refused; the rest, with a discount, pays it
        as(owner).body(Map.of("accountId", bank, "amount", "61"))
                .when().post("/v1/financial-installments/" + installments.get(0) + "/settle").then().statusCode(422);
        as(owner).body(Map.of("accountId", bank, "items", List.of(
                Map.of("installmentId", installments.get(0), "discount", "5"),
                Map.of("installmentId", installments.get(1)))))
                .when().post("/v1/financial-installments/settle-batch").then().statusCode(200)
                .body("status", contains("paid", "paid"));
        assertBalance(owner, bank, "1297.00");
        as(owner).get("/v1/financial-titles/" + id).then()
                .body("status", equalTo("paid"))
                .body("paidAmount", equalTo("300.00"));

        // Reversing a settlement reopens its installment
        String settlement = as(owner).get("/v1/financial-transactions?accountId=" + bank + "&kind=settlement")
                .then().body("$", hasSize(3)).extract().path("[0].id");
        as(owner).post("/v1/financial-transactions/" + settlement + "/reverse").then().statusCode(200)
                .body("kind", equalTo("reversal"))
                .body("reversalOf", equalTo(settlement));
        as(owner).post("/v1/financial-transactions/" + settlement + "/reverse").then().statusCode(409)
                .body("code", equalTo("already_reversed"));
        as(owner).get("/v1/financial-titles/" + id).then().body("status", equalTo("partial"));
        // A title with settlements is neither cancelled nor changed
        as(owner).body(Map.of("reason", "Erro")).when().post("/v1/financial-titles/" + id + "/cancel").then()
                .statusCode(409).body("code", equalTo("title_has_settlements"));
    }

    private static void assertBalance(Session session, String account, String expected) {
        org.junit.jupiter.api.Assertions.assertEquals(expected, balance(session, account));
    }

    @Test
    void entriesAndTransfersMakeTheStatement() {
        Session owner = Api.signup("Loja A");
        String bank = account(owner, "Banco");
        String other = account(owner, "Poupança");
        String today = today().toString();
        as(owner).body(Map.of("accountId", bank, "direction", "debit", "amount", "150.5", "description",
                "Conta de luz", "categoryId", category(owner, "2.06"))).when().post("/v1/financial-transactions")
                .then().statusCode(201)
                .body("balanceAfter", equalTo("849.50"));
        String transfer = create(owner, "/v1/financial-transfers", Map.of("fromAccountId", bank,
                "toAccountId", other, "amount", "49.5"));
        assertBalance(owner, bank, "800.00");
        assertBalance(owner, other, "1049.50");

        as(owner).get("/v1/financial-accounts/" + bank + "/statement?dateFrom=" + today + "&dateTo=" + today).then()
                .statusCode(200)
                .body("openingBalance", equalTo("1000.00"))
                .body("debits", equalTo("200.00"))
                .body("closingBalance", equalTo("800.00"))
                .body("transactions.kind", contains("manual", "transfer"));

        // A transfer is not changed; deleting it reverses both sides
        as(owner).body(Map.of("fromAccountId", bank, "toAccountId", other, "amount", "1"))
                .when().put("/v1/financial-transfers/" + transfer).then().statusCode(409);
        as(owner).delete("/v1/financial-transfers/" + transfer).then().statusCode(204);
        assertBalance(owner, bank, "849.50");
        assertBalance(owner, other, "1000.00");

        // With entries, the opening balance no longer changes
        as(owner).body(Map.of("name", "Banco", "kind", "checking", "openingBalance", "10"))
                .when().put("/v1/financial-accounts/" + bank).then().statusCode(422)
                .body("errors.openingBalance", notNullValue());
    }

    @Test
    void aTitleWithoutSettlementsIsCancelled() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/financial-titles", Map.of("kind", "payable", "description", "Internet",
                "categoryId", category(owner, "2.08"), "totalAmount", "99.9"));
        as(owner).body(Map.of("reason", "Lançado em dobro")).when().post("/v1/financial-titles/" + id + "/cancel")
                .then().statusCode(200)
                .body("status", equalTo("cancelled"))
                .body("installments[0].status", equalTo("cancelled"));
        as(owner).body(Map.of("accountId", account(owner, "Banco"))).when()
                .post("/v1/financial-installments/" + as(owner).get("/v1/financial-titles/" + id).then()
                        .extract().path("installments[0].id") + "/settle")
                .then().statusCode(409);
    }

    @Test
    void financeNeedsItsPermissions() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        Session finance = Api.member(owner, "finance");
        as(seller).get("/v1/financial-titles").then().statusCode(403);
        as(seller).get("/v1/financial-installments").then().statusCode(403);
        as(seller).get("/v1/financial-transactions").then().statusCode(403);
        as(finance).get("/v1/financial-installments").then().statusCode(200);
        Map<String, Object> body = new HashMap<>(Map.of("kind", "payable", "description", "Água",
                "categoryId", category(owner, "2.07"), "totalAmount", "10"));
        create(finance, "/v1/financial-titles", body);
    }
}
