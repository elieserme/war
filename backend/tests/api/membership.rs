// Invitations, members, roles and permissions (02 §5, 04 §2)

use serde_json::{Value, json};

use crate::support::*;

#[tokio::test]
async fn an_invited_user_joins_with_the_role() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let email = email("vendedor");
    let token = api.invite(&owner, &email, "seller").await;
    // A second pending invitation to the same e-mail is refused
    let seller = api.role_id(&owner, "seller").await;
    api.post(
        "/v1/users/invitations",
        json!({"email": email, "roleIds": [seller]}),
        Some(&owner),
    )
    .await
    .problem(409, "duplicate");
    let invitations = api
        .get("/v1/users/invitations", Some(&owner))
        .await
        .expect(200);
    assert_eq!(s(&invitations, "[0].status"), "pending");
    let preview = api
        .get(&format!("/v1/auth/invitations/{token}"), None)
        .await
        .expect(200);
    assert_eq!(preview["hasAccount"], json!(false));
    assert_eq!(s(&preview, "companyName"), "Loja A");
    let accept = format!("/v1/auth/invitations/{token}/accept");
    api.post(
        &accept,
        json!({"name": "Vendedor", "password": "fraca"}),
        None,
    )
    .await
    .invalid("password");
    api.post(&accept, json!({"password": PASSWORD}), None)
        .await
        .invalid("name");
    let auth = api
        .post(
            &accept,
            json!({"name": "Vendedor", "password": PASSWORD}),
            None,
        )
        .await
        .expect(200);
    assert_eq!(auth["roles"], json!(["seller"]));
    assert_eq!(s(&auth, "company.id"), owner.company_id);
    api.post(
        &accept,
        json!({"name": "Vendedor", "password": PASSWORD}),
        None,
    )
    .await
    .problem(404, "not_found");
    assert_eq!(
        s(
            &api.get("/v1/users/invitations", Some(&owner))
                .await
                .expect(200),
            "[0].status"
        ),
        "accepted"
    );
}

#[tokio::test]
async fn invitations_can_be_resent_and_revoked() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let email = email("convidado");
    let first = api.invite(&owner, &email, "seller").await;
    let id = s(
        &api.get("/v1/users/invitations", o).await.expect(200),
        "[0].id",
    );
    api.post(
        &format!("/v1/users/invitations/{id}/resend"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    let second = api.mailed_token(&email, "invite").await;
    assert_ne!(first, second);
    api.get(&format!("/v1/auth/invitations/{first}"), None)
        .await
        .expect(404);
    api.get(&format!("/v1/auth/invitations/{second}"), None)
        .await
        .expect(200);
    api.delete(&format!("/v1/users/invitations/{id}"), o)
        .await
        .expect(204);
    api.get(&format!("/v1/auth/invitations/{second}"), None)
        .await
        .expect(404);
    let body = api
        .post(
            &format!("/v1/users/invitations/{id}/resend"),
            json!(null),
            o,
        )
        .await
        .problem(409, "conflict");
    assert_eq!(s(&body, "detail"), "Este convite já foi revogado.");
    api.post(
        "/v1/users/invitations",
        json!({"email": "x@e2e.test", "roleIds": []}),
        o,
    )
    .await
    .invalid("roleIds");
    api.post(
        "/v1/users/invitations",
        json!({"email": "x@e2e.test", "roleIds": [uuid_v7()]}),
        o,
    )
    .await
    .problem(422, "invalid_reference");
    api.post(
        "/v1/users/invitations",
        json!({"email": owner.email, "roleIds": [api.role_id(&owner, "admin").await]}),
        o,
    )
    .await
    .problem(409, "duplicate");
}

#[tokio::test]
async fn permissions_come_from_the_roles() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let sl = Some(&seller);
    api.get("/v1/colors", sl).await.expect(200);
    api.post("/v1/colors", json!({"name": "blue", "rgb": "#00f"}), sl)
        .await
        .problem(403, "forbidden");
    api.get("/v1/colors/trash", sl).await.expect(403);
    api.get("/v1/users", sl).await.expect(403);
    api.post("/v1/roles", json!({"code": "x", "name": "x"}), sl)
        .await
        .expect(403);
    let me = api.get("/v1/auth/me", sl).await.expect(200);
    let permissions: Vec<String> = serde_json::from_value(me["permissions"].clone()).unwrap();
    assert!(permissions.contains(&"colors.read".to_string()));
    assert!(!permissions.contains(&"colors.create".to_string()));
    // A custom role applies at once (the access cache is invalidated on every change)
    let editor = s(
        &api.post("/v1/roles", json!({"code": "color_editor", "name": "Editor de cores", "permissionCodes": ["colors.read", "colors.create", "colors.read"]}), Some(&owner))
            .await
            .expect(201),
        "id",
    );
    let role = api
        .get(&format!("/v1/roles/{editor}"), Some(&owner))
        .await
        .expect(200);
    assert_eq!(
        role["permissionCodes"],
        json!(["colors.create", "colors.read"])
    );
    assert_eq!(role["isSystem"], json!(false));
    api.post(
        "/v1/roles",
        json!({"code": "bad", "name": "Bad", "permissionCodes": ["nope.read"]}),
        Some(&owner),
    )
    .await
    .invalid("permissionCodes");
    api.post(
        "/v1/roles",
        json!({"code": "Bad Code", "name": "Bad"}),
        Some(&owner),
    )
    .await
    .invalid("code");
    let member = api.member_id(&owner, &seller.email).await;
    let roles = json!([api.role_id(&owner, "seller").await, editor]);
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "status": "active"}),
        Some(&owner),
    )
    .await
    .expect(200);
    api.post("/v1/colors", json!({"name": "blue", "rgb": "#00f"}), sl)
        .await
        .expect(201);
}

