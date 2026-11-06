//! What the API tests share: one PostgreSQL for the test
//! binary, and per test the API on a free port, a client, unique companies and e-mails, and
//! the links the API e-mails (read from email_outbox, as the jobs are off).
//!
//! PostgreSQL comes from TEST_DATABASE_ADMIN_URL (a superuser URL; each run creates its own
//! database), or else from the embedded-postgres binaries in ~/.cache/embedded-postgres-go,
//! started for the run and stopped when the test process ends.
//!
//! With API_BIN set to the binary of another implementation of the contract (the Go API in
//! ../api), each test runs that binary on a free port with the same settings instead of the
//! Rust API, and the binary migrates the database itself. The tests that reach into the Rust
//! API (its jobs, its pool) skip themselves (external()). Both keep each company in its own
//! schema (t_<cnpj>), read with Api::in_company.

#![allow(dead_code)]

use std::collections::HashMap;
use std::net::TcpListener;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, OnceLock};

use axum::Json;
use axum::extract::Path as UrlPath;
use axum::http::StatusCode;
use axum::response::IntoResponse;
use axum::routing::get;
use decisao::core::settings::Settings;
use decisao::entities::global::email_outbox;
use decisao::state::AppState;
use reqwest::header::HeaderMap;
use reqwest::{Method, multipart};
use sea_orm::sea_query::{Expr, ExprTrait, Query};
use sea_orm::{
    ColumnTrait, ConnectOptions, ConnectionTrait, Database, DatabaseConnection,
    DatabaseTransaction, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder, Select,
    TransactionTrait,
};
use serde_json::{Value, json};

pub const PASSWORD: &str = "Senha@E2e2026";

struct Shared {
    /// The database of the run, as the API connects to it (not a superuser)
    app_url: String,
    /// A superuser of the same database
    admin_url: String,
    keys: PathBuf,
}

static SHARED: OnceLock<Shared> = OnceLock::new();

/// The binary of the API under test, when it is not this crate (API_BIN)
pub fn external() -> bool {
    api_bin().is_some()
}

fn api_bin() -> Option<String> {
    std::env::var("API_BIN").ok().filter(|b| !b.is_empty())
}

/// The process of an external API, stopped with its test
pub struct Process(std::process::Child);

impl Drop for Process {
    fn drop(&mut self) {
        self.0.kill().ok();
        self.0.wait().ok();
    }
}

/// PgBouncer in front of the PostgreSQL of the run, with docker/pgbouncer.ini (the one of
/// production): only its address, its user and the size of its pool change. One server
/// connection, so every client takes turns on it and a search_path left by another company
/// would show.
pub struct Bouncer {
    /// The database of the run through PgBouncer, as the API connects to it
    pub url: String,
    _process: Process,
}

