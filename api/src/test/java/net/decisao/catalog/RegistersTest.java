package net.decisao.catalog;

import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.containsInAnyOrder;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.hasItems;
import static org.hamcrest.Matchers.hasSize;
import static org.hamcrest.Matchers.notNullValue;
import static org.hamcrest.Matchers.nullValue;

import java.awt.image.BufferedImage;
import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

import javax.imageio.ImageIO;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import io.restassured.response.Response;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// The registers of F4 (04 §5, §8, §10) and the tenant seed (02 §11)
@QuarkusTest
class RegistersTest {

    private static void invalid(Response response, String field) {
        response.then().statusCode(422)
                .contentType("application/problem+json")
                .body("code", equalTo("validation_error"))
                .body("errors.'" + field + "'", notNullValue());
    }

    // Decimals are answered as strings with the scale of their column (CustomJson)
    private static String create(Session session, String path, Object body) {
        String location = as(session).body(body).when().post(path)
                .then().statusCode(201)
                .extract().header("Location");
        return location.substring(location.lastIndexOf('/') + 1);
    }

    private static String unitId(Session session, String code) {
        return as(session).get("/v1/units?code=" + code).then().statusCode(200).extract().path("[0].id");
    }

    private static Map<String, Object> product(Session session, String sku, Object salePrice) {
        Map<String, Object> body = new HashMap<>();
        body.put("sku", sku);
        body.put("name", "Produto " + sku);
        body.put("unitId", unitId(session, "UN"));
        body.put("salePrice", salePrice);
        return body;
    }