#[tokio::test]
async fn system_roles_are_protected() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    assert_eq!(
        all(&api.get("/v1/roles?sort=code", o).await.expect(200), "code"),
        [
            "admin",
            "finance",
            "manager",
            "owner",
            "seller",
            "stock_keeper",
            "technician"
        ]
    );
    let seller = api.role_id(&owner, "seller").await;
    api.delete(&format!("/v1/roles/{seller}"), o)
        .await
        .problem(409, "cannot_delete");
    let owner_role = api.role_id(&owner, "owner").await;
    api.put(
        &format!("/v1/roles/{owner_role}"),
        json!({"code": "owner", "name": "Dono", "permissionCodes": []}),
        o,
    )
    .await
    .problem(409, "conflict");
    api.put(
        &format!("/v1/roles/{seller}"),
        json!({"code": "vendedor", "name": "Vendedor"}),
        o,
    )
    .await
    .invalid("code");
    // isSystem stays as it was
    api.put(&format!("/v1/roles/{seller}"), json!({"code": "seller", "name": "Vendas", "isSystem": false, "permissionCodes": ["sales.read"]}), o)
        .await
        .expect(204);
    assert_eq!(
        api.get(&format!("/v1/roles/{seller}"), o).await.expect(200)["isSystem"],
        json!(true)
    );
    let modules = api.get("/v1/permissions", o).await.expect(200);
    assert!(all(&modules, "module").contains(&"catalog".to_string()));
    let total: usize = modules
        .as_array()
        .unwrap()
        .iter()
        .map(|m| m["permissions"].as_array().unwrap().len())
        .sum();
    assert_eq!(total, 155);
}

#[tokio::test]
async fn the_company_never_loses_its_last_owner() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let member = api.member_id(&owner, &owner.email).await;
    let admin = api.role_id(&owner, "admin").await;
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": [admin], "status": "active"}),
        o,
    )
    .await
    .problem(409, "last_owner");
    api.delete(&format!("/v1/users/{member}"), o)
        .await
        .problem(409, "last_owner");
    // Only an owner gives the owner role
    let manager = api.member(&owner, "admin").await;
    let seller = api.member(&owner, "seller").await;
    let seller_member = api.member_id(&owner, &seller.email).await;
    let owner_role = api.role_id(&owner, "owner").await;
    api.put(
        &format!("/v1/users/{seller_member}"),
        json!({"roleIds": [owner_role]}),
        Some(&manager),
    )
    .await
    .problem(403, "forbidden");
    api.put(
        &format!("/v1/users/{seller_member}"),
        json!({"roleIds": [owner_role]}),
        o,
    )
    .await
    .expect(200);
    // With two owners, one may step down
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": [admin], "status": "active"}),
        o,
    )
    .await
    .expect(200);
}

#[tokio::test]
async fn a_suspended_member_loses_access() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let member = api.member_id(&owner, &seller.email).await;
    let roles = json!([api.role_id(&owner, "seller").await]);
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "status": "suspended"}),
        Some(&owner),
    )
    .await
    .expect(200);
    api.get("/v1/colors", Some(&seller))
        .await
        .problem(403, "membership_inactive");
    api.post(
        "/v1/auth/refresh",
        json!({"refreshToken": seller.refresh}),
        None,
    )
    .await
    .expect(401);
    api.post(
        "/v1/auth/signin",
        json!({"email": seller.email, "password": PASSWORD}),
        None,
    )
    .await
    .problem(403, "membership_inactive");
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "status": "gone"}),
        Some(&owner),
    )
    .await
    .invalid("status");
}

