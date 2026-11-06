// Every failure is application/problem+json with the request id (02 §8.2)

use reqwest::Method;
use serde_json::json;

use crate::support::*;

fn is_uuid(text: &str) -> bool {
    text.len() == 36 && text.chars().all(|c| c.is_ascii_hexdigit() || c == '-')
}

#[tokio::test]
async fn too_large_bodies() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let json = format!("{{\"name\":\"{}\"}}", "a".repeat(12 * 1024 * 1024));
    api.raw(Method::POST, "/v1/colors", &json, Some(&owner))
        .await
        .problem(413, "payload_too_large");
    // Between the upload limit (10 MB) and the body limit (11 MB): the 413 of the image
    let upload = api
        .send(
            Method::PUT,
            "/v1/auth/me/avatar",
            Body::Form(file_form(
                vec![0; 10 * 1024 * 1024 + 512 * 1024],
                "g.png",
                "image/png",
            )),
            Some(&owner.access),
            &[],
        )
        .await
        .problem(413, "payload_too_large");
    assert!(s(&upload, "detail").contains("10 MB"), "{upload}");
}

#[tokio::test]
async fn every_response_has_a_request_id() {
    let api = Api::start().await;
    let reply = api.get("/health", None).await;
    assert_eq!(reply.status, 200);
    assert!(is_uuid(&reply.header("x-request-id").unwrap()));
    // The client's id is kept when it is a safe token, and replaced when it is not
    let reply = api
        .send(
            Method::GET,
            "/health",
            Body::None,
            None,
            &[("x-request-id", "pedido-42.a_b")],
        )
        .await;
    assert_eq!(
        reply.header("x-request-id").as_deref(),
        Some("pedido-42.a_b")
    );
    let reply = api
        .send(
            Method::GET,
            "/health",
            Body::None,
            None,
            &[("x-request-id", "bad id")],
        )
        .await;
    assert!(is_uuid(&reply.header("x-request-id").unwrap()));
}

#[tokio::test]
async fn the_problem_carries_the_request_id_of_the_header() {
    let api = Api::start().await;
    let reply = api
        .send(
            Method::GET,
            "/v1/colors",
            Body::None,
            None,
            &[("x-request-id", "rastreio-1")],
        )
        .await;
    let body = reply.problem(401, "unauthorized");
    assert_eq!(reply.header("x-request-id").as_deref(), Some("rastreio-1"));
    assert_eq!(
        body["type"],
        json!("https://decisao.net/errors/unauthorized")
    );
}

#[tokio::test]
async fn not_found() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.get("/v1/nada", Some(&owner))
        .await
        .problem(404, "not_found");
    api.get(&format!("/v1/colors/{}", uuid_v7()), Some(&owner))
        .await
        .problem(404, "not_found");
    api.delete(&format!("/v1/colors/{}", uuid_v7()), Some(&owner))
        .await
        .problem(404, "not_found");
    api.get("/nada", None).await.problem(404, "not_found");
}

#[tokio::test]
async fn a_browser_gets_the_page_of_the_404() {
    let api = Api::start().await;
    let html = [("accept", "text/html,application/xhtml+xml;q=0.9,*/*;q=0.8")];
    let reply = api
        .send(
            Method::GET,
            "/nada/<b>",
            Body::None,
            None,
            &[("x-request-id", "abc-123"), html[0]],
        )
        .await;
    assert_eq!(reply.status, 404);
    assert!(
        reply
            .header("content-type")
            .unwrap_or_default()
            .starts_with("text/html"),
        "{:?} {}",
        reply.headers,
        reply.text
    );
    assert_eq!(reply.header("cache-control").as_deref(), Some("no-store"));
    assert_eq!(reply.header("x-request-id").as_deref(), Some("abc-123"));
    assert!(
        reply.text.contains("Página não encontrada"),
        "{}",
        reply.text
    );
    assert!(reply.text.contains("<code>abc-123</code>"));
    // The address goes escaped into the page
    assert!(reply.text.contains("/nada/%3Cb%3E") || reply.text.contains("&lt;b&gt;"));
    assert!(!reply.text.contains("<b>"));
    // HEAD: the same answer without the page; an API client keeps the problem
    let head = api
        .send(Method::HEAD, "/nada", Body::None, None, &html)
        .await;
    assert_eq!(head.status, 404);
    assert!(head.text.is_empty());
    api.send(
        Method::GET,
        "/nada",
        Body::None,
        None,
        &[("accept", "application/json")],
    )
    .await
    .problem(404, "not_found");
    api.send(Method::POST, "/nada", Body::None, None, &html)
        .await
        .problem(404, "not_found");
}

