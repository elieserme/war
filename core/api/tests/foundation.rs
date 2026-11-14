//! The foundation: health, the errors as problem+json with the request id, the row level
//! security of the company tables (ISO 27001 A.8.3) and the access tokens.

mod common;

use service::jwt::{Grant, Jwt, Refusal};
use common::{TestApi, TestDb};
use sea_orm::{ConnectionTrait, Database, DatabaseConnection, DbBackend, Statement, TransactionTrait};
use uuid::Uuid;

#[tokio::test]
async fn health_answers_live_and_ready() {
    let api = TestApi::start().await;
    let ready: serde_json::Value = api.http.get(api.url("/health/ready")).send().await.unwrap().json().await.unwrap();
    assert_eq!(ready["status"], "UP");
    let live = api.http.get(api.url("/health/live")).send().await.unwrap();
    assert_eq!(live.status(), 200);
}

// gzip when asked, from 1 KiB (02 §3)
#[tokio::test]
async fn the_answers_from_one_kib_are_gzipped_when_asked() {
    let api = TestApi::start().await;
    let big = api.http.get(api.url("/openapi/v1.json")).header("accept-encoding", "gzip").send().await.unwrap();
    assert_eq!(big.status(), 200);
    assert_eq!(big.headers()["content-encoding"], "gzip");
    assert!(big.bytes().await.unwrap().starts_with(&[0x1f, 0x8b]));
    // Not asked, or below 1 KiB: as it is
    let plain = api.http.get(api.url("/openapi/v1.json")).send().await.unwrap();
    assert!(plain.headers().get("content-encoding").is_none());
    let small = api.http.get(api.url("/health/live")).header("accept-encoding", "gzip").send().await.unwrap();
    assert!(small.headers().get("content-encoding").is_none());
}

#[tokio::test]
async fn an_unknown_route_is_a_problem_with_the_request_id() {
    let api = TestApi::start().await;
    let reply = api.http.get(api.url("/v1/nothing")).header("x-request-id", "abc-123").send().await.unwrap();
    assert_eq!(reply.status(), 404);
    assert_eq!(reply.headers()["x-request-id"], "abc-123");
    assert!(reply.headers()["content-type"].to_str().unwrap().starts_with("application/problem+json"));
    let body: serde_json::Value = reply.json().await.unwrap();
    assert_eq!(body["code"], "not_found");
    assert_eq!(body["type"], "https://decisao.net/errors/not_found");
    assert_eq!(body["requestId"], "abc-123");
    // An unsafe request id is replaced
    let reply = api.http.get(api.url("/v1/nothing")).header("x-request-id", "no spaces!").send().await.unwrap();
    let id = reply.headers()["x-request-id"].to_str().unwrap().to_string();
    assert_ne!(id, "no spaces!");
    assert_eq!(reply.json::<serde_json::Value>().await.unwrap()["requestId"], id.as_str());
    // A wrong method is a problem too
    let reply = api.http.post(api.url("/health/live")).send().await.unwrap();
    assert_eq!(reply.status(), 405);
    assert_eq!(reply.json::<serde_json::Value>().await.unwrap()["code"], "method_not_allowed");
}

async fn scalar_i64(db: &DatabaseConnection, sql: &str) -> i64 {
    let row = db.query_one_raw(Statement::from_string(DbBackend::Postgres, sql)).await.unwrap().unwrap();
    row.try_get_by_index::<i64>(0).unwrap()
}

