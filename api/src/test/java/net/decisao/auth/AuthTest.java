package net.decisao.auth;

import static net.decisao.support.Api.PASSWORD;
import static net.decisao.support.Api.anonymous;
import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.not;
import static org.hamcrest.Matchers.notNullValue;
import static org.hamcrest.Matchers.nullValue;
import static org.junit.jupiter.api.Assertions.assertNotEquals;

import java.util.List;
import java.util.Map;
import java.util.UUID;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Signup, signin, tokens, sessions and passwords (02 §5, 04 §3)
@QuarkusTest
class AuthTest {

    @Test
    void signupCreatesTheCompanyWithItsOwner() {
        String email = Api.email("dona");
        String cnpj = Api.cnpj();
        anonymous().body(Api.signupBody(email, cnpj, "Loja A"))
                .when().post("/v1/auth/signup")
                .then().statusCode(201)
                .body("accessToken", notNullValue())
                .body("refreshToken", notNullValue())
                .body("roles", contains("owner"))
                .body("permissions", contains("*"))
                .body("company.id", equalTo(cnpj))
                .body("company.cnpj", equalTo(cnpj))
                .body("company.logoUrl", nullValue())
                .body("user.email", equalTo(email))
                .body("user.avatarUrl", nullValue())
                .body("companies[0].tenantId", equalTo(cnpj));
        Api.mailedToken(email, "welcome");
    }

    // CNPJs of digits only keep working next to the alphanumeric ones
    @Test
    void signupTakesANumericCnpj() {
        String cnpj = Api.numericCnpj();
        anonymous().body(Api.signupBody(Api.email("dona"), cnpj, "Loja Numérica"))
                .when().post("/v1/auth/signup")
                .then().statusCode(201)
                .body("company.id", equalTo(cnpj));
    }

    @Test
    void signupRefusesInvalidDataAndExistingCompanyOrEmail() {
        anonymous().body(Map.of(
                "user", Map.of("name", "X", "email", "bad", "password", "short", "acceptTerms", false),
                "company", Map.of("cnpj", "11111111111111", "legalName", "X", "tradeName", "X")))
                .when().post("/v1/auth/signup")
                .then().statusCode(422)
                .contentType("application/problem+json")
                .body("code", equalTo("validation_error"));

        Session owner = Api.signup("Loja A");
        anonymous().body(Api.signupBody(Api.email("outra"), owner.companyId(), "Outra"))
                .when().post("/v1/auth/signup")
                .then().statusCode(409).body("code", equalTo("company_already_registered"));
        anonymous().body(Api.signupBody(owner.email(), Api.cnpj(), "Outra"))
                .when().post("/v1/auth/signup")
                .then().statusCode(409).body("code", equalTo("email_already_registered"));
    }

    @Test
    void signinChecksTheCredentials() {
        Session owner = Api.signup("Loja A");
        anonymous().body(Map.of("email", owner.email(), "password", "Errada123"))
                .when().post("/v1/auth/signin")
                .then().statusCode(401).body("code", equalTo("invalid_credentials"));
        anonymous().body(Map.of("email", Api.email("ninguem"), "password", PASSWORD))
                .when().post("/v1/auth/signin")
                .then().statusCode(401).body("code", equalTo("invalid_credentials"));

        // The e-mail is compared in lower case
        Session session = Api.signin(owner.email().toUpperCase(), PASSWORD);
        as(session).get("/v1/auth/me")
                .then().statusCode(200)
                .body("user.email", equalTo(owner.email()))
                .body("company.tradeName", equalTo("Loja A"))
                .body("roles", contains("owner"));
    }

    @Test
    void protectedRoutesNeedAValidToken() {
        anonymous().get("/v1/colors")
                .then().statusCode(401)
                .contentType("application/problem+json")
                .body("code", equalTo("unauthorized"));
        as("not.a.jwt").get("/v1/colors")
                .then().statusCode(401).body("code", equalTo("token_invalid"));
    }