/// PgBouncer for this test, or None without its binary (PGBOUNCER_BIN, or pgbouncer on the
/// PATH)
pub fn pgbouncer() -> Option<Bouncer> {
    let bin = std::env::var("PGBOUNCER_BIN")
        .ok()
        .filter(|b| !b.is_empty())
        .unwrap_or_else(|| "pgbouncer".into());
    Command::new(&bin).arg("--version").output().ok()?;
    let database = url::Url::parse(&shared().app_url).expect("a database URL");
    let port = free_port();
    let dir = std::env::temp_dir().join(format!("decisao-pgbouncer-{}-{port}", std::process::id()));
    std::fs::create_dir_all(&dir).expect("a directory");
    let userlist = dir.join("userlist.txt");
    std::fs::write(
        &userlist,
        format!(
            "\"{}\" \"{}\"\n",
            database.username(),
            database.password().unwrap_or_default()
        ),
    )
    .expect("the userlist");
    let mut replaced = 0;
    let config: String = include_str!("../../docker/pgbouncer.ini")
        .lines()
        .map(|line| {
            let key = line.split('=').next().unwrap_or_default().trim();
            let value = match key {
                "*" => format!(
                    "host={} port={}",
                    database.host_str().expect("a host"),
                    database.port().unwrap_or(5432)
                ),
                "listen_addr" => "127.0.0.1".into(),
                "listen_port" => port.to_string(),
                "auth_file" => userlist.display().to_string(),
                "default_pool_size" => "1".into(),
                _ => return format!("{line}\n"),
            };
            replaced += 1;
            format!("{key} = {value}\n")
        })
        .collect();
    assert_eq!(
        replaced, 5,
        "docker/pgbouncer.ini lost a setting the test replaces"
    );
    let file = dir.join("pgbouncer.ini");
    std::fs::write(&file, config).expect("the configuration");
    let mut command = Command::new(&bin);
    // PgBouncer refuses to run as root: then it runs as nobody, who must read the files
    let root = Command::new("id")
        .arg("-u")
        .output()
        .is_ok_and(|o| String::from_utf8_lossy(&o.stdout).trim() == "0");
    if root {
        use std::os::unix::fs::PermissionsExt;
        for path in [&dir, &userlist, &file] {
            let mode = if path == &dir { 0o755 } else { 0o644 };
            std::fs::set_permissions(path, std::fs::Permissions::from_mode(mode))
                .expect("the permissions");
        }
        command.args(["-u", "nobody"]);
    }
    let child = command
        .arg(&file)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(if std::env::var("API_LOG").is_ok() {
            Stdio::inherit()
        } else {
            Stdio::null()
        })
        .spawn()
        .unwrap_or_else(|e| panic!("{bin}: {e}"));
    let process = Process(child);
    let ready = (0..100).any(|_| {
        std::thread::sleep(std::time::Duration::from_millis(50));
        std::net::TcpStream::connect(("127.0.0.1", port)).is_ok()
    });
    assert!(ready, "{bin} did not listen on {port}");
    let mut url = database;
    url.set_host(Some("127.0.0.1")).expect("a host");
    url.set_port(Some(port)).expect("a port");
    Some(Bouncer {
        url: url.to_string(),
        _process: process,
    })
}

fn free_port() -> u16 {
    TcpListener::bind("127.0.0.1:0")
        .and_then(|l| l.local_addr())
        .map(|a| a.port())
        .expect("a free port")
}

fn run(command: &mut Command) {
    let output = command
        .output()
        .unwrap_or_else(|e| panic!("{command:?}: {e}"));
    assert!(
        output.status.success(),
        "{command:?}: {}{}",
        String::from_utf8_lossy(&output.stdout),
        String::from_utf8_lossy(&output.stderr)
    );
}

// The embedded binaries, extracted and started on a free port; a watcher stops them when
// this process ends
fn embedded(root: &Path) -> String {
    // The binaries of the machine (the CI runner is ARM64), as the workflow downloads them
    let arch = if std::env::consts::ARCH == "aarch64" {
        "arm64v8"
    } else {
        "amd64"
    };
    let archive = std::env::var("HOME")
        .map(PathBuf::from)
        .unwrap_or_default()
        .join(format!(
            ".cache/embedded-postgres-go/embedded-postgres-binaries-linux-{arch}-18.6.0.txz"
        ));
    assert!(
        archive.exists(),
        "No PostgreSQL for the tests: set TEST_DATABASE_ADMIN_URL or add {}",
        archive.display()
    );
    let pg = root.join("pg");
    std::fs::create_dir_all(&pg).expect("a directory");
    run(Command::new("tar")
        .arg("xJf")
        .arg(&archive)
        .arg("-C")
        .arg(&pg));
    let data = root.join("data");
    run(Command::new(pg.join("bin/initdb"))
        .args(["-D"])
        .arg(&data)
        .args(["-U", "postgres", "-A", "trust", "-E", "UTF8", "--locale=C"]));
    let port = free_port();
    let options = format!(
        "-p {port} -c listen_addresses=localhost -k {} -c fsync=off -c synchronous_commit=off -c full_page_writes=off -c max_connections=300",
        data.display()
    );
    run(Command::new(pg.join("bin/pg_ctl"))
        .arg("-D")
        .arg(&data)
        .arg("-w")
        .arg("-l")
        .arg(root.join("log"))
        .args(["-o", &options, "start"]));
    let watcher = format!(
        "while kill -0 {} 2>/dev/null; do sleep 1; done; '{}' -D '{}' stop -m immediate >/dev/null 2>&1; rm -rf '{}'",
        std::process::id(),
        pg.join("bin/pg_ctl").display(),
        data.display(),
        root.display()
    );
    // Outlives this process on purpose: it is the one that stops the server
    #[allow(clippy::zombie_processes)]
    Command::new("sh")
        .args(["-c", &watcher])
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .expect("the watcher");
    format!("postgres://postgres@localhost:{port}/postgres")
}

