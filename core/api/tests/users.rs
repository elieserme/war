//! The users of the company (04 §2): the roles on the generic CRUD (filters, sort, pages,
//! PUT, the trash, the history and the restore), the permissions, the invitations and the
//! members, with the rules of the owner.

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";
const B: &str = "11444777000161";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn roles_on_the_generic_crud() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());

    let list = api.get("/v1/roles?sort=-code&size=3", t).await;
    assert_eq!(list.status, 200);
    assert_eq!(list.header("x-total-count"), "7");
    assert!(list.header("link").contains("page=2&size=3>; rel=\"last\""), "{}", list.header("link"));
    assert!(list.header("link").contains("rel=\"next\""));
    assert_eq!(list.body[0]["code"], "technician");
    assert_eq!(api.get("/v1/roles/count", t).await.expect(200), json!(7));
    assert_eq!(api.get("/v1/roles?isSystem=true&code:startswith=FIN", t).await.expect(200)[0]["code"], "finance");
    assert_eq!(api.get("/v1/roles?q=técnico", t).await.expect(200).as_array().unwrap().len(), 1);
    assert_eq!(api.get("/v1/roles?nope=1", t).await.expect(400)["detail"], "Filtro inválido: 'nope'.");
    api.get("/v1/roles?isSystem:gt=true", t).await.expect(400);
    api.get("/v1/roles?sort=nope", t).await.expect(400);
    api.get("/v1/roles?page=-1", t).await.expect(400);
    api.get("/v1/roles/abc", t).await.expect(400);

    // Create, with the rules of the hook
    let bad = api.post("/v1/roles", json!({ "code": "X", "name": "Caixa" }), t).await.expect(422);
    assert_eq!(bad["errors"]["code"].as_array().unwrap().len(), 1);
    let bad = api.post("/v1/roles", json!({ "code": "cashier", "name": "C", "permissionCodes": ["nope"] }), t).await.expect(422);
    assert_eq!(bad["errors"]["permissionCodes"], json!(["Permissões desconhecidas: nope"]));
    let made = api.post("/v1/roles", json!({ "code": "cashier", "name": "Caixa", "isSystem": true,
        "permissionCodes": ["sales.read", "colors.read", "sales.read"] }), t).await;
    assert_eq!(made.status, 201);
    let id = made.body["id"].as_str().unwrap().to_string();
    assert!(made.header("location").ends_with(&format!("/v1/roles/{id}")));
    assert_eq!(made.body["isSystem"], false);
    assert_eq!(made.body["permissionCodes"], json!(["colors.read", "sales.read"]));
    api.post("/v1/roles", json!({ "code": "cashier", "name": "Outro" }), t).await.expect(409);
    let v4 = api.post("/v1/roles", json!({ "id": "4b0c3c8e-0a0e-4c5e-9f4e-0d3d1c2b1a00", "code": "x1", "name": "X" }), t).await.expect(400);
    assert_eq!(v4["detail"], "JSON inválido: Invalid UUID version: expected version 7, got version 4");

    // PUT replaces (204) or creates with the id (201)
    api.put(&format!("/v1/roles/{id}"), json!({ "code": "cashier", "name": "Caixa da loja" }), t).await.expect(204);
    let fresh = uuid::Uuid::now_v7();
    let put = api.put(&format!("/v1/roles/{fresh}"), json!({ "code": "packer", "name": "Embalador" }), t).await;
    assert_eq!(put.status, 201);
    assert_eq!(put.body["id"], fresh.to_string());
    let owner = api.get("/v1/roles?code=owner", t).await.expect(200)[0]["id"].as_str().unwrap().to_string();
    assert_eq!(api.put(&format!("/v1/roles/{owner}"), json!({ "code": "owner", "name": "X" }), t).await.expect(409)["code"], "conflict");
    assert_eq!(api.delete(&format!("/v1/roles/{owner}"), t).await.expect(409)["code"], "cannot_delete");

    // Another company does not see it
    let b = token(&api.sign_up("Loja B", B, "joao@loja.com").await);
    api.get(&format!("/v1/roles/{id}"), Some(&b)).await.expect(404);
    api.delete(&format!("/v1/roles/{id}"), Some(&b)).await.expect(404);
    assert_eq!(api.get("/v1/roles?code=cashier", Some(&b)).await.expect(200), json!([]));

    // Delete, trash, restore and the history
    api.delete(&format!("/v1/roles/{id}"), t).await.expect(204);
    api.get(&format!("/v1/roles/{id}"), t).await.expect(404);
    let trash = api.get("/v1/roles/trash", t).await;
    assert_eq!(trash.header("x-total-count"), "1");
    assert_eq!(trash.body[0]["type"], "delete");
    assert_eq!(trash.body[0]["data"]["name"], "Caixa da loja");
    let restored = api.post(&format!("/v1/roles/{id}/restore"), json!({}), t).await.expect(200);
    assert_eq!(restored["code"], "cashier");
    assert_eq!(api.post(&format!("/v1/roles/{id}/restore"), json!({}), t).await.status, 409);
    let history = api.get(&format!("/v1/roles/{id}/revisions"), t).await.expect(200);
    let types: Vec<&str> = history.as_array().unwrap().iter().map(|r| r["type"].as_str().unwrap()).collect();
    assert_eq!(types, ["create", "update", "delete", "create"]);
    assert!(history[0]["timestamp"].as_str().unwrap().ends_with('Z'));
    assert_eq!(api.get(&format!("/v1/roles/{owner}/revisions"), t).await.expect(200), json!([]));
    api.get(&format!("/v1/roles/{}/revisions", uuid::Uuid::now_v7()), t).await.expect(404);

    let modules = api.get("/v1/permissions", t).await.expect(200);
    let total: usize = modules.as_array().unwrap().iter().map(|m| m["permissions"].as_array().unwrap().len()).sum();
    assert_eq!(total, 155);
}

