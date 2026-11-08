//! The OpenAPI document is the contract of the API (02 §15): every route it describes is a
//! route of this API and back (read from the declarations of src/routes, and called, so that
//! none answers the 404 or 405 of the routing); the document and its page are served, and a
//! browser gets the page of the 404

mod common;

use std::collections::BTreeSet;

use common::TestApi;
use serde_json::Value;

const ID: &str = "0190c000-0000-7000-8000-000000000000";
const METHODS: [&str; 5] = ["get", "post", "put", "patch", "delete"];

fn document() -> Value {
    serde_json::from_slice(api::routes::DOCUMENT).unwrap()
}

/// `{id}`, `{token}`, ... as `{}`
fn shape(path: &str) -> String {
    let mut out = String::new();
    let mut inside = false;
    for c in path.chars() {
        match c {
            '{' => {
                inside = true;
                out.push_str("{}");
            }
            '}' => inside = false,
            _ if !inside => out.push(c),
            _ => {}
        }
    }
    out
}

fn documented() -> BTreeSet<String> {
    let doc = document();
    let mut routes = BTreeSet::new();
    for (path, item) in doc["paths"].as_object().unwrap() {
        for method in item.as_object().unwrap().keys().filter(|m| METHODS.contains(&m.as_str())) {
            routes.insert(format!("{method} {}", shape(path)));
        }
    }
    routes
}