fn with_database(url: &str, database: &str) -> String {
    let mut url = url::Url::parse(url).expect("a database URL");
    url.set_path(&format!("/{database}"));
    url.to_string()
}

fn shared() -> &'static Shared {
    SHARED.get_or_init(|| {
        std::thread::spawn(|| {
            let root = std::env::temp_dir().join(format!("decisao-tests-{}", std::process::id()));
            std::fs::create_dir_all(&root).expect("a directory");
            let server = std::env::var("TEST_DATABASE_ADMIN_URL")
                .ok()
                .filter(|u| !u.is_empty())
                .unwrap_or_else(|| embedded(&root));
            let keys = root.join("jwt");
            std::fs::create_dir_all(&keys).expect("a directory");
            run(Command::new("openssl")
                .args([
                    "genpkey",
                    "-algorithm",
                    "RSA",
                    "-pkeyopt",
                    "rsa_keygen_bits:2048",
                    "-out",
                ])
                .arg(keys.join("private.pem")));
            run(Command::new("openssl")
                .args(["pkey", "-pubout", "-in"])
                .arg(keys.join("private.pem"))
                .arg("-out")
                .arg(keys.join("public.pem")));
            let database = format!("decisao_test_{}", std::process::id());
            let runtime = tokio::runtime::Builder::new_current_thread()
                .enable_all()
                .build()
                .expect("a runtime");
            runtime.block_on(async {
                let admin = Database::connect(&server)
                    .await
                    .expect("the PostgreSQL of the tests");
                let role = admin
                    .query_one(
                        &Query::select()
                            .expr(Expr::val(1))
                            .from(("pg_catalog", "pg_roles"))
                            .and_where(Expr::col("rolname").eq("decisao_app"))
                            .to_owned(),
                    )
                    .await
                    .expect("roles");
                // The role and the database of the run: DDL that sea-query does not build
                if role.is_none() {
                    admin
                        .execute_unprepared("create role decisao_app login password 'decisao'")
                        .await
                        .expect("the role");
                }
                admin
                    .execute_unprepared(&format!("drop database if exists {database}"))
                    .await
                    .expect("drop");
                admin
                    .execute_unprepared(&format!("create database {database} owner decisao_app"))
                    .await
                    .expect("create");
                admin.close().await.ok();
            });
            let admin_url = with_database(&server, &database);
            let mut app = url::Url::parse(&admin_url).expect("a URL");
            app.set_username("decisao_app").expect("a user");
            app.set_password(Some("decisao")).expect("a password");
            let app_url = app.to_string();
            runtime.block_on(async {
                // An external API migrates the database itself, to its own schema
                if !external() {
                    let db = decisao::core::db::Db::connect(
                        sea_orm::ConnectOptions::new(app_url.clone()),
                        4,
                    )
                    .await
                    .expect("the database of the run");
                    decisao::migrate(&db).await.expect("the migrations");
                }
            });
            Shared {
                app_url,
                admin_url,
                keys,
            }
        })
        .join()
        .expect("the database of the tests")
    })
}

