package net.decisao.custom;

import static net.decisao.support.Api.anonymous;
import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.containsString;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.matchesPattern;
import static org.hamcrest.Matchers.notNullValue;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import io.restassured.response.ValidatableResponse;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Every failure is application/problem+json with the request id (02 §8.2, CustomProblemMapper)
@QuarkusTest
class ProblemTest {

    @Test
    void everyResponseHasARequestId() {
        anonymous().get("/q/health")
                .then().statusCode(200)
                .header("X-Request-Id", matchesPattern("[0-9a-f-]{36}"));
        // The client's id is kept when it is a safe token, and replaced when it is not
        anonymous().header("X-Request-Id", "pedido-42.a_b").get("/q/health")
                .then().header("X-Request-Id", equalTo("pedido-42.a_b"));
        anonymous().header("X-Request-Id", "bad idç").get("/q/health")
                .then().header("X-Request-Id", matchesPattern("[0-9a-f-]{36}"));
    }

    @Test
    void theProblemCarriesTheRequestIdOfTheHeader() {
        anonymous().header("X-Request-Id", "rastreio-1").get("/v1/colors")
                .then().statusCode(401)
                .header("X-Request-Id", equalTo("rastreio-1"))
                .body("requestId", equalTo("rastreio-1"))
                .body("type", equalTo("https://decisao.net/errors/unauthorized"));
    }

    @Test
    void notFound() {
        Session owner = Api.signup("Loja A");
        problem(as(owner).get("/v1/nada"), 404, "not_found");
        problem(as(owner).get("/v1/colors/" + Api.uuidV7()), 404, "not_found");
        problem(as(owner).delete("/v1/colors/" + Api.uuidV7()), 404, "not_found");
        problem(anonymous().get("/nada"), 404, "not_found");
    }

    @Test
    void badRequests() {
        Session owner = Api.signup("Loja A");
        problem(as(owner).get("/v1/colors/abc"), 400, "bad_request");
        problem(as(owner).get("/v1/users/abc"), 400, "bad_request");
        problem(as(owner).get("/v1/colors?sort=nope"), 400, "bad_request")
                .body("detail", containsString("nope"));
        problem(as(owner).get("/v1/colors?nope=1"), 400, "bad_request")
                .body("detail", containsString("nope"));
        problem(as(owner).get("/v1/colors?page=-1"), 400, "bad_request");
        problem(as(owner).body("{bad json").post("/v1/colors"), 400, "bad_request")
                .body("detail", containsString("JSON"));
        problem(as(owner).body("{\"name\": [1]}").post("/v1/colors"), 400, "bad_request");
        // Only UUID v7 ids are taken
        problem(as(owner).body("{\"name\": \"x\"}").put("/v1/colors/" + java.util.UUID.randomUUID()), 400,
                "bad_request").body("detail", containsString("version 7"));
    }

    @Test
    void wrongMethodOrType() {
        Session owner = Api.signup("Loja A");
        problem(as(owner).delete("/v1/colors"), 405, "method_not_allowed");
        problem(as(owner).contentType("text/plain").body("x").post("/v1/colors"), 415, "unsupported_media_type");
    }

    private static ValidatableResponse problem(io.restassured.response.Response response, int status, String code) {
        return response.then().statusCode(status)
                .contentType("application/problem+json")
                .body("status", equalTo(status))
                .body("code", equalTo(code))
                .body("title", notNullValue())
                .body("requestId", equalTo(response.header("X-Request-Id")));
    }
}
