//! The background jobs (02 §12), run as the API's role (row level security on): the e-mail
//! outbox with its retries, the cleanup of expired invitations, the expiry of the quotes of
//! every company, and the retention of an inactive company (two warnings, then the deletion of
//! everything but its users)

mod common;

use common::{TestApi, admin};
use sea_orm::{ConnectionTrait, Database, DatabaseConnection, DbBackend, Statement};
use serde_json::{Value, json};
use service::jobs::Jobs;
use service::mail::{self, Mailer};

const A: &str = "11222333000181";
const B: &str = "11444777000161";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

fn id(v: &Value) -> String {
    v["id"].as_str().unwrap().to_string()
}

async fn exec(db: &DatabaseConnection, sql: &str) {
    db.execute_raw(Statement::from_string(DbBackend::Postgres, sql)).await.unwrap();
}

async fn scalar<T: sea_orm::TryGetable>(db: &DatabaseConnection, sql: &str) -> T {
    db.query_one_raw(Statement::from_string(DbBackend::Postgres, sql)).await.unwrap().unwrap().try_get_by_index(0).unwrap()
}

async fn jobs(api: &TestApi) -> Jobs {
    let images = service::images::Images::new(service::images::Storage::memory(), 1, 1 << 20, std::time::Duration::from_secs(60));
    Jobs { db: Database::connect(&api.db.app_url).await.unwrap(), mailer: Mailer::mock(), images, accesses: Default::default(),
        inactive_days: 90, retention: true, web_url: "http://localhost:5174".into() }
}

#[tokio::test]
async fn the_outbox_sends_and_retries() {
    let api = TestApi::start().await;
    api.sign_up("Loja A", A, "maria@loja.com").await;
    let root = admin(&api.db.admin_url).await;
    exec(&root, "insert into email_outbox (id, to_email, template, payload, status, attempts, send_after, created_at) \
        values (gen_random_uuid(), 'x@loja.com', 'nope', '{}', 'pending', 4, now(), now())").await;
    let j = jobs(&api).await;
    assert_eq!(mail::send_pending(&j.db, &j.mailer).await.unwrap(), 2);
    let sent = j.mailer.sent();
    assert_eq!(sent.len(), 1);
    assert_eq!(sent[0].to, "maria@loja.com");
    assert_eq!(sent[0].subject, "Bem-vindo à Loja A");
    assert!(sent[0].text.starts_with("Olá, Maria,\n\nA empresa Loja A foi criada"), "{}", sent[0].text);
    assert_eq!(scalar::<String>(&root, "select status from email_outbox where to_email = 'maria@loja.com'").await, "sent");
    // The fifth failure gives up
    assert_eq!(scalar::<String>(&root, "select status || ' ' || attempts || ' ' || last_error from email_outbox where template = 'nope'").await,
        "failed 5 unknown e-mail template nope");
    assert_eq!(mail::send_pending(&j.db, &j.mailer).await.unwrap(), 0);
}

#[tokio::test]
async fn cleanup_and_the_expiry_of_the_quotes_of_every_company() {
    let api = TestApi::start().await;
    let root = admin(&api.db.admin_url).await;
    let j = jobs(&api).await;
    let mut quotes = Vec::new();
    for (cnpj, email) in [(A, "maria@loja.com"), (B, "ana@loja.com")] {
        let owner = token(&api.sign_up("Loja", cnpj, email).await);
        let t = Some(owner.as_str());
        let store = api.get("/v1/warehouses", t).await.expect(200)[0]["storeId"].clone();
        let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
        let p = id(&api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "salePrice": 10 }), t).await.expect(201));
        let sale = id(&api.post("/v1/sales-orders", json!({ "storeId": store, "items": [{ "productId": p, "quantity": 1 }] }), t).await.expect(201));
        api.post(&format!("/v1/sales-orders/{sale}/quote"), json!({}), t).await.expect(200);
        quotes.push((owner, sale));
    }
    exec(&root, "update sales_order set valid_until = current_date - 2").await;
    assert_eq!(service::sales::expire_quotes(&j.db).await.unwrap(), Some(2));
    for (owner, sale) in &quotes {
        assert_eq!(api.get(&format!("/v1/sales-orders/{sale}"), Some(owner)).await.expect(200)["status"], "expired");
    }

    let t = Some(quotes[0].0.as_str());
    let role = id(&api.get("/v1/roles", t).await.expect(200)[0]);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [role] }), t).await.expect(201);
    exec(&root, "update invitation set expires_at = now() - interval '1 day'").await;
    assert!(service::jobs::cleanup(&j.db).await.unwrap());
    assert_eq!(scalar::<String>(&root, "select status from invitation").await, "expired");
    exec(&root, "update invitation set expires_at = now() - interval '8 days'").await;
    service::jobs::cleanup(&j.db).await.unwrap();
    assert_eq!(scalar::<i64>(&root, "select count(*) from invitation").await, 0);
}

#[tokio::test]
async fn an_inactive_company_is_warned_twice_then_deleted() {
    let api = TestApi::start().await;
    let root = admin(&api.db.admin_url).await;
    let j = jobs(&api).await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    api.sign_up("Loja B", B, "ana@loja.com").await;
    let t = Some(owner.as_str());
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "salePrice": 10 }), t).await.expect(201);
    exec(&root, &format!("update company set last_access_at = now() - interval '80 days' where id = '{A}'")).await;
    let now = service::clock::now();
    let day = chrono::Duration::days(1);

    // Day 80: the first warning; nothing again for 7 days
    assert_eq!(j.retain(now).await.unwrap(), Some((1, 0)));
    let warning = scalar::<Value>(&root, "select payload from email_outbox where template = 'company_inactive'").await;
    assert_eq!(warning["company"], "Loja A");
    assert_eq!(warning["days"], "14");
    assert_eq!(warning["inactiveDays"], "80");
    assert_eq!(j.retain(now + day).await.unwrap(), Some((0, 0)));
    // Day 87: the second; day 94: the deletion
    assert_eq!(j.retain(now + day * 7).await.unwrap(), Some((1, 0)));
    assert_eq!(j.retain(now + day * 13).await.unwrap(), Some((0, 0)));
    assert_eq!(j.retain(now + day * 14).await.unwrap(), Some((0, 1)));
    assert_eq!(scalar::<i64>(&root, &format!("select count(*) from company where id = '{A}'")).await, 0);
    assert_eq!(scalar::<i64>(&root, &format!("select count(*) from product where tenant_id = '{A}'")).await, 0);
    assert_eq!(scalar::<i64>(&root, &format!("select count(*) from membership where tenant_id = '{A}'")).await, 0);
    assert_eq!(scalar::<i64>(&root, "select count(*) from custom_user where email = 'maria@loja.com'").await, 1);
    assert_eq!(scalar::<i32>(&root, &format!("select users_left from company_deletion where company_id = '{A}'")).await, 1);
    // The other company stays
    assert_eq!(scalar::<i64>(&root, &format!("select count(*) from product where tenant_id = '{B}'")).await, 0);
    assert_eq!(scalar::<i64>(&root, &format!("select count(*) from company where id = '{B}'")).await, 1);
    assert!(scalar::<i64>(&root, &format!("select count(*) from unit where tenant_id = '{B}'")).await > 0);
}
