package net.decisao.util;

import static net.decisao.support.Api.anonymous;
import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasKey;
import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.List;
import java.util.regex.Pattern;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// /utils (04 §13) against UtilStubs, and /enums
@QuarkusTest
class UtilTest {

    @Test
    void theCepIsLookedUpWithAFallback() {
        anonymous().get("/v1/utils/cep/01310-100").then().statusCode(200)
                .body("zipCode", equalTo("01310100"))
                .body("street", equalTo("Avenida Paulista"))
                .body("district", equalTo("Bela Vista"))
                .body("city", equalTo("São Paulo"))
                .body("cityIbgeCode", equalTo("3550308"))
                .body("state", equalTo("SP"));
        // BrasilAPI fails: ViaCEP answers
        anonymous().get("/v1/utils/cep/99999999").then().statusCode(200)
                .body("zipCode", equalTo("99999999"))
                .body("city", equalTo("Curitiba"));
        anonymous().get("/v1/utils/cep/00000000").then().statusCode(404).body("code", equalTo("not_found"));
        anonymous().get("/v1/utils/cep/123").then().statusCode(422).body("errors.cep[0]", equalTo("CEP deve ter 8 dígitos."));
    }

    @Test
    void theCnpjIsLookedUpAndCached() {
        int before = UtilStubs.CNPJ_CALLS.get();
        for (int i = 0; i < 2; i++) {
            anonymous().get("/v1/utils/cnpj/19131243000197").then().statusCode(200)
                    .body("legalName", equalTo("EMPRESA TESTE LTDA"))
                    .body("tradeName", equalTo("TESTE"))
                    .body("status", equalTo("ATIVA"))
                    .body("openedAt", equalTo("2013-10-03"))
                    .body("cnae.code", equalTo("9430800"))
                    .body("phone", equalTo("1123456789"))
                    .body("address.street", equalTo("AVENIDA PAULISTA"))
                    .body("address.cityIbgeCode", equalTo("3550308"));
        }
        assertEquals(before + 1, UtilStubs.CNPJ_CALLS.get());
        anonymous().get("/v1/utils/cnpj/11222333000181").then().statusCode(404);
        anonymous().get("/v1/utils/cnpj/11111111111111").then().statusCode(422);
    }

    @Test
    void citiesAndBanksNeedASession() {
        anonymous().get("/v1/utils/banks").then().statusCode(401);
        anonymous().get("/v1/utils/ibge/cities?state=AC").then().statusCode(401);
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/utils/ibge/cities?state=ac").then().statusCode(200)
                .body("name", contains("Acrelândia", "Rio Branco"))
                .body("[1].ibgeCode", equalTo("1200401"));
        as(owner).get("/v1/utils/ibge/cities?state=XX").then().statusCode(422);
        as(owner).get("/v1/utils/banks").then().statusCode(200)
                .body("code", contains("001", "104"));
    }

    @Test
    void enumsHaveLabels() {
        anonymous().get("/v1/enums").then().statusCode(401);
        Session owner = Api.signup("Loja A");
        as(owner).get("/v1/enums").then().statusCode(200)
                .body("$", hasKey("paymentMethodKind"))
                .body("personType.find { it.value == 'individual' }.label", equalTo("Pessoa física"))
                .body("state", org.hamcrest.Matchers.hasSize(27));
    }

    // Every @Pattern enum of the entities is in CustomEnums with the same values
    @Test
    void enumsMatchTheEntities() throws Exception {
        record Field(Class<?> type, String field, String enumName) {
        }
        for (Field each : List.of(
                new Field(net.decisao.partner.Partner.class, "personType", "personType"),
                new Field(net.decisao.partner.Partner.class, "ieIndicator", "ieIndicator"),
                new Field(net.decisao.partner.PartnerAddress.class, "kind", "addressKind"),
                new Field(net.decisao.product.Product.class, "kind", "productKind"),
                new Field(net.decisao.payment.PaymentMethod.class, "kind", "paymentMethodKind"),
                new Field(net.decisao.finance.FinancialAccount.class, "kind", "financialAccountKind"),
                new Field(net.decisao.finance.FinancialCategory.class, "kind", "financialCategoryKind"),
                new Field(net.decisao.finance.FinancialCategory.class, "dreGroup", "dreGroup"),
                new Field(net.decisao.stock.InventoryCount.class, "scope", "inventoryScope"),
                new Field(net.decisao.finance.FinancialTitle.class, "kind", "financialTitleKind"),
                new Field(net.decisao.sales.SalesOrder.class, "channel", "salesChannel"),
                new Field(net.decisao.sales.SalesOrder.class, "status", "salesOrderStatus"),
                new Field(net.decisao.service.ServiceOrder.class, "priority", "serviceOrderPriority"),
                new Field(net.decisao.service.ServiceOrder.class, "serviceLocation", "serviceLocation"))) {
            String regexp = each.type().getDeclaredField(each.field())
                    .getAnnotation(jakarta.validation.constraints.Pattern.class).regexp();
            List<String> values = CustomEnums.ALL.get(each.enumName()).stream().map(CustomEnums.Option::value).toList();
            assertEquals(List.of(regexp.split(Pattern.quote("|"))), values, each.enumName());
        }
    }
}