/// BrasilAPI, ViaCEP and IBGE as the tests see them
async fn stubs(cnpj_calls: Arc<AtomicUsize>) -> String {
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0")
        .await
        .expect("a port");
    let base = format!("http://{}", listener.local_addr().expect("an address"));
    let brasil_cep = |UrlPath(cep): UrlPath<String>| async move {
        match cep.as_str() {
            "01310100" => (StatusCode::OK, Json(json!({
                "cep": "01310100", "state": "SP", "city": "São Paulo", "neighborhood": "Bela Vista",
                "street": "Avenida Paulista", "ibge": {"city": "3550308"},
            }))).into_response(),
            "99999999" => StatusCode::BAD_GATEWAY.into_response(),
            _ => (StatusCode::NOT_FOUND, Json(json!({"message": "CEP não encontrado"}))).into_response(),
        }
    };
    let via_cep = |UrlPath(cep): UrlPath<String>| async move {
        Json(if cep == "99999999" {
            json!({"cep": "99999-999", "logradouro": "Rua do Fallback", "bairro": "Centro", "localidade": "Curitiba", "uf": "PR", "ibge": "4106902"})
        } else {
            json!({"erro": "true"})
        })
    };
    let cnpj = move |UrlPath(cnpj): UrlPath<String>| {
        let calls = cnpj_calls.clone();
        async move {
            calls.fetch_add(1, Ordering::SeqCst);
            if cnpj != "19131243000197" {
                return StatusCode::NOT_FOUND.into_response();
            }
            Json(json!({
                "cnpj": cnpj, "razao_social": "EMPRESA TESTE LTDA", "nome_fantasia": "TESTE",
                "descricao_situacao_cadastral": "ATIVA", "data_inicio_atividade": "2013-10-03",
                "cnae_fiscal": 9430800, "cnae_fiscal_descricao": "Atividades de associações",
                "ddd_telefone_1": "1123456789", "cep": "01311902", "descricao_tipo_de_logradouro": "AVENIDA",
                "logradouro": "PAULISTA", "numero": "37", "complemento": "ANDAR 4", "bairro": "BELA VISTA",
                "municipio": "SAO PAULO", "codigo_municipio_ibge": 3550308, "uf": "SP",
            }))
            .into_response()
        }
    };
    let banks = || async {
        Json(json!([
            {"ispb": "00360305", "name": "CAIXA ECONOMICA FEDERAL", "code": 104, "fullName": "Caixa Econômica Federal"},
            {"ispb": "00000000", "name": "BCO DO BRASIL S.A.", "code": 1, "fullName": "Banco do Brasil S.A."},
            {"ispb": "12345678", "name": "SEM CODIGO", "fullName": "Sem código COMPE"},
        ]))
    };
    let cities = || async {
        Json(json!([{"id": 1200401, "nome": "Rio Branco"}, {"id": 1200013, "nome": "Acrelândia"}]))
    };
    let router = axum::Router::new()
        .route("/brasilapi/cep/v2/{cep}", get(brasil_cep))
        .route("/viacep/ws/{cep}/json/", get(via_cep))
        .route("/brasilapi/cnpj/v1/{cnpj}", get(cnpj))
        .route("/brasilapi/banks/v1", get(banks))
        .route(
            "/ibge/api/v1/localidades/estados/{state}/municipios",
            get(cities),
        );
    tokio::spawn(async move { axum::serve(listener, router).await.ok() });
    base
}

/// A session of the signup or signin answer (AuthResponse)
#[derive(Clone, Debug)]
pub struct Session {
    pub access: String,
    pub refresh: String,
    pub user_id: String,
    pub company_id: String,
    pub email: String,
}

impl Session {
    pub fn of(auth: &Value, email: &str) -> Session {
        Session {
            access: s(auth, "accessToken"),
            refresh: s(auth, "refreshToken"),
            user_id: s(auth, "user.id"),
            company_id: s(auth, "company.id"),
            email: email.to_string(),
        }
    }
}

/// An answer: status, headers and the body
pub struct Reply {
    pub status: u16,
    pub headers: HeaderMap,
    pub text: String,
}

impl Reply {
    pub fn json(&self) -> Value {
        if self.text.is_empty() {
            Value::Null
        } else {
            serde_json::from_str(&self.text).unwrap_or(Value::Null)
        }
    }

    pub fn header(&self, name: &str) -> Option<String> {
        self.headers
            .get(name)
            .and_then(|v| v.to_str().ok())
            .map(str::to_string)
    }

    pub fn content_type(&self) -> Option<String> {
        self.header("content-type")
            .map(|c| c.split(';').next().unwrap_or("").trim().to_string())
    }

    /// Asserts the status and answers the body
    #[track_caller]
    pub fn expect(&self, status: u16) -> Value {
        assert_eq!(
            self.status, status,
            "Expected {status}, got {}: {}",
            self.status, self.text
        );
        self.json()
    }

