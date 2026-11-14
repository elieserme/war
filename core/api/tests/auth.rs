//! The flows of auth (docs/02-api.md §5.4): signup with the seed of the company, signin and
//! lockout, refresh with the reuse detection, switch-tenant, signout, the profile, the
//! sessions, the passwords and the invitations.

mod common;

use common::TestApi;
use sea_orm::{ConnectionTrait, Database, DbBackend, Statement};
use serde_json::json;

const A: &str = "11222333000181";
const B: &str = "11444777000161";

/// The count of a query, as the role of the API: every query of a company names its
/// tenant_id (there is no row level security)
async fn count(url: &str, sql: &str) -> i64 {
    let db = Database::connect(url).await.unwrap();
    let row = db.query_one_raw(Statement::from_string(DbBackend::Postgres, sql)).await.unwrap().unwrap();
    row.try_get_by_index::<i64>(0).unwrap()
}

#[tokio::test]
async fn signup_seeds_the_company_and_signs_the_owner_in() {
    let api = TestApi::start().await;
    let auth = api.sign_up("Loja A", "11.222.333/0001-81", "Maria@Loja.com").await;
    assert_eq!(auth["user"]["email"], "maria@loja.com");
    assert_eq!(auth["company"]["id"], A);
    assert_eq!(auth["roles"], json!(["owner"]));
    assert_eq!(auth["permissions"], json!(["*"]));
    assert_eq!(auth["companies"][0]["tenantId"], A);
    assert!(auth["accessTokenExpiresAt"].as_str().unwrap().ends_with('Z'));
    let me = api.get("/v1/auth/me", auth["accessToken"].as_str()).await.expect(200);
    assert_eq!(me["company"]["tradeName"], "Loja A");
    assert_eq!(me["stores"], json!([]));

    // The seed is in the company, and only there
    let app = &api.db.app_url;
    assert_eq!(count(app, "select count(*) from role where tenant_id = '11222333000181'").await, 7);
    assert_eq!(count(app, "select count(*) from unit where tenant_id = '11222333000181'").await, 11);
    assert_eq!(count(app, "select count(*) from payment_method where tenant_id = '11222333000181'").await, 7);
    assert_eq!(count(app, "select count(*) from financial_category where tenant_id = '11222333000181'").await, 19);
    assert_eq!(count(app, "select count(*) from document_sequence where tenant_id = '11222333000181'").await, 8);
    assert_eq!(count(app, "select count(*) from warehouse where tenant_id = '11222333000181'").await, 1);
    assert_eq!(count(app, "select count(*) from audit_record where tenant_id = '11222333000181' and entity_type = 'Membership'").await, 1);
    assert_eq!(count(app, "select count(*) from role where tenant_id = ''").await, 0);
    assert_eq!(count(app, "select count(*) from role where tenant_id = '11444777000161'").await, 0);
    assert_eq!(count(app, "select count(*) from email_outbox where template = 'welcome'").await, 1);
    assert_eq!(count(app, "select count(*) from permission").await, 155);

    // The same company or e-mail again
    let again = api.post("/v1/auth/signup", json!({
        "user": { "name": "Ana", "email": "ana@x.com", "password": "senha-forte-1", "acceptTerms": true },
        "company": { "cnpj": A, "legalName": "X", "tradeName": "X" },
    }), None).await.expect(409);
    assert_eq!(again["code"], "company_already_registered");
    let again = api.post("/v1/auth/signup", json!({
        "user": { "name": "Ana", "email": "maria@loja.com", "password": "senha-forte-1", "acceptTerms": true },
        "company": { "cnpj": B, "legalName": "X", "tradeName": "X" },
    }), None).await.expect(409);
    assert_eq!(again["code"], "email_already_registered");
}

