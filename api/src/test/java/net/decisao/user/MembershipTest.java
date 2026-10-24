package net.decisao.user;

import static net.decisao.support.Api.PASSWORD;
import static net.decisao.support.Api.anonymous;
import static net.decisao.support.Api.as;
import static org.hamcrest.Matchers.contains;
import static org.hamcrest.Matchers.containsInAnyOrder;
import static org.hamcrest.Matchers.equalTo;
import static org.hamcrest.Matchers.hasItem;
import static org.hamcrest.Matchers.not;
import static org.junit.jupiter.api.Assertions.assertEquals;

import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

import io.quarkus.test.junit.QuarkusTest;
import net.decisao.support.Api;
import net.decisao.support.Api.Session;

// Invitations, members, roles and permissions (02 §5, 04 §2 and §4)
@QuarkusTest
class MembershipTest {

    @Test
    void anInvitedUserJoinsWithTheRole() {
        Session owner = Api.signup("Loja A");
        String email = Api.email("vendedor");
        String token = Api.invite(owner, email, "seller");

        // A second pending invitation to the same e-mail is refused
        as(owner).body(Map.of("email", email, "roleIds", List.of(Api.roleId(owner, "seller"))))
                .when().post("/v1/users/invitations")
                .then().statusCode(409).body("code", equalTo("duplicate"));

        anonymous().get("/v1/auth/invitations/" + token)
                .then().statusCode(200)
                .body("hasAccount", equalTo(false))
                .body("companyName", equalTo("Loja A"));
        anonymous().body(Map.of("name", "Vendedor", "password", "fraca"))
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(422).body("code", equalTo("validation_error"));
        anonymous().body(Map.of("name", "Vendedor", "password", PASSWORD))
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(200)
                .body("roles", contains("seller"))
                .body("company.id", equalTo(owner.companyId()));
        anonymous().body(Map.of("name", "Vendedor", "password", PASSWORD))
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(404).body("code", equalTo("not_found"));
    }

    @Test
    void permissionsComeFromTheRoles() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");

        as(seller).get("/v1/colors").then().statusCode(200);
        as(seller).body(Map.of("name", "blue", "rgb", "#00f"))
                .when().post("/v1/colors")
                .then().statusCode(403)
                .contentType("application/problem+json")
                .body("code", equalTo("forbidden"));
        as(seller).get("/v1/colors/trash").then().statusCode(403);
        as(seller).get("/v1/users").then().statusCode(403);
        as(seller).body(Map.of("code", "x", "name", "x")).when().post("/v1/roles").then().statusCode(403);
        as(seller).get("/v1/auth/me")
                .then().statusCode(200)
                .body("permissions", hasItem("colors.read"))
                .body("permissions", not(hasItem("colors.create")));