    /// Asserts a problem+json with this status and code
    #[track_caller]
    pub fn problem(&self, status: u16, code: &str) -> Value {
        let body = self.expect(status);
        assert_eq!(
            self.content_type().as_deref(),
            Some("application/problem+json"),
            "{}",
            self.text
        );
        assert_eq!(body["status"], json!(status));
        assert_eq!(body["code"], json!(code), "{}", self.text);
        assert!(body["title"].is_string());
        assert_eq!(
            body["requestId"].as_str(),
            self.header("x-request-id").as_deref()
        );
        body
    }

    /// Asserts a validation error on the field
    #[track_caller]
    pub fn invalid(&self, field: &str) {
        let body = self.problem(422, "validation_error");
        assert!(
            body["errors"][field].is_array(),
            "No error on {field}: {}",
            self.text
        );
    }

    /// The id at the end of the Location header
    pub fn location_id(&self) -> String {
        let location = self.header("location").expect("a Location");
        location.rsplit('/').next().unwrap_or("").to_string()
    }
}

pub enum Body {
    None,
    Json(Value),
    Raw(String, &'static str),
    Form(multipart::Form),
}

/// The value at the path (a.b[0].c) as text: a string as it is, other values as JSON
pub fn s(node: &Value, path: &str) -> String {
    at(node, path)
        .map(|v| {
            v.as_str()
                .map(str::to_string)
                .unwrap_or_else(|| v.to_string())
        })
        .unwrap_or_else(|| panic!("no {path} in {node}"))
}

pub fn at<'a>(node: &'a Value, path: &str) -> Option<&'a Value> {
    let mut node = node;
    for part in path.split('.') {
        let (name, index) = match part.find('[') {
            Some(open) => (
                &part[..open],
                part[open + 1..part.len() - 1].parse::<usize>().ok(),
            ),
            None => (part, None),
        };
        if !name.is_empty() {
            node = node.get(name)?;
        }
        if let Some(index) = index {
            node = node.get(index)?;
        }
    }
    (!node.is_null()).then_some(node)
}

/// The text at the path of each element of the array
pub fn all(array: &Value, path: &str) -> Vec<String> {
    array
        .as_array()
        .expect("an array")
        .iter()
        .map(|e| {
            at(e, path)
                .map(|v| {
                    v.as_str()
                        .map(str::to_string)
                        .unwrap_or_else(|| v.to_string())
                })
                .unwrap_or_default()
        })
        .collect()
}

pub fn find<'a>(array: &'a Value, field: &str, value: &str) -> &'a Value {
    array
        .as_array()
        .expect("an array")
        .iter()
        .find(|e| e[field].as_str() == Some(value))
        .unwrap_or_else(|| panic!("no {field}={value} in {array}"))
}

pub fn unique() -> String {
    uuid::Uuid::new_v4().simple().to_string()[..8].to_string()
}

pub fn email(name: &str) -> String {
    format!("{name}+{}@e2e.test", unique())
}

pub fn uuid_v7() -> String {
    uuid::Uuid::now_v7().to_string()
}

/// Check digits of the alphanumeric CNPJ: each character is worth its ASCII code - 48
pub fn cnpj_of(base12: &str) -> String {
    let mut value = base12.to_string();
    for _ in 0..2 {
        let mut weight = value.len() as i64 - 7;
        let mut total = 0;
        for c in value.chars() {
            total += (c as i64 - 48) * weight;
            weight = if weight == 2 { 9 } else { weight - 1 };
        }
        let rest = total % 11;
        value.push_str(&if rest < 2 {
            "0".to_string()
        } else {
            (11 - rest).to_string()
        });
    }
    value
}

/// A valid alphanumeric CNPJ that no other test uses
pub fn cnpj() -> String {
    cnpj_of(&format!("1{}00001", unique()[..6].to_uppercase()))
}

/// A valid CNPJ of digits only
pub fn numeric_cnpj() -> String {
    let n = uuid::Uuid::new_v4().as_u128() % 100_000_000;
    cnpj_of(&format!("{n:08}0001"))
}