#[tokio::test]
async fn signup_validates_its_body() {
    let api = TestApi::start().await;
    let invalid = api.post("/v1/auth/signup", json!({
        "user": { "name": " ", "email": "nope", "password": "abc", "phone": "1".repeat(31) },
        "company": { "cnpj": "11222333000182", "legalName": "L", "tradeName": "T", "taxRegime": "x", "address": { "state": "SPX" } },
    }), None).await.expect(422);
    let errors = &invalid["errors"];
    assert_eq!(errors["user.name"], json!(["não deve estar em branco"]));
    assert_eq!(errors["user.email"], json!(["deve ser um endereço de e-mail bem formado"]));
    assert_eq!(errors["user.phone"], json!(["tamanho deve ser entre 0 e 30"]));
    assert_eq!(errors["company.address.state"], json!(["tamanho deve ser entre 0 e 2"]));
    let invalid = api.post("/v1/auth/signup", json!({
        "user": { "name": "M", "email": "m@x.com", "password": "abc" },
        "company": { "cnpj": "11222333000182", "legalName": "L", "tradeName": "T", "taxRegime": "x" },
    }), None).await.expect(422);
    let errors = &invalid["errors"];
    assert_eq!(errors["company.cnpj"], json!(["CNPJ inválido."]));
    assert_eq!(errors["company.taxRegime"], json!(["Regime tributário inválido."]));
    assert_eq!(errors["user.acceptTerms"], json!(["É preciso aceitar os termos de uso."]));
    assert_eq!(errors["user.password"].as_array().unwrap().len(), 2);

    let bad = api.post("/v1/auth/signup", json!({ "user": { "name": 5 } }), None).await.expect(400);
    assert_eq!(bad["detail"], "JSON inválido: o valor de 'user.name' deve ser um texto.");
    let missing = api.post("/v1/auth/signup", json!({}), None).await.expect(422);
    assert_eq!(missing["errors"]["user"], json!(["não deve ser nulo"]));
}

#[tokio::test]
async fn signin_locks_after_five_wrong_passwords() {
    let api = TestApi::start().await;
    api.sign_up("Loja A", A, "maria@loja.com").await;
    let ok = api.post("/v1/auth/signin", json!({ "email": "MARIA@loja.com", "password": "senha-forte-1" }), None).await.expect(200);
    assert_eq!(ok["company"]["id"], A);
    let unknown = api.post("/v1/auth/signin", json!({ "email": "ninguem@loja.com", "password": "x" }), None).await.expect(401);
    assert_eq!(unknown["code"], "invalid_credentials");
    for _ in 0..5 {
        api.post("/v1/auth/signin", json!({ "email": "maria@loja.com", "password": "errada-1" }), None).await.expect(401);
    }
    let locked = api.post("/v1/auth/signin", json!({ "email": "maria@loja.com", "password": "senha-forte-1" }), None).await.expect(401);
    assert_eq!(locked["code"], "account_locked");
}

#[tokio::test]
async fn refresh_rotates_and_a_reused_token_ends_the_session() {
    let api = TestApi::start().await;
    let first = api.sign_up("Loja A", A, "maria@loja.com").await;
    let old = first["refreshToken"].as_str().unwrap();
    let next = api.post("/v1/auth/refresh", json!({ "refreshToken": old }), None).await.expect(200);
    assert_ne!(next["refreshToken"], first["refreshToken"]);
    // The old one again: the whole family ends, the new one included
    let reused = api.post("/v1/auth/refresh", json!({ "refreshToken": old }), None).await.expect(401);
    assert_eq!(reused["code"], "token_invalid");
    api.post("/v1/auth/refresh", json!({ "refreshToken": next["refreshToken"] }), None).await.expect(401);
    api.post("/v1/auth/refresh", json!({ "refreshToken": "nope" }), None).await.expect(401);
}

#[tokio::test]
async fn sessions_switch_tenant_and_signout() {
    let api = TestApi::start().await;
    let a = api.sign_up("Loja A", A, "maria@loja.com").await;
    let token = a["accessToken"].as_str().unwrap();
    let sessions = api.get("/v1/auth/sessions", Some(token)).await.expect(200);
    assert_eq!(sessions.as_array().unwrap().len(), 1);
    assert_eq!(sessions[0]["current"], true);
    assert_eq!(sessions[0]["companyName"], "Loja A");

    // Not a member of another company
    let other = api.post("/v1/auth/switch-tenant", json!({ "tenantId": B }), Some(token)).await.expect(403);
    assert_eq!(other["code"], "membership_inactive");
    let switched = api.post("/v1/auth/switch-tenant", json!({ "tenantId": A }), Some(token)).await.expect(200);
    let token = switched["accessToken"].as_str().unwrap();
    // The session switched from ended
    api.post("/v1/auth/refresh", json!({ "refreshToken": a["refreshToken"] }), None).await.expect(401);

    let me = api.send(reqwest::Method::PUT, "/v1/auth/me", Some(json!({ "name": "Maria Silva", "phone": "11999" })), Some(token)).await.expect(200);
    assert_eq!(me["user"]["name"], "Maria Silva");
    assert_eq!(me["user"]["locale"], "pt-BR");

    let family = api.get("/v1/auth/sessions", Some(token)).await.expect(200)[0]["familyId"].as_str().unwrap().to_string();
    api.send(reqwest::Method::DELETE, &format!("/v1/auth/sessions/{}", uuid::Uuid::now_v7()), None, Some(token)).await.expect(404);
    api.send(reqwest::Method::POST, "/v1/auth/signout", None, Some(token)).await.expect(204);
    assert_eq!(api.get("/v1/auth/sessions", Some(token)).await.expect(200), json!([]));
    api.send(reqwest::Method::DELETE, &format!("/v1/auth/sessions/{family}"), None, Some(token)).await.expect(404);
    api.post("/v1/auth/refresh", json!({ "refreshToken": switched["refreshToken"] }), None).await.expect(401);
}