/// The routes of src/routes: `.route("path", get(..).post(..))`, and the six of each
/// `crud::routes::<R>("path")`
fn served() -> BTreeSet<String> {
    let mut routes = BTreeSet::new();
    let dir = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/routes");
    let crud = std::fs::read_to_string(std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/crud.rs")).unwrap();
    for entry in std::fs::read_dir(dir).unwrap() {
        let source = std::fs::read_to_string(entry.unwrap().path()).unwrap();
        for line in source.lines() {
            for rest in line.split(".route(\"").skip(1) {
                let (path, handlers) = rest.split_once('"').unwrap();
                for method in METHODS {
                    if handlers.contains(&format!("{method}(")) || handlers.contains(&format!(".{method}(")) {
                        routes.insert(format!("{method} {}", shape(path)));
                    }
                }
            }
            if let Some((_, rest)) = line.split_once("crud::routes::<") {
                let base = rest.split('"').nth(1).unwrap();
                for line in crud.lines().filter(|l| l.contains(".route(")) {
                    let (path, handlers) = line.split_once(".route(").unwrap().1.split_once(',').unwrap();
                    let path = path.trim().trim_start_matches("&format!(").trim_end_matches(')').trim_matches('"').replace("{path}", base).replace("{{id}}", "{}");
                    let path = if path == "path" { base.to_string() } else { path };
                    for method in METHODS {
                        if handlers.contains(&format!(" {method}(")) || handlers.contains(&format!(".{method}(")) {
                            routes.insert(format!("{method} {}", shape(&path)));
                        }
                    }
                }
            }
        }
    }
    routes
}

#[test]
fn every_documented_route_is_served_and_back() {
    let (documented, served) = (documented(), served());
    // Besides the document: the health checks, the document and its page
    let extra = |r: &&String| !r.contains(" /health") && !r.contains(" /docs") && !r.contains(" /openapi/");
    let missing: Vec<_> = documented.difference(&served).collect();
    let undocumented: Vec<_> = served.difference(&documented).filter(extra).collect();
    assert!(missing.is_empty(), "documented, not served: {missing:#?}");
    assert!(undocumented.is_empty(), "served, not documented: {undocumented:#?}");
}

#[tokio::test]
async fn every_documented_route_answers() {
    let api = TestApi::start().await;
    let mut unserved = Vec::new();
    for route in documented() {
        let (method, path) = route.split_once(' ').unwrap();
        let path = path.replace("{}", ID);
        let method = reqwest::Method::from_bytes(method.to_uppercase().as_bytes()).unwrap();
        let body = (method != reqwest::Method::GET && method != reqwest::Method::DELETE).then(|| serde_json::json!({}));
        let reply = api.send(method.clone(), &path, body, None).await;
        if reply.status == 405 || reply.status == 404 && reply.body["detail"] == "Recurso não encontrado." {
            unserved.push(format!("{method} {path}: {}", reply.status));
        }
    }
    assert!(unserved.is_empty(), "{unserved:#?}");
}

#[tokio::test]
async fn the_document_its_page_and_the_page_of_the_404() {
    let api = TestApi::start().await;
    let reply = api.get("/openapi/v1.json", None).await;
    assert_eq!(reply.header("content-type"), "application/json");
    assert_eq!(reply.expect(200)["openapi"], "3.1.1");
    for page in ["/docs", "/docs/"] {
        let html = api.http.get(api.url(page)).send().await.unwrap();
        assert_eq!(html.status(), 200);
        assert!(html.text().await.unwrap().contains(r#"data-url="/openapi/v1.json""#));
    }
    // A browser gets the page, escaped; a client of the API the problem
    let page = api.http.get(api.url("/nada/<b>")).header("accept", "text/html,application/xhtml+xml").send().await.unwrap();
    assert_eq!(page.status(), 404);
    assert_eq!(page.headers()["cache-control"], "no-store");
    let id = page.headers()["x-request-id"].to_str().unwrap().to_string();
    let html = page.text().await.unwrap();
    assert!(html.contains("<code>/nada/%3Cb%3E</code>"), "{html}");
    assert!(html.contains(&format!("<code>{id}</code>")));
    let problem = api.get("/nada", None).await;
    assert_eq!(problem.header("content-type"), "application/problem+json");
    assert_eq!(problem.expect(404)["detail"], "Recurso não encontrado.");
    let head = api.http.head(api.url("/nada")).header("accept", "text/html").send().await.unwrap();
    assert_eq!(head.status(), 404);
    assert_eq!(head.headers()["content-type"], "text/html; charset=utf-8");
}

fn png() -> Vec<u8> {
    let img = image::RgbImage::from_pixel(40, 30, image::Rgb([200, 30, 30]));
    let mut out = Vec::new();
    img.write_with_encoder(image::codecs::png::PngEncoder::new(&mut out)).unwrap();
    out
}

#[tokio::test]
async fn the_avatar_and_the_logo() {
    let api = TestApi::start().await;
    let auth = api.sign_up("Loja A", "11222333000181", "maria@loja.com").await;
    assert!(auth["user"]["avatarUrl"].is_null());
    let owner = auth["accessToken"].as_str().unwrap().to_string();
    let t = Some(owner.as_str());
    let put = reqwest::Method::PUT;

    let me = api.upload(put.clone(), "/v1/auth/me/avatar", png(), &[], t).await.expect(200);
    let avatar = me["user"]["avatarUrl"].as_str().unwrap().to_string();
    let user = me["user"]["id"].as_str().unwrap();
    assert!(avatar.starts_with(&format!("memory://users/{user}/avatar")), "{avatar}");
    assert!(me["user"]["avatarThumbUrl"].as_str().unwrap().contains("thumb"));
    // Replaced: another key
    let again = api.upload(put.clone(), "/v1/auth/me/avatar", png(), &[], t).await.expect(200);
    assert_ne!(again["user"]["avatarUrl"].as_str().unwrap(), avatar);
    api.delete("/v1/auth/me/avatar", t).await.expect(204);
    assert!(api.get("/v1/auth/me", t).await.expect(200)["user"]["avatarUrl"].is_null());

    let company = api.upload(put.clone(), "/v1/companies/current/logo", png(), &[], t).await.expect(200);
    assert_eq!(company["tradeName"], "Loja A");
    assert!(company["logoUrl"].as_str().unwrap().starts_with("memory://11222333000181/company/logo"));
    assert_eq!(api.get("/v1/auth/me", t).await.expect(200)["company"]["logoUrl"], company["logoUrl"]);
    api.upload(put.clone(), "/v1/companies/current/logo", b"not an image".to_vec(), &[], t).await.expect(415);
    api.delete("/v1/companies/current/logo", t).await.expect(204);
    assert!(api.get("/v1/auth/me", t).await.expect(200)["company"]["logoUrl"].is_null());
    api.upload(put, "/v1/companies/current/logo", png(), &[], None).await.expect(401);
}

/// The keys of the answers of the resources are the properties of their schemas, and back
#[tokio::test]
async fn each_resource_answers_the_properties_of_its_schema() {
    let api = TestApi::start().await;
    let owner = api.sign_up("Loja A", "11222333000181", "maria@loja.com").await["accessToken"].as_str().unwrap().to_string();
    let t = Some(owner.as_str());
    let brand = api.post("/v1/brands", serde_json::json!({ "name": "Bosch", "models": [{ "name": "GSB" }] }), t).await.expect(201);
    api.post("/v1/colors", serde_json::json!({ "name": "Azul", "rgb": "#0000FF" }), t).await.expect(201);
    let schemas = &document()["components"]["schemas"];
    let mut wrong = Vec::new();
    let mut check = |name: &str, answer: &Value| {
        let properties: BTreeSet<&String> = schemas[name]["properties"].as_object().unwrap().keys().collect();
        let keys: BTreeSet<&String> = answer.as_object().unwrap().keys().collect();
        for k in keys.difference(&properties) {
            wrong.push(format!("{name}.{k} is answered, not in the contract"));
        }
        for k in properties.difference(&keys) {
            wrong.push(format!("{name}.{k} of the contract is not answered"));
        }
    };
    for (name, path) in [("Store", "/v1/stores"), ("Unit", "/v1/units"), ("Warehouse", "/v1/warehouses"),
        ("PaymentMethod", "/v1/payment-methods"), ("PaymentTerm", "/v1/payment-terms"), ("FinancialAccount", "/v1/financial-accounts"),
        ("FinancialCategory", "/v1/financial-categories"), ("Role", "/v1/roles"), ("Color", "/v1/colors")] {
        check(name, &api.get(path, t).await.expect(200)[0]);
    }
    check("Brand", &brand);
    check("BrandModel", &brand["models"][0]);
    assert!(wrong.is_empty(), "{wrong:#?}");
}