pub fn signup_body(email: &str, cnpj: &str, trade_name: &str) -> Value {
    json!({
        "user": {"name": format!("Dona {trade_name}"), "email": email, "password": PASSWORD, "phone": "11999998888", "acceptTerms": true},
        "company": {"cnpj": cnpj, "legalName": format!("{trade_name} LTDA"), "tradeName": trade_name, "taxRegime": "simples_nacional"},
    })
}

/// The API of one test, on its own port
pub struct Api {
    pub base: String,
    pub http: reqwest::Client,
    pub state: AppState,
    /// A superuser connection to the database of the run
    pub admin: DatabaseConnection,
    pub admin_url: String,
    pub cnpj_calls: Arc<AtomicUsize>,
    process: Option<Process>,
}

impl Api {
    pub async fn start() -> Api {
        Api::with(&[]).await
    }

    /// The API with these settings over the ones of the tests
    pub async fn with(overrides: &[(&str, &str)]) -> Api {
        tracing_subscriber::fmt()
            .with_env_filter(
                tracing_subscriber::EnvFilter::try_from_default_env()
                    .unwrap_or_else(|_| "off".into()),
            )
            .with_test_writer()
            .try_init()
            .ok();
        let shared = shared();
        let cnpj_calls = Arc::new(AtomicUsize::new(0));
        let stubs = stubs(cnpj_calls.clone()).await;
        let mut env: HashMap<String, String> = [
            ("DATABASE_URL", shared.app_url.clone()),
            ("DATABASE_MAX_CONNECTIONS", "5".into()),
            (
                "JWT_PRIVATE_KEY_LOCATION",
                shared.keys.join("private.pem").display().to_string(),
            ),
            (
                "JWT_PUBLIC_KEY_LOCATION",
                shared.keys.join("public.pem").display().to_string(),
            ),
            ("STORAGE_BACKEND", "memory".into()),
            ("MAIL_MOCK", "true".into()),
            ("JOBS_ENABLED", "false".into()),
            ("BRASILAPI_URL", format!("{stubs}/brasilapi")),
            ("VIACEP_URL", format!("{stubs}/viacep")),
            ("IBGE_URL", format!("{stubs}/ibge")),
            ("EXTERNAL_LOOKUPS_ENABLED", "true".into()),
        ]
        .into_iter()
        .map(|(k, v)| (k.to_string(), v))
        .collect();
        for (key, value) in overrides {
            env.insert(key.to_string(), value.to_string());
        }
        let settings = Settings::from(|key| env.get(key).cloned()).expect("the settings");
        let db = decisao::connect(&settings).await.expect("the database");
        let state = decisao::build_state(settings, db).expect("the state");
        let (base, process) = match api_bin() {
            Some(bin) => {
                let port = free_port();
                env.insert("PORT".into(), port.to_string());
                env.entry("MIGRATE_AT_START".into())
                    .or_insert("true".into());
                let child = Command::new(&bin)
                    .envs(&env)
                    .stdin(Stdio::null())
                    .stdout(Stdio::null())
                    .stderr(if std::env::var("API_LOG").is_ok() {
                        Stdio::inherit()
                    } else {
                        Stdio::null()
                    })
                    .spawn()
                    .unwrap_or_else(|e| panic!("{bin}: {e}"));
                let process = Process(child);
                let base = format!("http://127.0.0.1:{port}");
                let client = reqwest::Client::new();
                let mut ready = false;
                for _ in 0..300 {
                    if client
                        .get(format!("{base}/health/ready"))
                        .send()
                        .await
                        .is_ok_and(|r| r.status().is_success())
                    {
                        ready = true;
                        break;
                    }
                    tokio::time::sleep(std::time::Duration::from_millis(100)).await;
                }
                assert!(ready, "{bin} did not get ready on {base}");
                (base, Some(process))
            }
            None => {
                let listener = tokio::net::TcpListener::bind("127.0.0.1:0")
                    .await
                    .expect("a port");
                let base = format!("http://{}", listener.local_addr().expect("an address"));
                let app = decisao::app(state.clone())
                    .into_make_service_with_connect_info::<std::net::SocketAddr>();
                tokio::spawn(async move { axum::serve(listener, app).await.ok() });
                (base, None)
            }
        };
        let mut options = ConnectOptions::new(shared.admin_url.clone());
        options.max_connections(2).sqlx_logging(false);
        let admin = Database::connect(options)
            .await
            .expect("the admin connection");
        Api {
            base,
            http: reqwest::Client::new(),
            state,
            admin,
            admin_url: shared.admin_url.clone(),
            cnpj_calls,
            process,
        }
    }

