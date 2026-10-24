package net.decisao.catalog;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.containsInAnyOrder;
import static org.hamcrest.Matchers.containsString;
import static org.hamcrest.Matchers.empty;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.not;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import io.restassured.config.DecoderConfig;
import io.restassured.config.RestAssuredConfig;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// The CRUD of CustomBaseResource on colors, brands and stores (02 §8.1), and isolation (02 §6)
@QuarkusTest
class CatalogTest {

    // Names are stored in upper case
    @Test
    void crudOfAColor() {
        Session owner = Api.signup("Loja A");
        String location = as(owner).body(Map.of("name", "red", "rgb", "#f00"))
                .when().post("/v1/colors")
                .then().statusCode(201)
                .header("Location", containsString("/v1/colors/"))
                .extract().header("Location");
        String id = location.substring(location.lastIndexOf('/') + 1);

        as(owner).get("/v1/colors/" + id).then().statusCode(200).body("name", equalTo("RED"));
        as(owner).body(Map.of("name", "dark red", "rgb", "#800"))
                .when().put("/v1/colors/" + id)
                .then().statusCode(204);
        as(owner).get("/v1/colors/" + id).then().statusCode(200).body("name", equalTo("DARK RED"));
        as(owner).delete("/v1/colors/" + id).then().statusCode(204);
        as(owner).get("/v1/colors/" + id).then().statusCode(404);
    }

    @Test
    void putCreatesWhenTheIdIsNew() {
        Session owner = Api.signup("Loja A");
        String id = Api.uuidV7();
        as(owner).body(Map.of("name", "green", "rgb", "#0f0"))
                .when().put("/v1/colors/" + id)
                .then().statusCode(201);
        as(owner).get("/v1/colors/" + id).then().statusCode(200).body("name", equalTo("GREEN"));
    }

    @Test
    void aDuplicateNameIsAConflictWithoutBody() {
        Session owner = Api.signup("Loja A");
        as(owner).body(Map.of("name", "red", "rgb", "#f00")).when().post("/v1/colors").then().statusCode(201);
        as(owner).body(Map.of("name", "red", "rgb", "#e00"))
                .when().post("/v1/colors")
                .then().statusCode(409);
    }

    @Test
    void listFiltersSortsPagesAndCounts() {
        Session owner = Api.signup("Loja A");
        for (String name : List.of("Ford", "Fiat", "Volkswagen", "Chevrolet")) {
            as(owner).body(Map.of("name", name)).when().post("/v1/brands").then().statusCode(201);
        }

        as(owner).get("/v1/brands?sort=name").then().statusCode(200)
                .body("name", contains("CHEVROLET", "FIAT", "FORD", "VOLKSWAGEN"));
        as(owner).get("/v1/brands?sort=-name&page=0&size=2").then().statusCode(200)
                .body("name", contains("VOLKSWAGEN", "FORD"));
        as(owner).get("/v1/brands?name:startswith=f").then().statusCode(200)
                .body("name", containsInAnyOrder("FORD", "FIAT"));
        as(owner).get("/v1/brands?name:contains=WAG").then().statusCode(200)
                .body("name", contains("VOLKSWAGEN"));
        as(owner).get("/v1/brands?name=fiat").then().statusCode(200).body("name", contains("FIAT"));
        as(owner).get("/v1/brands?name:ne=Fiat").then().statusCode(200).body("name", not(hasItem("FIAT")));
        as(owner).get("/v1/brands/count").then().statusCode(200).body(equalTo("4"));
    }

    @Test
    void aBrandKeepsItsModels() {
        Session owner = Api.signup("Loja A");
        String location = as(owner)
                .body(Map.of("name", "Fiat", "models", List.of(Map.of("name", "Uno"), Map.of("name", "Palio"))))
                .when().post("/v1/brands")
                .then().statusCode(201)
                .extract().header("Location");
        as(owner).get(location.substring(location.indexOf("/v1/"))).then().statusCode(200)
                .body("models.name", containsInAnyOrder("UNO", "PALIO"));
    }

    @Test
    void deletedRecordsGoToTheTrashAndComeBack() {
        Session owner = Api.signup("Loja A");
        String location = as(owner).body(Map.of("name", "Matriz", "cnpj", owner.companyId()))
                .when().post("/v1/stores")
                .then().statusCode(201)
                .extract().header("Location");
        String id = location.substring(location.lastIndexOf('/') + 1);
        as(owner).body(Map.of("name", "Matriz Centro", "cnpj", owner.companyId()))
                .when().put("/v1/stores/" + id)
                .then().statusCode(204);
        as(owner).delete("/v1/stores/" + id).then().statusCode(204);

        as(owner).get("/v1/stores/trash").then().statusCode(200)
                .body("data.id", hasItem(id))
                .body("data.name", hasItem("MATRIZ CENTRO"));
        as(owner).post("/v1/stores/" + id + "/restore").then().statusCode(200).body("name", equalTo("MATRIZ CENTRO"));
        as(owner).get("/v1/stores/" + id).then().statusCode(200);
        as(owner).get("/v1/stores/trash").then().statusCode(200).body("data.id", not(hasItem(id)));
        // Restoring a record that exists is a conflict without body
        as(owner).post("/v1/stores/" + id + "/restore").then().statusCode(409);

        as(owner).get("/v1/stores/" + id + "/revisions").then().statusCode(200)
                .body("type", contains("create", "update", "delete", "create"));
    }

    @Test
    void companiesNeverSeeEachOthersRecords() {
        Session a = Api.signup("Loja A");
        Session b = Api.signup("Loja B");
        String location = as(a).body(Map.of("name", "red", "rgb", "#f00"))
                .when().post("/v1/colors")
                .then().statusCode(201)
                .extract().header("Location");
        String id = location.substring(location.lastIndexOf('/') + 1);

        as(b).get("/v1/colors").then().statusCode(200).body("$", empty());
        as(b).get("/v1/colors/count").then().statusCode(200).body(equalTo("0"));
        as(b).get("/v1/colors/" + id).then().statusCode(404);
        as(b).delete("/v1/colors/" + id).then().statusCode(404);
        // Each company has its own schema, so the same name is no conflict
        as(b).body(Map.of("name", "red", "rgb", "#f00")).when().post("/v1/colors").then().statusCode(201);
        // A PUT with A's id creates a record in B's schema; A's record is untouched
        as(b).body(Map.of("name", "blue", "rgb", "#00f")).when().put("/v1/colors/" + id).then().statusCode(201);
        as(a).get("/v1/colors/" + id).then().statusCode(200).body("name", equalTo("RED"));
        as(a).get("/v1/colors").then().statusCode(200).body("$", hasSize(1));
    }

    @Test
    void jsonResponsesAreCompressed() {
        Session owner = Api.signup("Loja A");
        for (int i = 0; i < 40; i++) {
            as(owner).body(Map.of("name", "color " + i, "rgb", "#" + i)).when().post("/v1/colors");
        }
        as(owner).config(RestAssuredConfig.config().decoderConfig(DecoderConfig.decoderConfig().noContentDecoders()))
                .header("Accept-Encoding", "gzip")
                .when().get("/v1/colors?size=40")
                .then().statusCode(200)
                .header("Content-Encoding", "gzip");
    }
}
