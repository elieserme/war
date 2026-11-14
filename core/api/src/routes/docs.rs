//! The OpenAPI document (/openapi/v1.json, generated from the code by utoipa: `crate::openapi`)
//! and the Scalar page that reads it (/docs), public (02 §15). Also the page of the 404 of the
//! routing, for a browser (02 §8.2).

use axum::http::{HeaderMap, Method, StatusCode, Uri, header};
use axum::response::{Html, IntoResponse, Response};
use axum::Router;
use axum::routing::get;

use crate::error::Problem;
use crate::state::AppState;

const NOT_FOUND: &str = include_str!("../docs/notfound.html");

const SCALAR: &str = r#"<!doctype html>
<html>
<head>
<title>decisao.net API</title>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
</head>
<body>
<script id="api-reference" data-url="/openapi/v1.json"></script>
<script src="https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.25.130"></script>
</body>
</html>
"#;

/// The document (generated at the start, `crate::openapi`) and its page
pub fn routes(document: Vec<u8>) -> Router<AppState> {
    let document = axum::body::Bytes::from(document);
    Router::new()
        .route("/openapi/v1.json", get(move || async move { ([(header::CONTENT_TYPE, "application/json")], document) }))
        .route("/docs", get(|| async { Html(SCALAR) }))
        .route("/docs/", get(|| async { Html(SCALAR) }))
}

fn escape(text: &str) -> String {
    text.replace('&', "&amp;").replace('<', "&lt;").replace('>', "&gt;").replace('"', "&#34;").replace('\'', "&#39;")
}

/// The 404 of the routing: a browser opening an address (GET or HEAD asking for text/html)
/// gets the page, with the address, the links to the documentation and to the health and the
/// request id; the clients of the API keep the problem
pub async fn not_found(method: Method, uri: Uri, headers: HeaderMap) -> Response {
    let browser = (method == Method::GET || method == Method::HEAD)
        && headers.get(header::ACCEPT).and_then(|v| v.to_str().ok()).is_some_and(|a| a.contains("text/html"));
    if !browser {
        return Problem::of_status(StatusCode::NOT_FOUND).into_response();
    }
    let id = crate::error::REQUEST_ID.try_with(Clone::clone).unwrap_or_default();
    let page = NOT_FOUND.replace("{{.Path}}", &escape(uri.path())).replace("{{.RequestID}}", &escape(&id));
    let headers = [(header::CONTENT_TYPE, "text/html; charset=utf-8"), (header::CACHE_CONTROL, "no-store")];
    if method == Method::HEAD {
        return (StatusCode::NOT_FOUND, headers).into_response();
    }
    (StatusCode::NOT_FOUND, headers, page).into_response()
}