#[tokio::test]
async fn the_passwords() {
    let api = TestApi::start().await;
    let a = api.sign_up("Loja A", A, "maria@loja.com").await;
    let other = api.post("/v1/auth/signin", json!({ "email": "maria@loja.com", "password": "senha-forte-1" }), None).await.expect(200);
    let token = a["accessToken"].as_str().unwrap();
    let wrong = api.post("/v1/auth/change-password", json!({ "currentPassword": "x", "newPassword": "nova-senha-2" }), Some(token)).await.expect(422);
    assert_eq!(wrong["errors"]["currentPassword"], json!(["Senha atual incorreta."]));
    api.post("/v1/auth/change-password", json!({ "currentPassword": "senha-forte-1", "newPassword": "nova-senha-2" }), Some(token)).await.expect(204);
    // The other session ended, this one stays
    api.post("/v1/auth/refresh", json!({ "refreshToken": other["refreshToken"] }), None).await.expect(401);
    api.post("/v1/auth/signin", json!({ "email": "maria@loja.com", "password": "nova-senha-2" }), None).await.expect(200);

    api.post("/v1/auth/recover-password", json!({ "email": "ninguem@loja.com" }), None).await.expect(202);
    api.post("/v1/auth/recover-password", json!({ "email": "maria@loja.com" }), None).await.expect(202);
    let db = Database::connect(&api.db.admin_url).await.unwrap();
    let row = db.query_one_raw(Statement::from_string(DbBackend::Postgres,
        "select payload->>'link' from email_outbox where template = 'reset_password'")).await.unwrap().unwrap();
    let link: String = row.try_get_by_index(0).unwrap();
    let reset = link.split("token=").nth(1).unwrap();
    let invalid = api.post("/v1/auth/reset-password", json!({ "token": "nope", "newPassword": "outra-senha-3" }), None).await.expect(422);
    assert_eq!(invalid["errors"]["token"], json!(["Link inválido ou expirado."]));
    api.post("/v1/auth/reset-password", json!({ "token": reset, "newPassword": "outra-senha-3" }), None).await.expect(204);
    api.post("/v1/auth/reset-password", json!({ "token": reset, "newPassword": "outra-senha-4" }), None).await.expect(422);
    api.post("/v1/auth/refresh", json!({ "refreshToken": a["refreshToken"] }), None).await.expect(401);
    api.post("/v1/auth/signin", json!({ "email": "maria@loja.com", "password": "outra-senha-3" }), None).await.expect(200);
}

#[tokio::test]
async fn an_invitation_adds_a_new_user_to_the_company() {
    let api = TestApi::start().await;
    api.sign_up("Loja A", A, "maria@loja.com").await;
    // The management of invitations comes in phase 3; here the row is written directly
    let token = service::security::new_token();
    let db = Database::connect(&api.db.admin_url).await.unwrap();
    db.execute_unprepared(&format!(
        "insert into invitation (id, company_id, email, token_hash, role_ids, store_ids, status, expires_at, created_at)
         select gen_random_uuid(), '{A}', 'joao@loja.com', '{}', array[(select id from role where tenant_id = '{A}' and code = 'seller')], '{{}}', 'pending', now() + interval '1 day', now()",
        service::security::token_hash(&token)
    )).await.unwrap();
    let view = api.get(&format!("/v1/auth/invitations/{token}"), None).await.expect(200);
    assert_eq!(view["companyName"], "Loja A");
    assert_eq!(view["hasAccount"], false);
    api.get("/v1/auth/invitations/nope", None).await.expect(404);
    let missing = api.post(&format!("/v1/auth/invitations/{token}/accept"), json!({ "password": "senha-joao-1" }), None).await.expect(422);
    assert_eq!(missing["errors"]["name"], json!(["Informe o nome."]));
    let joined = api.post(&format!("/v1/auth/invitations/{token}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None).await.expect(200);
    assert_eq!(joined["roles"], json!(["seller"]));
    assert!(joined["permissions"].as_array().unwrap().len() > 3);
    api.get(&format!("/v1/auth/invitations/{token}"), None).await.expect(404);
}