    pub async fn send(
        &self,
        method: Method,
        path: &str,
        body: Body,
        token: Option<&str>,
        headers: &[(&str, &str)],
    ) -> Reply {
        let mut request = self.http.request(method, format!("{}{path}", self.base));
        // JSON unless the test asks for another type (a browser, for the page of the 404)
        if !headers
            .iter()
            .any(|(name, _)| name.eq_ignore_ascii_case("accept"))
        {
            request = request.header("accept", "application/json");
        }
        if let Some(token) = token {
            request = request.bearer_auth(token);
        }
        for (name, value) in headers {
            request = request.header(*name, *value);
        }
        request = match body {
            Body::None => request,
            Body::Json(value) => request
                .header("content-type", "application/json")
                .body(value.to_string()),
            Body::Raw(text, content_type) => {
                request.header("content-type", content_type).body(text)
            }
            Body::Form(form) => request.multipart(form),
        };
        let response = request.send().await.expect("an answer");
        let status = response.status().as_u16();
        let headers = response.headers().clone();
        let text = response.text().await.unwrap_or_default();
        Reply {
            status,
            headers,
            text,
        }
    }

    /// The bytes of a GET (a PDF), with the status and the headers
    pub async fn download(&self, path: &str, session: &Session) -> (u16, HeaderMap, Vec<u8>) {
        let response = self
            .http
            .get(format!("{}{path}", self.base))
            .bearer_auth(&session.access)
            .send()
            .await
            .expect("an answer");
        let status = response.status().as_u16();
        let headers = response.headers().clone();
        let bytes = response.bytes().await.expect("a body").to_vec();
        (status, headers, bytes)
    }

    pub async fn get(&self, path: &str, session: Option<&Session>) -> Reply {
        self.send(
            Method::GET,
            path,
            Body::None,
            session.map(|s| s.access.as_str()),
            &[],
        )
        .await
    }

    pub async fn post(&self, path: &str, body: Value, session: Option<&Session>) -> Reply {
        self.send(
            Method::POST,
            path,
            Body::Json(body),
            session.map(|s| s.access.as_str()),
            &[],
        )
        .await
    }

    pub async fn put(&self, path: &str, body: Value, session: Option<&Session>) -> Reply {
        self.send(
            Method::PUT,
            path,
            Body::Json(body),
            session.map(|s| s.access.as_str()),
            &[],
        )
        .await
    }

    pub async fn raw(
        &self,
        method: Method,
        path: &str,
        text: &str,
        session: Option<&Session>,
    ) -> Reply {
        self.send(
            method,
            path,
            Body::Raw(text.to_string(), "application/json"),
            session.map(|s| s.access.as_str()),
            &[],
        )
        .await
    }

    pub async fn delete(&self, path: &str, session: Option<&Session>) -> Reply {
        self.send(
            Method::DELETE,
            path,
            Body::None,
            session.map(|s| s.access.as_str()),
            &[],
        )
        .await
    }

    /// Posts and answers the id of the Location header
    pub async fn create(&self, session: &Session, path: &str, body: Value) -> String {
        let reply = self.post(path, body, Some(session)).await;
        reply.expect(201);
        reply.location_id()
    }

    /// A new company with its owner
    pub async fn signup(&self, trade_name: &str) -> Session {
        let email = email("dona");
        let auth = self
            .post(
                "/v1/auth/signup",
                signup_body(&email, &cnpj(), trade_name),
                None,
            )
            .await
            .expect(201);
        Session::of(&auth, &email)
    }

    pub async fn signin(&self, email: &str, password: &str) -> Session {
        let auth = self
            .post(
                "/v1/auth/signin",
                json!({"email": email, "password": password}),
                None,
            )
            .await
            .expect(200);
        Session::of(&auth, email)
    }

