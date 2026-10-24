package net.decisao.support;

import static io.restassured.RestAssured.given;

import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.util.List;
import java.util.Map;
import java.util.UUID;

import javax.sql.DataSource;

import io.quarkus.arc.Arc;
import io.quarkus.test.common.DevServicesContext;
import io.restassured.http.ContentType;
import io.restassured.path.json.JsonPath;
import io.restassured.specification.RequestSpecification;

/**
 * What the API tests share: unique companies and e-mails per test, signup and signin, and
 * the links the API e-mails (read from email_outbox, since the scheduler is off in tests).
 *
 * The database is the API's DataSource in @QuarkusTest, and the Dev Services database over
 * JDBC in @QuarkusIntegrationTest (the *IT classes, against the jar or the native binary).
 */
public final class Api {

    public static final String PASSWORD = "Senha@E2e2026";

    private static volatile Map<String, String> devServices;

    private Api() {
    }

    /** Called by the *IT classes (DevServicesContext.ContextAware) with the Dev Services settings. */
    public static void useDevServices(DevServicesContext context) {
        devServices = context.devServicesProperties();
    }

    public static Connection connection() throws SQLException {
        Map<String, String> settings = devServices;
        if (settings != null) {
            return DriverManager.getConnection(settings.get("quarkus.datasource.jdbc.url"),
                    settings.get("quarkus.datasource.username"), settings.get("quarkus.datasource.password"));
        }
        return Arc.container().instance(DataSource.class).get().getConnection();
    }

    /** A session of the signup or signin answer (AuthResponse). */
    public record Session(String accessToken, String refreshToken, String userId, String companyId, String email) {

        static Session of(JsonPath auth, String email) {
            return new Session(auth.getString("accessToken"), auth.getString("refreshToken"),
                    auth.getString("user.id"), auth.getString("company.id"), email);
        }
    }

    public static RequestSpecification anonymous() {
        return given().contentType(ContentType.JSON).accept(ContentType.JSON);
    }

    public static RequestSpecification as(Session session) {
        return as(session.accessToken());
    }

    public static RequestSpecification as(String accessToken) {
        return anonymous().auth().oauth2(accessToken);
    }

    public static String unique() {
        return UUID.randomUUID().toString().replace("-", "").substring(0, 8);
    }

    /** A new UUID v7, the only version the API takes as id. */
    public static String uuidV7() {
        UUID random = UUID.randomUUID();
        long high = (System.currentTimeMillis() << 16) | 0x7000L | (random.getMostSignificantBits() & 0x0FFFL);
        long low = (random.getLeastSignificantBits() & 0x3FFFFFFFFFFFFFFFL) | 0x8000000000000000L;
        return new UUID(high, low).toString();
    }

    public static String email(String name) {
        return name + "+" + unique() + "@e2e.test";
    }

    /** A valid alphanumeric CNPJ that no other test uses. */
    public static String cnpj() {
        return cnpj("1" + unique().substring(0, 6).toUpperCase() + "00001");
    }

    /** A valid CNPJ of digits only, the format before July 2026. */
    public static String numericCnpj() {
        return cnpj(String.format("%08d", Math.floorMod(UUID.randomUUID().getLeastSignificantBits(), 100_000_000L))
                + "0001");
    }

    // Check digits of the alphanumeric CNPJ: each character is worth its ASCII code - 48
    public static String cnpj(String base12) {
        String value = base12;
        for (int round = 0; round < 2; round++) {
            int weight = value.length() - 7;
            int total = 0;
            for (char c : value.toCharArray()) {
                total += (c - 48) * weight;
                weight = weight == 2 ? 9 : weight - 1;
            }
            int rest = total % 11;
            value += rest < 2 ? "0" : String.valueOf(11 - rest);
        }
        return value;
    }

    public static Map<String, Object> signupBody(String email, String cnpj, String tradeName) {
        return Map.of(
                "user", Map.of("name", "Dona " + tradeName, "email", email, "password", PASSWORD,
                        "phone", "11999998888", "acceptTerms", true),
                "company", Map.of("cnpj", cnpj, "legalName", tradeName + " LTDA", "tradeName", tradeName,
                        "taxRegime", "simples_nacional"));
    }

    /** A new company with its owner. */
    public static Session signup(String tradeName) {
        String email = email("dona");
        JsonPath auth = anonymous().body(signupBody(email, cnpj(), tradeName))
                .when().post("/v1/auth/signup")
                .then().statusCode(201)
                .extract().jsonPath();
        return Session.of(auth, email);
    }

    public static Session signin(String email, String password) {
        JsonPath auth = anonymous().body(Map.of("email", email, "password", password))
                .when().post("/v1/auth/signin")
                .then().statusCode(200)
                .extract().jsonPath();
        return Session.of(auth, email);
    }

    /** The role of the company with this code (owner, admin, seller, ...). */
    public static String roleId(Session session, String code) {
        List<Map<String, Object>> roles = as(session).get("/v1/roles").then().statusCode(200)
                .extract().jsonPath().getList("$");
        return roles.stream().filter(role -> code.equals(role.get("code")))
                .map(role -> (String) role.get("id")).findFirst().orElseThrow();
    }

    /** Invites the e-mail with the role and answers the token of the link in the e-mail. */
    public static String invite(Session owner, String email, String roleCode) {
        as(owner).body(Map.of("email", email, "roleIds", List.of(roleId(owner, roleCode))))
                .when().post("/v1/users/invitations")
                .then().statusCode(201);
        return mailedToken(email, "invite");
    }

    /** A new member of the owner's company with the role, signed in. */
    public static Session member(Session owner, String roleCode) {
        String email = email(roleCode);
        String token = invite(owner, email, roleCode);
        JsonPath auth = anonymous().body(Map.of("name", "Membro " + roleCode, "password", PASSWORD))
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(200)
                .extract().jsonPath();
        return Session.of(auth, email);
    }

    /** The token in the link of the newest e-mail of this template sent to the address. */
    public static String mailedToken(String email, String template) {
        try (Connection connection = connection();
                PreparedStatement query = connection.prepareStatement("""
                        select payload ->> 'link' from public.email_outbox
                        where to_email = ? and template = ? order by created_at desc limit 1
                        """)) {
            query.setString(1, email.toLowerCase());
            query.setString(2, template);
            try (ResultSet rows = query.executeQuery()) {
                if (!rows.next()) {
                    throw new AssertionError("No " + template + " e-mail to " + email);
                }
                String link = rows.getString(1);
                return link.substring(link.indexOf("token=") + "token=".length());
            }
        } catch (SQLException e) {
            throw new IllegalStateException(e);
        }
    }
}