        // A custom role applies at once (the access cache is invalidated on every change)
        String editor = as(owner)
                .body(Map.of("code", "color_editor", "name", "Editor de cores",
                        "permissionCodes", List.of("colors.read", "colors.create")))
                .when().post("/v1/roles")
                .then().statusCode(201)
                .extract().path("id");
        as(owner).body(Map.of("code", "bad", "name", "Bad", "permissionCodes", List.of("nope.read")))
                .when().post("/v1/roles")
                .then().statusCode(422);
        as(owner).body(Map.of("roleIds", List.of(Api.roleId(owner, "seller"), editor), "status", "active"))
                .when().put("/v1/users/" + memberId(owner, seller.email()))
                .then().statusCode(200);
        as(seller).body(Map.of("name", "blue", "rgb", "#00f"))
                .when().post("/v1/colors")
                .then().statusCode(201);
    }

    @Test
    void systemRolesAreProtected() {
        Session owner = Api.signup("Loja A");
        List<String> codes = as(owner).get("/v1/roles?sort=code").then().statusCode(200)
                .extract().jsonPath().getList("code");
        assertEquals(List.of("admin", "finance", "manager", "owner", "seller", "stock_keeper", "technician"), codes);

        as(owner).delete("/v1/roles/" + Api.roleId(owner, "seller"))
                .then().statusCode(409).body("code", equalTo("cannot_delete"));
        as(owner).body(Map.of("code", "owner", "name", "Dono", "permissionCodes", List.of()))
                .when().put("/v1/roles/" + Api.roleId(owner, "owner"))
                .then().statusCode(409).body("code", equalTo("conflict"));
        as(owner).get("/v1/permissions").then().statusCode(200).body("module", hasItem("catalog"));
    }

    @Test
    void theCompanyNeverLosesItsLastOwner() {
        Session owner = Api.signup("Loja A");
        String ownerMember = memberId(owner, owner.email());
        as(owner).body(Map.of("roleIds", List.of(Api.roleId(owner, "admin")), "status", "active"))
                .when().put("/v1/users/" + ownerMember)
                .then().statusCode(409).body("code", equalTo("last_owner"));
        as(owner).delete("/v1/users/" + ownerMember)
                .then().statusCode(409).body("code", equalTo("last_owner"));
    }

    @Test
    void aSuspendedMemberLosesAccess() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        as(owner).body(Map.of("roleIds", List.of(Api.roleId(owner, "seller")), "status", "suspended"))
                .when().put("/v1/users/" + memberId(owner, seller.email()))
                .then().statusCode(200);

        as(seller).get("/v1/colors").then().statusCode(403).body("code", equalTo("membership_inactive"));
        anonymous().body(Map.of("refreshToken", seller.refreshToken()))
                .when().post("/v1/auth/refresh")
                .then().statusCode(401);
        anonymous().body(Map.of("email", seller.email(), "password", PASSWORD))
                .when().post("/v1/auth/signin")
                .then().statusCode(403).body("code", equalTo("membership_inactive"));
    }

    @Test
    void aRemovedMemberGoesToTheTrashAndComesBack() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String member = memberId(owner, seller.email());

        as(owner).delete("/v1/users/" + member).then().statusCode(204);
        as(owner).get("/v1/users/trash").then().statusCode(200).body("data.id", hasItem(member));
        as(owner).post("/v1/users/" + member + "/restore").then().statusCode(200);
        as(owner).get("/v1/users/" + member + "/revisions")
                .then().statusCode(200)
                .body("type", contains("create", "delete", "create"));
    }

    @Test
    void oneUserWorksForTwoCompanies() {
        Session ownerA = Api.signup("Loja A");
        Session ownerB = Api.signup("Loja B");
        String token = Api.invite(ownerB, ownerA.email(), "admin");

        anonymous().get("/v1/auth/invitations/" + token).then().statusCode(200).body("hasAccount", equalTo(true));
        // An existing account accepts signed in as that user (or with its password)
        anonymous().body(Map.of())
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(401).body("code", equalTo("invalid_credentials"));
        String joined = as(ownerA).body(Map.of())
                .when().post("/v1/auth/invitations/" + token + "/accept")
                .then().statusCode(200)
                .body("company.id", equalTo(ownerB.companyId()))
                .body("roles", contains("admin"))
                .body("companies.tenantId", containsInAnyOrder(ownerA.companyId(), ownerB.companyId()))
                .extract().path("accessToken");

        as(joined).body(Map.of("tenantId", ownerA.companyId()))
                .when().post("/v1/auth/switch-tenant")
                .then().statusCode(200).body("company.id", equalTo(ownerA.companyId()));
        as(joined).body(Map.of("tenantId", Api.cnpj()))
                .when().post("/v1/auth/switch-tenant")
                .then().statusCode(403).body("code", equalTo("membership_inactive"));
        anonymous().body(Map.of("email", ownerA.email(), "password", PASSWORD, "tenantId", ownerB.companyId()))
                .when().post("/v1/auth/signin")
                .then().statusCode(200).body("company.id", equalTo(ownerB.companyId()));
    }

    // Decimals travel as strings with the scale of their column (01 §5)
    @Test
    void decimalsAreStrings() {
        Session owner = Api.signup("Loja A");
        Session seller = Api.member(owner, "seller");
        String member = memberId(owner, seller.email());
        as(owner).body(Map.of("roleIds", List.of(Api.roleId(owner, "seller")), "status", "active",
                "commissionPercent", "12.5"))
                .when().put("/v1/users/" + member)
                .then().statusCode(200);
        as(owner).get("/v1/users/" + member).then().statusCode(200).body("commissionPercent", equalTo("12.5000"));
        // A number is taken too
        as(owner).body(Map.of("roleIds", List.of(Api.roleId(owner, "seller")), "status", "active",
                "commissionPercent", 7))
                .when().put("/v1/users/" + member)
                .then().statusCode(200);
        as(owner).get("/v1/users/" + member).then().statusCode(200).body("commissionPercent", equalTo("7.0000"));
    }

    private static String memberId(Session owner, String email) {
        List<Map<String, Object>> members = as(owner).get("/v1/users").then().statusCode(200)
                .extract().jsonPath().getList("$");
        return members.stream()
                .filter(m -> email.equals(((Map<?, ?>) m.get("user")).get("email")))
                .map(m -> (String) m.get("id")).findFirst().orElseThrow();
    }
}