#[tokio::test]
async fn a_removed_member_goes_to_the_trash_and_comes_back() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let seller = api.member(&owner, "seller").await;
    let member = api.member_id(&owner, &seller.email).await;
    api.delete(&format!("/v1/users/{member}"), o)
        .await
        .expect(204);
    api.get("/v1/colors", Some(&seller))
        .await
        .problem(403, "membership_inactive");
    assert!(all(&api.get("/v1/users/trash", o).await.expect(200), "data.id").contains(&member));
    let restored = api
        .post(&format!("/v1/users/{member}/restore"), json!(null), o)
        .await
        .expect(200);
    assert_eq!(all(&restored["roles"], "code"), ["seller"]);
    assert_eq!(
        all(
            &api.get(&format!("/v1/users/{member}/revisions"), o)
                .await
                .expect(200),
            "type"
        ),
        ["create", "delete", "create"]
    );
    api.post(&format!("/v1/users/{member}/restore"), json!(null), o)
        .await
        .problem(409, "conflict");
    api.get(&format!("/v1/users/{}/revisions", uuid_v7()), o)
        .await
        .problem(404, "not_found");
    api.signin(&seller.email, PASSWORD).await;
}

#[tokio::test]
async fn one_user_works_for_two_companies() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let b = api.signup("Loja B").await;
    let token = api.invite(&b, &a.email, "admin").await;
    assert_eq!(
        api.get(&format!("/v1/auth/invitations/{token}"), None)
            .await
            .expect(200)["hasAccount"],
        json!(true)
    );
    // An existing account accepts signed in as that user (or with its password)
    let accept = format!("/v1/auth/invitations/{token}/accept");
    api.post(&accept, json!({}), None)
        .await
        .problem(401, "invalid_credentials");
    let joined = api.post(&accept, json!({}), Some(&a)).await.expect(200);
    assert_eq!(s(&joined, "company.id"), b.company_id);
    assert_eq!(joined["roles"], json!(["admin"]));
    let mut tenants = all(&joined["companies"], "tenantId");
    tenants.sort();
    let mut expected = vec![a.company_id.clone(), b.company_id.clone()];
    expected.sort();
    assert_eq!(tenants, expected);
    let access = s(&joined, "accessToken");
    let switch = |tenant: &str| Body::Json(json!({"tenantId": tenant}));
    let switched = api
        .send(
            reqwest::Method::POST,
            "/v1/auth/switch-tenant",
            switch(&a.company_id),
            Some(&access),
            &[],
        )
        .await
        .expect(200);
    assert_eq!(s(&switched, "company.id"), a.company_id);
    api.send(
        reqwest::Method::POST,
        "/v1/auth/switch-tenant",
        switch(&cnpj()),
        Some(&access),
        &[],
    )
    .await
    .problem(403, "membership_inactive");
    let signin = api
        .post(
            "/v1/auth/signin",
            json!({"email": a.email, "password": PASSWORD, "tenantId": b.company_id}),
            None,
        )
        .await
        .expect(200);
    assert_eq!(s(&signin, "company.id"), b.company_id);
    // Without tenantId, the last one used
    let last = api
        .post(
            "/v1/auth/signin",
            json!({"email": a.email, "password": PASSWORD}),
            None,
        )
        .await
        .expect(200);
    assert_eq!(s(&last, "company.id"), b.company_id);
}

// Decimals travel as strings with the scale of their column (01 §5)
#[tokio::test]
async fn decimals_are_strings() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let seller = api.member(&owner, "seller").await;
    let member = api.member_id(&owner, &seller.email).await;
    let roles = json!([api.role_id(&owner, "seller").await]);
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "status": "active", "commissionPercent": "12.5"}),
        o,
    )
    .await
    .expect(200);
    assert_eq!(
        s(
            &api.get(&format!("/v1/users/{member}"), o).await.expect(200),
            "commissionPercent"
        ),
        "12.5000"
    );
    // A number is taken too
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "status": "active", "commissionPercent": 7}),
        o,
    )
    .await
    .expect(200);
    assert_eq!(
        s(
            &api.get(&format!("/v1/users/{member}"), o).await.expect(200),
            "commissionPercent"
        ),
        "7.0000"
    );
    api.put(
        &format!("/v1/users/{member}"),
        json!({"roleIds": roles, "commissionPercent": "101"}),
        o,
    )
    .await
    .invalid("commissionPercent");
    let list: Value = api.get("/v1/users", o).await.expect(200);
    assert_eq!(list.as_array().unwrap().len(), 2);
}
