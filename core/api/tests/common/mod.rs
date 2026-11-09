//! The database and the keys of a test: a fresh database of the PostgreSQL of
//! `TEST_DATABASE_ADMIN_URL` (a superuser; default the compose database of core/), owned by
//! `decisao_core_owner`, which migrates it at the start of the API, and the API on
//! `decisao_core_tester`, granted the rows only: neither is a superuser, so the row level
//! security holds for both.
#![allow(dead_code)]

use std::path::PathBuf;
use std::sync::OnceLock;
use std::sync::atomic::{AtomicU32, Ordering};

use api::settings::Settings;
use rsa::pkcs8::{EncodePrivateKey, EncodePublicKey, LineEnding};
use sea_orm::{ConnectionTrait, Database, DatabaseConnection};
use serde_json::{Value, json};

static NEXT: AtomicU32 = AtomicU32::new(0);
static KEYS: OnceLock<PathBuf> = OnceLock::new();

pub const OWNER: &str = "decisao_core_owner";
pub const APP: &str = "decisao_core_tester";

pub struct TestDb {
    pub admin_url: String,
    pub owner_url: String,
    pub app_url: String,
}

fn admin_base() -> String {
    std::env::var("TEST_DATABASE_ADMIN_URL").unwrap_or_else(|_| "postgres://postgres:postgres@localhost:5435/postgres".into())
}

fn with(base: &str, user: &str, password: &str, database: &str) -> String {
    let mut url = url::Url::parse(base).expect("admin url");
    url.set_username(user).unwrap();
    url.set_password(Some(password)).unwrap();
    url.set_path(database);
    url.to_string()
}