    /// The role of the company with this code (owner, admin, seller, ...)
    pub async fn role_id(&self, session: &Session, code: &str) -> String {
        let roles = self
            .get("/v1/roles?size=100", Some(session))
            .await
            .expect(200);
        s(find(&roles, "code", code), "id")
    }

    /// Invites the e-mail with the role and answers the token of the link in the e-mail
    pub async fn invite(&self, owner: &Session, email: &str, role: &str) -> String {
        let role = self.role_id(owner, role).await;
        self.post(
            "/v1/users/invitations",
            json!({"email": email, "roleIds": [role]}),
            Some(owner),
        )
        .await
        .expect(201);
        self.mailed_token(email, "invite").await
    }

    /// A new member of the owner's company with the role, signed in
    pub async fn member(&self, owner: &Session, role: &str) -> Session {
        let email = email(role);
        let token = self.invite(owner, &email, role).await;
        let body = json!({"name": format!("Membro {role}"), "password": PASSWORD});
        let auth = self
            .post(&format!("/v1/auth/invitations/{token}/accept"), body, None)
            .await
            .expect(200);
        Session::of(&auth, &email)
    }

    /// The token in the link of the newest e-mail of this template sent to the address
    pub async fn mailed_token(&self, email: &str, template: &str) -> String {
        let link: Option<String> = email_outbox::Entity::find()
            .filter(email_outbox::Column::ToEmail.eq(email.to_lowercase()))
            .filter(email_outbox::Column::Template.eq(template))
            .order_by_desc(email_outbox::Column::CreatedAt)
            .one(&self.admin)
            .await
            .expect("the outbox")
            .and_then(|row| row.payload["link"].as_str().map(str::to_string));
        let link = link.unwrap_or_else(|| panic!("No {template} e-mail to {email}"));
        match link.find("token=") {
            Some(i) => link[i + 6..].to_string(),
            None => link,
        }
    }

    /// The member id of the user with this e-mail in the owner's company
    pub async fn member_id(&self, owner: &Session, email: &str) -> String {
        let members = self
            .get("/v1/users?size=100", Some(owner))
            .await
            .expect(200);
        let member = members
            .as_array()
            .expect("a list")
            .iter()
            .find(|m| m["user"]["email"].as_str() == Some(email))
            .expect("the member");
        s(member, "id")
    }

    /// A transaction of the superuser on the tables of the company (then public)
    pub async fn in_company(&self, company: &str) -> DatabaseTransaction {
        let tx = self.admin.begin().await.expect("a transaction");
        decisao::core::db::use_company(&tx, company)
            .await
            .expect("the schema of the company");
        tx
    }

    /// How many rows the select finds in the schema of the company
    pub async fn count_in<E: EntityTrait>(&self, company: &str, select: Select<E>) -> u64
    where
        E::Model: Sync,
    {
        select
            .count(&self.in_company(company).await)
            .await
            .expect("the count")
    }

    pub async fn unit_id(&self, session: &Session, code: &str) -> String {
        s(
            &self
                .get(&format!("/v1/units?code={code}"), Some(session))
                .await
                .expect(200),
            "[0].id",
        )
    }

    pub async fn store(&self, session: &Session) -> String {
        s(
            &self
                .get("/v1/stores?sort=createdAt", Some(session))
                .await
                .expect(200),
            "[0].id",
        )
    }
}

/// A small PNG, for the uploads
pub fn png() -> Vec<u8> {
    let image = image::RgbaImage::from_pixel(40, 30, image::Rgba([200, 30, 30, 255]));
    let mut bytes = std::io::Cursor::new(vec![]);
    image
        .write_to(&mut bytes, image::ImageFormat::Png)
        .expect("a PNG");
    bytes.into_inner()
}

pub fn file_form(bytes: Vec<u8>, name: &str, content_type: &str) -> multipart::Form {
    let part = multipart::Part::bytes(bytes)
        .file_name(name.to_string())
        .mime_str(content_type)
        .expect("a type");
    multipart::Form::new().part("file", part)
}