    private static byte[] png() throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        ImageIO.write(new BufferedImage(40, 30, BufferedImage.TYPE_INT_RGB), "png", out);
        return out.toByteArray();
    }

    @Test
    void theSignupSeedsTheRegisters() {
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/units?sort=code").then().statusCode(200)
                .body("code", hasItems("UN", "KG", "L", "M", "HR"))
                .body("find { it.code == 'KG' }.decimals", equalTo(3));
        as(owner).get("/v1/payment-methods?sort=sortOrder").then().statusCode(200)
                .body("name", contains("Dinheiro", "PIX", "Cartão de débito", "Cartão de crédito", "Boleto",
                        "Transferência", "Crediário"))
                .body("find { it.kind == 'cash' }.allowsChange", equalTo(true))
                .body("find { it.kind == 'cash' }.financialAccountId", notNullValue());
        as(owner).get("/v1/payment-terms").then().statusCode(200)
                .body("name", containsInAnyOrder("À vista", "30 dias", "30/60", "30/60/90"));
        as(owner).get("/v1/financial-accounts").then().statusCode(200)
                .body("name", containsInAnyOrder("Caixa da loja", "Conta bancária", "Cartões a receber"));
        as(owner).get("/v1/financial-categories/tree").then().statusCode(200)
                .body("data.name", contains("Receitas", "Despesas"))
                .body("[1].children.data.name", hasItem("Compras de mercadorias"));
    }

    @Test
    void aPartnerKeepsItsAddressesAndContacts() {
        Session owner = Api.signup("Loja A");
        String cnpj = Api.numericCnpj();
        Map<String, Object> body = new HashMap<>(Map.of(
                "personType", "company", "document", cnpj, "name", "Fornecedor Ltda", "isSupplier", true,
                "email", "Compras@Fornecedor.com.br", "tags", List.of("atacado"),
                "addresses", List.of(Map.of("street", "Rua A", "city", "São Paulo", "state", "sp",
                        "zipCode", "01310-100", "isDefault", true)),
                "contacts", List.of(Map.of("name", "João"), Map.of("name", "Ana"))));
        String id = create(owner, "/v1/partners", body);

        var partner = as(owner).get("/v1/partners/" + id).then().statusCode(200)
                .body("document", equalTo(cnpj))
                .body("email", equalTo("compras@fornecedor.com.br"))
                .body("tags", contains("atacado"))
                .body("addresses[0].state", equalTo("SP"))
                .body("addresses[0].zipCode", equalTo("01310100"))
                .body("contacts.name", containsInAnyOrder("João", "Ana"))
                .extract().jsonPath();

        // Items without id are created, missing ones are deleted
        Map<String, Object> joao = partner.getMap("contacts.find { it.name == 'João' }");
        body.put("addresses", partner.getList("addresses"));
        body.put("contacts", List.of(joao, Map.of("name", "Carla")));
        as(owner).body(body).when().put("/v1/partners/" + id).then().statusCode(204);
        as(owner).get("/v1/partners/" + id).then().statusCode(200)
                .body("contacts.name", containsInAnyOrder("João", "Carla"))
                .body("contacts.find { it.name == 'João' }.id", equalTo(joao.get("id")));

        String formatted = cnpj.substring(0, 2) + "." + cnpj.substring(2, 5) + "." + cnpj.substring(5, 8) + "/"
                + cnpj.substring(8, 12) + "-" + cnpj.substring(12);
        as(owner).get("/v1/partners/lookup?document=" + formatted).then().statusCode(200).body("id", equalTo(id));
        as(owner).get("/v1/partners/lookup?document=11444777000161").then().statusCode(404);
        as(owner).get("/v1/partners?q=FORNEC").then().statusCode(200).body("id", contains(id));
        as(owner).get("/v1/partners?isSupplier=true").then().statusCode(200).body("id", contains(id));
        as(owner).get("/v1/partners?isSupplier=false").then().statusCode(200).body("$", hasSize(0));
        as(owner).get("/v1/partners?isSupplier=talvez").then().statusCode(400);

        // The document is unique in the company
        as(owner).body(body).when().post("/v1/partners").then().statusCode(409);
        as(owner).get("/v1/partners/" + id + "/revisions").then().statusCode(200)
                .body("type", contains("create", "update"));
    }

    @Test
    void partnersAreValidated() {
        Session owner = Api.signup("Loja A");
        invalid(as(owner).body(Map.of("personType", "individual", "name", "Maria", "document", "12345678900"))
                .when().post("/v1/partners"), "document");
        invalid(as(owner).body(Map.of("personType", "company", "name", "Empresa", "document", "11111111111111"))
                .when().post("/v1/partners"), "document");
        invalid(as(owner).body(Map.of("personType", "individual", "name", "Maria", "isCustomer", false))
                .when().post("/v1/partners"), "isCustomer");
        invalid(as(owner).body(Map.of("personType", "pessoa", "name", "Maria")).when().post("/v1/partners"),
                "personType");
        invalid(as(owner).body(Map.of("personType", "individual", "name", "Maria",
                "addresses", List.of(Map.of("street", "Rua", "city", "X", "state", "XX")))).when().post("/v1/partners"),
                "addresses[0].state");
        as(owner).body(Map.of("personType", "individual", "name", "Maria", "document", "529.982.247-25"))
                .when().post("/v1/partners").then().statusCode(201).body("document", equalTo("52998224725"));
    }

    @Test
    void unitsKeepTheirCodeInUpperCase() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/units", Map.of("code", "dz", "description", "Dúzia"));
        as(owner).get("/v1/units/" + id).then().statusCode(200).body("code", equalTo("DZ")).body("decimals", equalTo(0));
        as(owner).body(Map.of("code", "DZ", "description", "Outra")).when().post("/v1/units").then().statusCode(409);
        invalid(as(owner).body(Map.of("code", "X", "description", "X", "decimals", 5)).when().post("/v1/units"),
                "decimals");
        as(owner).get("/v1/units?q=dúz").then().statusCode(200).body("code", contains("DZ"));
    }

    @Test
    void categoriesFormATreeOfThreeLevels() {
        Session owner = Api.signup("Loja A");
        String parts = create(owner, "/v1/product-categories", Map.of("name", "Peças e Acessórios"));
        as(owner).get("/v1/product-categories/" + parts).then().statusCode(200)
                .body("slug", equalTo("pecas-e-acessorios"));
        String engine = create(owner, "/v1/product-categories", Map.of("name", "Motor", "parentId", parts));
        String filters = create(owner, "/v1/product-categories", Map.of("name", "Filtros", "parentId", engine));

        invalid(as(owner).body(Map.of("name", "Óleo", "parentId", filters)).when().post("/v1/product-categories"),
                "parentId");
        // A category is never under itself or one of its children
        invalid(as(owner).body(Map.of("name", "Peças e Acessórios", "parentId", filters))
                .when().put("/v1/product-categories/" + parts), "parentId");
        as(owner).get("/v1/product-categories/tree").then().statusCode(200)
                .body("data.name", contains("Peças e Acessórios"))
                .body("[0].children[0].children[0].data.name", equalTo("Filtros"));
        as(owner).get("/v1/product-categories?parentId=" + parts).then().statusCode(200)
                .body("name", contains("Motor"));
        // A category with children cannot be deleted
        as(owner).delete("/v1/product-categories/" + parts).then().statusCode(409);
    }

    @Test
    void productsAreSearchedAndLookedUp() {
        Session owner = Api.signup("Loja A");
        String parts = create(owner, "/v1/product-categories", Map.of("name", "Peças"));
        String filters = create(owner, "/v1/product-categories", Map.of("name", "Filtros", "parentId", parts));

        Map<String, Object> oil = product(owner, "oleo-5w30", "49.90");
        oil.put("barcode", "7891000315507");
        oil.put("categoryId", filters);
        String oilId = create(owner, "/v1/products", oil);
        String filterId = create(owner, "/v1/products", product(owner, "FILTRO-1", "19.90"));
        Map<String, Object> service = product(owner, "TROCA", "80.00");
        service.put("kind", "service");
        String serviceId = create(owner, "/v1/products", service);

        as(owner).get("/v1/products/" + oilId).then().statusCode(200).body("sku", equalTo("OLEO-5W30"));
        as(owner).get("/v1/products/" + serviceId).then().statusCode(200).body("controlsStock", equalTo(false));
        as(owner).get("/v1/products/lookup?code=7891000315507").then().statusCode(200).body("id", equalTo(oilId));
        as(owner).get("/v1/products/lookup?code=filtro-1").then().statusCode(200).body("id", equalTo(filterId));
        as(owner).get("/v1/products/lookup?code=000").then().statusCode(404);
        as(owner).get("/v1/products?q=OLEO").then().statusCode(200).body("id", contains(oilId));
        as(owner).get("/v1/products?kind=service").then().statusCode(200).body("id", contains(serviceId));
        // categoryId includes the subcategories
        as(owner).get("/v1/products?categoryId=" + parts).then().statusCode(200).body("id", contains(oilId));
        as(owner).get("/v1/products?salePrice:gte=20&sort=salePrice").then().statusCode(200)
                .body("id", contains(oilId, serviceId));
        as(owner).get("/v1/products?salePrice:lt=20").then().statusCode(200).body("id", contains(filterId));

        // The unit is in use
        as(owner).delete("/v1/units/" + unitId(owner, "UN")).then().statusCode(409);
    }

    @Test
    void productsAreValidated() {
        Session owner = Api.signup("Loja A");
        Map<String, Object> body = product(owner, "P1", "10");
        body.put("barcode", "7891000315508");
        invalid(as(owner).body(body).when().post("/v1/products"), "barcode");
        body = product(owner, "P1", "10");
        body.put("unitId", Api.uuidV7());
        invalid(as(owner).body(body).when().post("/v1/products"), "unitId");
        invalid(as(owner).body(product(owner, "P1", "-1")).when().post("/v1/products"), "salePrice");
        body = product(owner, "P1", "10");
        body.put("ncm", "123");
        invalid(as(owner).body(body).when().post("/v1/products"), "ncm");
        create(owner, "/v1/products", product(owner, "P1", "10"));
        as(owner).body(product(owner, "p1", "12")).when().post("/v1/products").then().statusCode(409);
    }

    @Test
    void theCostIsOnlyForWhoMaySeeIt() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        Map<String, Object> body = product(owner, "P1", "10");
        body.put("costPrice", "6.1234");
        String id = create(owner, "/v1/products", body);

        as(owner).get("/v1/products/" + id).then().statusCode(200)
                .body("costPrice", equalTo("6.1234"))
                .body("averageCost", equalTo("0.0000"));
        as(seller).get("/v1/products/" + id).then().statusCode(200)
                .body("costPrice", nullValue())
                .body("averageCost", nullValue());
        as(seller).get("/v1/products").then().statusCode(200).body("[0].costPrice", nullValue());

        // averageCost is kept by the stock
        body.put("averageCost", "99");
        body.put("salePrice", "11");
        as(owner).body(body).when().put("/v1/products/" + id).then().statusCode(204);
        as(owner).get("/v1/products/" + id).then().statusCode(200)
                .body("averageCost", equalTo("0.0000"))
                .body("salePrice", equalTo("11.00"));
    }

    @Test
    void pricesChangeInBulk() {
        Session owner = Api.signup("Loja A");
        String a = create(owner, "/v1/products", product(owner, "A", "10.00"));
        String b = create(owner, "/v1/products", product(owner, "B", "19.99"));
        String c = create(owner, "/v1/products", product(owner, "C", "5.00"));

        as(owner).body(Map.of("productIds", List.of(a, b), "mode", "percent", "value", "10"))
                .when().post("/v1/products/bulk-price")
                .then().statusCode(200).body("updated", equalTo(2));
        as(owner).get("/v1/products/" + a).then().body("salePrice", equalTo("11.00"));
        as(owner).get("/v1/products/" + b).then().body("salePrice", equalTo("21.99"));
        as(owner).get("/v1/products/" + c).then().body("salePrice", equalTo("5.00"));
        invalid(as(owner).body(Map.of("productIds", List.of(c), "mode", "fixed", "value", "-6"))
                .when().post("/v1/products/bulk-price"), "value");
        invalid(as(owner).body(Map.of("mode", "fixed", "value", "1")).when().post("/v1/products/bulk-price"),
                "productIds");
    }

    @Test
    void productsHaveAnImageAndAGallery() throws IOException {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/products", product(owner, "P1", "10"));

        as(owner).contentType("multipart/form-data").multiPart("file", "p.png", png(), "image/png")
                .when().put("/v1/products/" + id + "/image")
                .then().statusCode(200)
                .body("imageUrl", notNullValue())
                .body("imageThumbUrl", notNullValue());

        String first = as(owner).contentType("multipart/form-data").multiPart("file", "1.png", png(), "image/png")
                .when().post("/v1/products/" + id + "/images")
                .then().statusCode(201).body("sortOrder", equalTo(0)).extract().path("id");
        String second = as(owner).contentType("multipart/form-data").multiPart("file", "2.png", png(), "image/png")
                .multiPart("altText", "Lateral")
                .when().post("/v1/products/" + id + "/images")
                .then().statusCode(201).body("sortOrder", equalTo(1)).extract().path("id");

        as(owner).body(Map.of("imageIds", List.of(second, first)))
                .when().put("/v1/products/" + id + "/images/order")
                .then().statusCode(200).body("id", contains(second, first));
        invalid(as(owner).body(Map.of("imageIds", List.of(second))).when().put("/v1/products/" + id + "/images/order"),
                "imageIds");
        as(owner).delete("/v1/products/" + id + "/images/" + second).then().statusCode(204);
        as(owner).get("/v1/products/" + id + "/images").then().statusCode(200).body("id", contains(first));

        // The gallery goes with the product; the main image comes back with a restore
        as(owner).delete("/v1/products/" + id).then().statusCode(204);
        as(owner).post("/v1/products/" + id + "/restore").then().statusCode(200).body("imageUrl", notNullValue());
        as(owner).get("/v1/products/" + id + "/images").then().statusCode(200).body("$", hasSize(0));
    }

    @Test
    void paymentTermsAddToAHundredPercent() {
        Session owner = Api.signup("Loja A");
        create(owner, "/v1/payment-terms", Map.of("name", "15/30", "installments",
                List.of(Map.of("days", 15, "percent", "50"), Map.of("days", 30, "percent", "50"))));
        invalid(as(owner).body(Map.of("name", "X", "installments",
                List.of(Map.of("days", 15, "percent", "50"), Map.of("days", 30, "percent", "40"))))
                .when().post("/v1/payment-terms"), "installments");
        invalid(as(owner).body(Map.of("name", "X", "installments",
                List.of(Map.of("days", 30, "percent", "50"), Map.of("days", 15, "percent", "50"))))
                .when().post("/v1/payment-terms"), "installments[1].days");
        invalid(as(owner).body(Map.of("name", "X", "installments", List.of())).when().post("/v1/payment-terms"),
                "installments");
    }

    @Test
    void paymentMethodsPointToAnAccount() {
        Session owner = Api.signup("Loja A");
        invalid(as(owner).body(Map.of("name", "Vale", "kind", "voucher", "financialAccountId", Api.uuidV7()))
                .when().post("/v1/payment-methods"), "financialAccountId");
        invalid(as(owner).body(Map.of("name", "Vale", "kind", "cheque")).when().post("/v1/payment-methods"), "kind");
        String account = create(owner, "/v1/financial-accounts", Map.of("name", "Banco", "kind", "checking"));
        create(owner, "/v1/payment-methods", Map.of("name", "Vale", "kind", "voucher", "financialAccountId", account));
        // The account is in use
        as(owner).delete("/v1/financial-accounts/" + account).then().statusCode(409);
    }

    @Test
    void theCurrentBalanceFollowsTheOpeningBalance() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/financial-accounts",
                Map.of("name", "Banco", "kind", "checking", "bankCode", "001", "openingBalance", "100.00",
                        "currentBalance", "999"));
        as(owner).get("/v1/financial-accounts/" + id).then().statusCode(200).body("currentBalance", equalTo("100.00"));
        as(owner).body(Map.of("name", "Banco", "kind", "checking", "openingBalance", "150.00"))
                .when().put("/v1/financial-accounts/" + id).then().statusCode(204);
        as(owner).get("/v1/financial-accounts/" + id).then().statusCode(200).body("currentBalance", equalTo("150.00"));
        invalid(as(owner).body(Map.of("name", "X", "kind", "checking", "bankCode", "1"))
                .when().post("/v1/financial-accounts"), "bankCode");
    }

    @Test
    void theChartOfAccountsKeepsItsSystemCategories() {
        Session owner = Api.signup("Loja A");
        String expenses = as(owner).get("/v1/financial-categories?code=2").then().statusCode(200)
                .extract().path("[0].id");
        as(owner).delete("/v1/financial-categories/" + expenses).then().statusCode(409)
                .body("code", equalTo("system_record"));
        invalid(as(owner).body(Map.of("name", "Juros", "kind", "income", "parentId", expenses))
                .when().post("/v1/financial-categories"), "parentId");
        String fuel = create(owner, "/v1/financial-categories",
                Map.of("code", "2.15", "name", "Combustível", "kind", "expense", "parentId", expenses,
                        "isSystem", true));
        as(owner).get("/v1/financial-categories/" + fuel).then().statusCode(200).body("isSystem", equalTo(false));
        as(owner).delete("/v1/financial-categories/" + fuel).then().statusCode(204);
    }

    @Test
    void costCentersAreACatalog() {
        Session owner = Api.signup("Loja A");
        String id = create(owner, "/v1/cost-centers", Map.of("code", "ADM", "name", "Administrativo"));
        as(owner).get("/v1/cost-centers?active=true").then().statusCode(200).body("id", contains(id));
        as(owner).delete("/v1/cost-centers/" + id).then().statusCode(204);
        as(owner).get("/v1/cost-centers/trash").then().statusCode(200).body("data.id", contains(id));
    }

    @Test
    void registersNeedTheirPermissions() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        as(seller).get("/v1/products").then().statusCode(200);
        as(seller).body(Map.of("code", "DZ", "description", "Dúzia")).when().post("/v1/units").then().statusCode(403);
        as(seller).get("/v1/financial-accounts").then().statusCode(403);
        as(seller).get("/v1/cost-centers").then().statusCode(403);
    }
}