#[tokio::test]
async fn invitations_and_members() {
    let api = TestApi::start().await;
    let maria = api.sign_up("Loja A", A, "maria@loja.com").await;
    let m = token(&maria);
    let t = Some(m.as_str());
    let roles = api.get("/v1/roles?size=50", t).await.expect(200);
    let role = |code: &str| roles.as_array().unwrap().iter().find(|r| r["code"] == code).unwrap()["id"].as_str().unwrap().to_string();

    let invalid = api.post("/v1/users/invitations", json!({ "email": "nope", "roleIds": [] }), t).await.expect(422);
    assert_eq!(invalid["errors"]["roleIds"], json!(["não deve estar vazio"]));
    let unknown = api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [uuid::Uuid::now_v7()] }), t).await.expect(422);
    assert_eq!(unknown["code"], "invalid_reference");
    let invited = api.post("/v1/users/invitations", json!({ "email": "Joao@Loja.com", "name": "João", "roleIds": [role("seller")] }), t).await.expect(201);
    assert_eq!(invited["status"], "pending");
    assert_eq!(invited["email"], "joao@loja.com");
    let dup = api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [role("seller")] }), t).await.expect(409);
    assert_eq!(dup["code"], "duplicate");
    let id = invited["id"].as_str().unwrap();
    api.post(&format!("/v1/users/invitations/{id}/resend"), json!({}), t).await.expect(200);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None).await.expect(200);
    let j = token(&joao);
    assert_eq!(api.get("/v1/users/invitations", t).await.expect(200)[0]["status"], "accepted");
    assert_eq!(api.delete(&format!("/v1/users/invitations/{id}"), t).await.expect(409)["code"], "conflict");

    // A seller may not manage the roles
    assert_eq!(api.get("/v1/roles", Some(&j)).await.expect(403)["detail"], "Permissão necessária: roles.read");

    let members = api.get("/v1/users", t).await;
    assert_eq!(members.header("x-total-count"), "2");
    let owner_member = members.body[0]["id"].as_str().unwrap().to_string();
    let member = members.body[1]["id"].as_str().unwrap().to_string();
    assert_eq!(members.body[1]["user"]["email"], "joao@loja.com");
    assert_eq!(members.body[1]["commissionPercent"], "0.0000");

    // The last active owner stays
    let last = api.put(&format!("/v1/users/{owner_member}"), json!({ "roleIds": [role("owner")], "status": "suspended" }), t).await.expect(409);
    assert_eq!(last["code"], "last_owner");
    api.delete(&format!("/v1/users/{owner_member}"), t).await.expect(409);
    let bad = api.put(&format!("/v1/users/{member}"), json!({ "status": "x", "commissionPercent": 101 }), t).await.expect(422);
    assert_eq!(bad["errors"]["roleIds"], json!(["não deve ser nulo"]));
    assert_eq!(bad["errors"]["commissionPercent"], json!(["deve ser menor que ou igual à 100"]));

    let updated = api.put(&format!("/v1/users/{member}"), json!({ "roleIds": [role("manager")], "jobTitle": "Gerente",
        "commissionPercent": "2.5" }), t).await.expect(200);
    assert_eq!(updated["roles"][0]["code"], "manager");
    assert_eq!(updated["commissionPercent"], "2.5000");
    // The access of the member changed at once
    api.get("/v1/roles", Some(&j)).await.expect(200);

    // Suspended: its sessions in the company end and its access is suspended
    api.put(&format!("/v1/users/{member}"), json!({ "roleIds": [role("manager")], "status": "suspended", "jobTitle": "Gerente" }), t).await.expect(200);
    api.post("/v1/auth/refresh", json!({ "refreshToken": joao["refreshToken"] }), None).await.expect(401);
    assert_eq!(api.get("/v1/roles", Some(&j)).await.expect(403)["code"], "membership_inactive");

    // Removed to the trash, then restored
    api.delete(&format!("/v1/users/{member}"), t).await.expect(204);
    assert_eq!(api.get("/v1/users", t).await.header("x-total-count"), "1");
    let trash = api.get("/v1/users/trash", t).await.expect(200);
    assert_eq!(trash[0]["data"]["jobTitle"], "Gerente");
    let restored = api.post(&format!("/v1/users/{member}/restore"), json!({}), t).await.expect(200);
    assert_eq!(restored["roles"][0]["code"], "manager");
    assert_eq!(api.post(&format!("/v1/users/{member}/restore"), json!({}), t).await.expect(409)["code"], "conflict");
    let history = api.get(&format!("/v1/users/{member}/revisions"), t).await.expect(200);
    assert_eq!(history.as_array().unwrap().len(), 5);
    api.get(&format!("/v1/users/{}", uuid::Uuid::now_v7()), t).await.expect(404);
}