#[tokio::test]
async fn bad_requests() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    api.get("/v1/colors/abc", o)
        .await
        .problem(400, "bad_request");
    api.get("/v1/users/abc", o)
        .await
        .problem(400, "bad_request");
    assert!(
        s(
            &api.get("/v1/colors?sort=nope", o)
                .await
                .problem(400, "bad_request"),
            "detail"
        )
        .contains("nope")
    );
    assert!(
        s(
            &api.get("/v1/colors?nope=1", o)
                .await
                .problem(400, "bad_request"),
            "detail"
        )
        .contains("nope")
    );
    api.get("/v1/colors?page=-1", o)
        .await
        .problem(400, "bad_request");
    assert!(
        s(
            &api.raw(Method::POST, "/v1/colors", "{bad json", o)
                .await
                .problem(400, "bad_request"),
            "detail"
        )
        .contains("JSON")
    );
    api.raw(Method::POST, "/v1/colors", "{\"name\": [1]}", o)
        .await
        .problem(400, "bad_request");
    // Only UUID v7 ids are taken
    let v4 = uuid::Uuid::new_v4();
    let body = api
        .raw(
            Method::PUT,
            &format!("/v1/colors/{v4}"),
            "{\"name\": \"x\"}",
            o,
        )
        .await
        .problem(400, "bad_request");
    assert!(s(&body, "detail").contains("version 7"), "{body}");
    let body = api
        .post("/v1/colors", json!({"id": v4, "name": "x"}), o)
        .await
        .problem(400, "bad_request");
    assert!(s(&body, "detail").contains("version 7"), "{body}");
    // A missing body
    api.send(
        Method::POST,
        "/v1/colors",
        Body::None,
        Some(&owner.access),
        &[],
    )
    .await
    .invalid("entity");
}

#[tokio::test]
async fn wrong_method_or_type() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.delete("/v1/colors", Some(&owner))
        .await
        .problem(405, "method_not_allowed");
    api.send(
        Method::POST,
        "/v1/colors",
        Body::Raw("x".into(), "text/plain"),
        Some(&owner.access),
        &[],
    )
    .await
    .problem(415, "unsupported_media_type");
}

#[tokio::test]
async fn a_database_without_free_connections_answers_503() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::with(&[
        ("DATABASE_MAX_CONNECTIONS", "1"),
        ("DATABASE_ACQUISITION_TIMEOUT", "1S"),
    ])
    .await;
    // Every request works with one connection: none holds one while it asks for another
    let owner = api.signup("Loja A").await;
    api.create(&owner, "/v1/colors", serde_json::json!({"name": "red"}))
        .await;
    api.put(
        &format!("/v1/colors/{}", uuid_v7()),
        serde_json::json!({"name": "blue"}),
        Some(&owner),
    )
    .await
    .expect(201);
    api.get("/v1/auth/me", Some(&owner)).await.expect(200);
    // A transaction holds the one connection of the pool
    let held = sea_orm::TransactionTrait::begin(api.state.db.connection())
        .await
        .unwrap();
    let reply = api.get("/v1/colors", Some(&owner)).await;
    reply.problem(503, "service_unavailable");
    assert_eq!(reply.header("retry-after").as_deref(), Some("1"));
    drop(held);
    api.get("/v1/colors", Some(&owner)).await.expect(200);
}