/// The RSA keys of the tests, made once per run
fn keys() -> &'static PathBuf {
    KEYS.get_or_init(|| {
        let dir = std::env::temp_dir().join(format!("decisao-core-test-{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let key = rsa::RsaPrivateKey::new(&mut rsa::rand_core::OsRng, 2048).unwrap();
        std::fs::write(dir.join("jwt-private.pem"), key.to_pkcs8_pem(LineEnding::LF).unwrap().as_bytes()).unwrap();
        std::fs::write(dir.join("jwt-public.pem"), key.to_public_key().to_public_key_pem(LineEnding::LF).unwrap()).unwrap();
        dir
    })
}

pub async fn admin(url: &str) -> DatabaseConnection {
    Database::connect(url).await.expect("admin connection")
}

/// Drops the databases of test runs whose process is gone (once per run), so they do not
/// pile up in the PostgreSQL of the tests
async fn drop_stale(root: &DatabaseConnection) {
    static DONE: AtomicU32 = AtomicU32::new(0);
    if DONE.fetch_add(1, Ordering::Relaxed) > 0 {
        return;
    }
    let Ok(rows) = root.query_all_raw(sea_orm::Statement::from_string(sea_orm::DbBackend::Postgres,
        "select datname from pg_database where datname like 'decisao\\_core\\_test\\_%'")).await else { return };
    for row in rows {
        let Ok(name) = row.try_get_by_index::<String>(0) else { continue };
        let Some(pid) = name.trim_start_matches("decisao_core_test_").split('_').next() else { continue };
        if std::path::Path::new(&format!("/proc/{pid}")).exists() {
            continue;
        }
        let _ = root.execute_unprepared(&format!("drop database if exists {name} with (force)")).await;
    }
}

impl TestDb {
    pub async fn new() -> TestDb {
        let base = admin_base();
        let name = format!("decisao_core_test_{}_{}", std::process::id(), NEXT.fetch_add(1, Ordering::Relaxed));
        let root = admin(&base).await;
        for role in [OWNER, APP] {
            // Concurrent tests may create it at the same time: the second one fails harmlessly
            let _ = root
                .execute_unprepared(&format!(
                    "do $$ begin if not exists (select 1 from pg_roles where rolname = '{role}') then create role {role} login password 'decisao'; end if; end $$"
                ))
                .await;
        }
        drop_stale(&root).await;
        root.execute_unprepared(&format!("drop database if exists {name} with (force)")).await.unwrap();
        root.execute_unprepared(&format!("create database {name} owner {OWNER}")).await.unwrap();
        root.close().await.ok();
        let admin_url = with(&base, url::Url::parse(&base).unwrap().username(), url::Url::parse(&base).unwrap().password().unwrap_or(""), &name);
        let db = admin(&admin_url).await;
        db.execute_unprepared("create extension if not exists unaccent with schema public; create extension if not exists pg_trgm with schema public")
            .await
            .unwrap();
        db.close().await.ok();
        TestDb { owner_url: with(&base, OWNER, "decisao", &name), app_url: with(&base, APP, "decisao", &name), admin_url }
    }

    pub fn settings(&self) -> Settings {
        let keys = keys();
        Settings {
            database_url: self.app_url.clone(),
            database_migration_url: self.owner_url.clone(),
            database_admin_url: self.admin_url.clone(),
            database_max_connections: 5,
            database_acquisition_timeout: std::time::Duration::from_secs(5),
            migrate_at_start: true,
            web_url: "http://localhost:5174".into(),
            admin_url: "http://localhost:5173".into(),
            cors_enabled: false,
            max_body_bytes: 11_534_336,
            jwt_issuer: "https://decisao.net/issuer".into(),
            jwt_audience: "decisao-clients".into(),
            jwt_private_key_location: keys.join("jwt-private.pem").display().to_string(),
            jwt_public_key_location: keys.join("jwt-public.pem").display().to_string(),
            jwt_access_ttl_seconds: 900,
            refresh_token_ttl_days: 30,
            invite_ttl_hours: 72,
            password_reset_ttl_minutes: 30,
            password_hash_max_concurrent: 4,
            storage_backend: "memory".into(),
            s3_bucket: "erp-files".into(),
            s3_public_base_url: String::new(),
            s3_endpoint: "http://localhost:9000".into(),
            s3_region: "us-east-1".into(),
            s3_access_key_id: String::new(),
            s3_secret_access_key: String::new(),
            s3_force_path_style: true,
            s3_presign_ttl_seconds: 3600,
            max_upload_bytes: 10_485_760,
            image_max_concurrent: 2,
            report_max_rows: 20_000,
            report_timeout_seconds: 60,
            report_max_concurrent: 2,
            tenant_write_max_concurrent: 4,
            external_lookups_enabled: false,
            brasilapi_url: String::new(),
            viacep_url: String::new(),
            ibge_url: String::new(),
            mail_from: "decisao.net <nao-responda@decisao.net>".into(),
            smtp_host: "localhost".into(),
            smtp_port: 1025,
            smtp_username: String::new(),
            smtp_password: String::new(),
            smtp_tls: false,
            mail_mock: true,
            tenant_inactive_days: 90,
            tenant_retention_enabled: false,
            port: 0,
            log_level: "warn".into(),
        }
    }
}

/// An API of its own on a fresh database, on a free port of the loopback
pub struct TestApi {
    pub db: TestDb,
    pub base: String,
    pub http: reqwest::Client,
}

impl TestApi {
    pub async fn start() -> TestApi {
        TestApi::start_with(|_| {}).await
    }

    /// An API with settings of its own
    pub async fn start_with(change: impl FnOnce(&mut Settings)) -> TestApi {
        let db = TestDb::new().await;
        let mut settings = db.settings();
        change(&mut settings);
        let app = api::build(settings).await.expect("api");
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let base = format!("http://{}", listener.local_addr().unwrap());
        tokio::spawn(async move { axum::serve(listener, app.into_make_service_with_connect_info::<std::net::SocketAddr>()).await.unwrap() });
        TestApi { db, base, http: reqwest::Client::new() }
    }

    pub fn url(&self, path: &str) -> String {
        format!("{}{path}", self.base)
    }

    pub async fn send(&self, method: reqwest::Method, path: &str, body: Option<Value>, token: Option<&str>) -> Reply {
        let mut request = self.http.request(method, self.url(path));
        if let Some(body) = body {
            request = request.json(&body);
        }
        if let Some(token) = token {
            request = request.bearer_auth(token);
        }
        let reply = request.send().await.unwrap();
        let status = reply.status().as_u16();
        let headers = reply.headers().clone();
        let text = reply.text().await.unwrap();
        Reply { status, headers, body: serde_json::from_str(&text).unwrap_or(Value::Null) }
    }

    pub async fn post(&self, path: &str, body: Value, token: Option<&str>) -> Reply {
        self.send(reqwest::Method::POST, path, Some(body), token).await
    }

    pub async fn put(&self, path: &str, body: Value, token: Option<&str>) -> Reply {
        self.send(reqwest::Method::PUT, path, Some(body), token).await
    }

    pub async fn delete(&self, path: &str, token: Option<&str>) -> Reply {
        self.send(reqwest::Method::DELETE, path, None, token).await
    }

    /// The link of the last e-mail of the template to the address, from the outbox
    pub async fn mailed_token(&self, template: &str, to: &str) -> String {
        let db = Database::connect(&self.db.admin_url).await.unwrap();
        let row = db
            .query_one_raw(sea_orm::Statement::from_sql_and_values(sea_orm::DbBackend::Postgres,
                "select payload->>'link' from email_outbox where template = $1 and to_email = $2 order by created_at desc, id desc limit 1",
                [template.into(), to.into()]))
            .await
            .unwrap()
            .expect("an e-mail");
        let link: String = row.try_get_by_index(0).unwrap();
        link.split("token=").nth(1).unwrap().to_string()
    }

    /// A multipart form: the file in `file`, and the other fields
    pub async fn upload(&self, method: reqwest::Method, path: &str, file: Vec<u8>, fields: &[(&str, &str)], token: Option<&str>) -> Reply {
        let mut form = reqwest::multipart::Form::new().part("file", reqwest::multipart::Part::bytes(file).file_name("image"));
        for (k, v) in fields {
            form = form.text(k.to_string(), v.to_string());
        }
        let mut request = self.http.request(method, self.url(path)).multipart(form);
        if let Some(token) = token {
            request = request.bearer_auth(token);
        }
        let reply = request.send().await.unwrap();
        let status = reply.status().as_u16();
        let headers = reply.headers().clone();
        let text = reply.text().await.unwrap();
        Reply { status, headers, body: serde_json::from_str(&text).unwrap_or(Value::Null) }
    }

    pub async fn get(&self, path: &str, token: Option<&str>) -> Reply {
        self.send(reqwest::Method::GET, path, None, token).await
    }

    /// A new company with its owner; answers the AuthResponse
    pub async fn sign_up(&self, trade_name: &str, cnpj: &str, email: &str) -> Value {
        self.post("/v1/auth/signup", json!({
            "user": { "name": "Maria", "email": email, "password": "senha-forte-1", "acceptTerms": true },
            "company": { "cnpj": cnpj, "legalName": format!("{trade_name} Ltda"), "tradeName": trade_name },
        }), None).await.expect(201)
    }
}

pub struct Reply {
    pub status: u16,
    pub headers: reqwest::header::HeaderMap,
    pub body: Value,
}

impl Reply {
    pub fn header(&self, name: &str) -> String {
        self.headers.get(name).map(|v| v.to_str().unwrap().to_string()).unwrap_or_default()
    }

    #[track_caller]
    pub fn expect(self, status: u16) -> Value {
        assert_eq!(self.status, status, "body: {}", self.body);
        self.body
    }
}