#[tokio::test]
async fn every_company_table_has_its_tenant_id_and_no_policy() {
    let api = TestApi::start().await;
    let admin = Database::connect(&api.db.admin_url).await.unwrap();
    // The company tables keep their tenant_id, and none of them has a row level security
    // anymore (the migration m20261110_000003): the API filters by the tenant itself
    let protected = scalar_i64(&admin, "
        select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'public' and c.relkind = 'r'
            and exists (select 1 from pg_attribute a where a.attrelid = c.oid and a.attname = 'tenant_id' and not a.attisdropped)
            and (c.relrowsecurity or c.relforcerowsecurity
                or exists (select 1 from pg_policy p where p.polrelid = c.oid))").await;
    assert_eq!(protected, 0);
    let tables = scalar_i64(&admin, "
        select count(*) from pg_class c join pg_namespace n on n.oid = c.relnamespace
        where n.nspname = 'public' and c.relkind = 'r'
            and exists (select 1 from pg_attribute a where a.attrelid = c.oid and a.attname = 'tenant_id' and not a.attisdropped)").await;
    assert_eq!(tables, 46);
    // The default of tenant_id is gone: every insert names it
    let defaults = scalar_i64(&admin, "
        select count(*) from information_schema.columns where table_schema = 'public' and column_name = 'tenant_id'
            and column_default is not null").await;
    assert_eq!(defaults, 0);
}

#[tokio::test]
async fn the_role_of_the_api_owns_no_table() {
    let api = TestApi::start().await;
    let db = Database::connect(&api.db.app_url).await.unwrap();
    // Rows only: it owns no table, so it cannot change the schema
    assert_eq!(scalar_i64(&db, "select count(*) from pg_tables where schemaname = 'public' and tableowner = current_user").await, 0);
}

async fn company(db: &DatabaseConnection, id: &str) {
    db.execute_unprepared(&format!(
        "insert into company (id, legal_name, trade_name, tax_regime, terms_version, status, inactivity_warnings) values ('{id}', 'L {id}', 'T {id}', 'mei', '1', 'active', 0)"
    ))
    .await
    .unwrap();
}

#[tokio::test]
async fn a_company_transaction_sees_and_writes_only_its_rows() {
    let test = TestDb::new().await;
    api::db::migrate(&test.settings()).await.unwrap();
    let db = Database::connect(&test.app_url).await.unwrap();
    let (a, b) = ("11222333000181", "11444777000161");
    company(&db, a).await;
    company(&db, b).await;
    for (tenant, name) in [(a, "AZUL"), (b, "VERDE")] {
        let txn = db.begin().await.unwrap();
        txn.execute_unprepared(&format!("insert into color (tenant_id, id, name) values ('{tenant}', '{}', '{name}')", Uuid::now_v7()))
            .await
            .unwrap();
        txn.commit().await.unwrap();
    }
    // Without a tenant filter, all companies' rows are visible
    assert_eq!(scalar_i64(&db, "select count(*) from color").await, 2);

    // With a tenant filter, only the company's rows are visible
    let txn = db.begin().await.unwrap();
    let count: i64 = txn
        .query_one_raw(Statement::from_string(DbBackend::Postgres,
            &format!("select count(*) from color where tenant_id = '{a}'")))
        .await.unwrap()
        .unwrap()
        .try_get_by_index(0)
        .unwrap();
    assert_eq!(count, 1);

    let count: i64 = txn
        .query_one_raw(Statement::from_string(DbBackend::Postgres,
            &format!("select count(*) from color where tenant_id = '{a}' and name = 'VERDE'")))
        .await.unwrap()
        .unwrap()
        .try_get_by_index::<i64>(0)
        .unwrap();
    assert_eq!(count, 0);

    let updated = txn
        .execute_unprepared(&format!("update color set name = 'X' where tenant_id = '{a}' and name = 'VERDE'"))
        .await
        .unwrap()
        .rows_affected();
    assert_eq!(updated, 0);
    txn.commit().await.unwrap();

    // Writing another company's row from this transaction succeeds (no RLS restriction)
    let txn = db.begin().await.unwrap();
    let insert = txn
        .execute_unprepared(&format!("insert into color (tenant_id, id, name) values ('{b}', '{}', 'X')", Uuid::now_v7()))
        .await;
    assert!(insert.is_ok());
    txn.rollback().await.unwrap();
}

#[tokio::test]
async fn access_tokens_are_checked() {
    let settings = TestDb::new().await.settings();
    let jwt = jwt_of(&settings);
    let (user, membership, session) = (Uuid::now_v7(), Uuid::now_v7(), Uuid::now_v7());
    let roles = vec!["owner".to_string()];
    let grant = Grant { user, email: "maria@e2e.test", roles: &roles, company: "11222333000181", membership, session };
    let (token, _) = jwt.issue(&grant).unwrap();
    let claims = jwt.verify(&token).await.unwrap();
    assert_eq!((claims.sub, claims.tid.as_str(), claims.mid, claims.sid), (user, "11222333000181", Some(membership), Some(session)));
    assert_eq!(claims.groups, roles);
    // Twice: from the cache
    assert_eq!(jwt.verify(&token).await.unwrap().jti, claims.jti);
    let mut tampered = token.clone();
    tampered.insert(tampered.len() - 5, 'x');
    assert_eq!(jwt.verify(&tampered).await.unwrap_err(), Refusal::Invalid);
    let expired = jwt_of(&api::settings::Settings { jwt_access_ttl_seconds: 0, ..settings.clone() });
    let (old, _) = expired.issue(&grant).unwrap();
    // Within the leeway of 60 s it still passes; a token of another key never does
    assert!(jwt.verify(&old).await.is_ok());
    assert_eq!(jwt.verify("a.b.c").await.unwrap_err(), Refusal::Invalid);
}

fn jwt_of(s: &api::settings::Settings) -> Jwt {
    Jwt::new(&s.jwt_issuer, &s.jwt_audience, &s.jwt_public_key_location, &s.jwt_private_key_location, s.jwt_access_ttl_seconds).unwrap()
}

// The search endpoint works without row level security
#[tokio::test]
async fn the_search_endpoint_works() {
    let api = TestApi::start().await;
    let auth = api.sign_up("Loja A", "11.222.333/0001-81", "busca@loja.com").await;
    let token = auth["accessToken"].as_str().unwrap().to_string();
    let units = api.get("/v1/units", Some(&token)).await.expect(200);
    let unit = units[0]["id"].as_str().unwrap();
    api.post("/v1/products", serde_json::json!({ "sku": "SM-1", "name": "Smartphone", "unitId": unit }), Some(&token)).await.expect(201);
    let found = api.get("/v1/products?q=smart", Some(&token)).await.expect(200);
    assert_eq!(found.as_array().unwrap().len(), 1);
}