    @Test
    void refreshRotatesAndReuseEndsTheSession() {
        Session owner = Api.signup("Loja A");
        String rotated = anonymous().body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(200)
                .extract().path("refreshToken");
        assertNotEquals(owner.refreshToken(), rotated);

        // Presenting the old token again revokes the whole family, the newest token too
        anonymous().body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401).body("code", equalTo("token_invalid"));
        anonymous().body(Map.of("refreshToken", rotated))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401).body("code", equalTo("token_invalid"));
    }

    @Test
    void signoutRevokesTheRefreshToken() {
        Session owner = Api.signup("Loja A");
        as(owner).body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/signout")
                .then().statusCode(204);
        anonymous().body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401).body("code", equalTo("token_invalid"));
    }

    @Test
    void sessionsCanBeListedAndEnded() {
        Session owner = Api.signup("Loja A");
        Session other = Api.signin(owner.email(), PASSWORD);

        List<Map<String, Object>> sessions = as(owner).get("/v1/auth/sessions")
                .then().statusCode(200)
                .body("current", hasItem(true))
                .extract().jsonPath().getList("$");
        String otherFamily = sessions.stream().filter(s -> !Boolean.TRUE.equals(s.get("current")))
                .map(s -> (String) s.get("familyId")).findFirst().orElseThrow();

        as(owner).delete("/v1/auth/sessions/" + otherFamily).then().statusCode(204);
        anonymous().body(Map.of("refreshToken", other.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401);
        as(owner).delete("/v1/auth/sessions/" + UUID.randomUUID())
                .then().statusCode(404).body("code", equalTo("not_found"));
    }

    @Test
    void changePasswordEndsTheOtherSessions() {
        Session owner = Api.signup("Loja A");
        Session other = Api.signin(owner.email(), PASSWORD);

        as(owner).body(Map.of("currentPassword", "Errada123", "newPassword", "Nova@Senha2026"))
                .when().post("/v1/auth/change-password")
                .then().statusCode(422).body("code", equalTo("validation_error"));
        as(owner).body(Map.of("currentPassword", PASSWORD, "newPassword", "Nova@Senha2026"))
                .when().post("/v1/auth/change-password")
                .then().statusCode(204);

        anonymous().body(Map.of("refreshToken", other.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401);
        anonymous().body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(200);
        Api.signin(owner.email(), "Nova@Senha2026");
    }

    @Test
    void recoverAndResetThePassword() {
        Session owner = Api.signup("Loja A");
        anonymous().body(Map.of("email", Api.email("ninguem")))
                .when().post("/v1/auth/recover-password")
                .then().statusCode(202);
        anonymous().body(Map.of("email", owner.email()))
                .when().post("/v1/auth/recover-password")
                .then().statusCode(202);
        String token = Api.mailedToken(owner.email(), "reset_password");

        anonymous().body(Map.of("token", token, "newPassword", "123"))
                .when().post("/v1/auth/reset-password")
                .then().statusCode(422);
        anonymous().body(Map.of("token", token, "newPassword", "Outra@Senha2026"))
                .when().post("/v1/auth/reset-password")
                .then().statusCode(204);
        // Single use
        anonymous().body(Map.of("token", token, "newPassword", "Outra@Senha2026"))
                .when().post("/v1/auth/reset-password")
                .then().statusCode(422);

        // A reset ends every session
        anonymous().body(Map.of("refreshToken", owner.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401);
        Api.signin(owner.email(), "Outra@Senha2026");
    }

    @Test
    void fiveWrongPasswordsLockTheAccount() {
        Session owner = Api.signup("Loja A");
        for (int i = 0; i < 5; i++) {
            anonymous().body(Map.of("email", owner.email(), "password", "Errada123"))
                    .when().post("/v1/auth/signin")
                    .then().statusCode(401).body("code", equalTo("invalid_credentials"));
        }
        anonymous().body(Map.of("email", owner.email(), "password", PASSWORD))
                .when().post("/v1/auth/signin")
                .then().statusCode(401).body("code", equalTo("account_locked"));
    }

    @Test
    void meCanBeUpdated() {
        Session owner = Api.signup("Loja A");
        as(owner).body(Map.of("name", "Maria Souza", "phone", "11988887777", "locale", "pt-BR"))
                .when().put("/v1/auth/me")
                .then().statusCode(200);
        as(owner).get("/v1/auth/me")
                .then().statusCode(200)
                .body("user.name", equalTo("Maria Souza"))
                .body("user.phone", equalTo("11988887777"))
                .body("permissions", not(hasItem("colors.read")));
    }
}
