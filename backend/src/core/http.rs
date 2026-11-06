use std::sync::LazyLock;

use axum::body::{Body, Bytes};
use axum::extract::{FromRequest, FromRequestParts, Request};
use axum::http::header::{CONTENT_LENGTH, CONTENT_TYPE, HeaderValue, LOCATION};
use axum::http::request::Parts;
use axum::http::{HeaderMap, StatusCode};
use axum::middleware::Next;
use axum::response::{IntoResponse, Response};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC, utf8_percent_encode};
use regex::Regex;
use serde::de::DeserializeOwned;
use serde_json::{Value, json};
use uuid::Uuid;

use super::problem::{ApiError, ApiResult, InternalCause, NoBody, Problem, ProblemOf};

pub const REQUEST_ID: &str = "x-request-id";
const ERROR_TYPE: &str = "https://decisao.net/errors/";

static SAFE_ID: LazyLock<Regex> = LazyLock::new(|| Regex::new("^[A-Za-z0-9._-]{1,64}$").unwrap());

/// The id of the request, in the extensions of the request
#[derive(Clone, Debug)]
pub struct RequestId(pub String);

/// Runs every request to its end in its own task, also when the client goes away halfway
/// (a closed tab, a cancelled fetch): dropped in the middle of a query, the request would
/// close its database connection, and opening another one under load stalls the requests
/// that wait for it
pub async fn detached(request: Request, next: Next) -> Response {
    match tokio::spawn(next.run(request)).await {
        Ok(response) => response,
        Err(error) => ApiError::Internal(format!("request task: {error}")).into_response(),
    }
}

/// Gives every request an id (02 §3): the client's X-Request-Id when it is a safe token,
/// otherwise a new UUID, answered in the X-Request-Id header and in every problem+json.
/// Then writes the body of every failure as application/problem+json (02 §8.2): the
/// problems of the handlers and the empty answers of the routing (404, 405, 413, 415).
/// How much of a body over the limit is read and dropped before the 413, and for how long
const DRAIN_MAX_BYTES: u64 = 64 * 1024 * 1024;
const DRAIN_MAX_TIME: std::time::Duration = std::time::Duration::from_secs(10);

/// 413 for a body whose Content-Length is over max_body_bytes, after reading the body and
/// dropping it. Closing a connection with unread bytes in its receive buffer makes the
/// kernel send a reset instead of a FIN, and the client, still sending, loses the answer
/// (a connection aborted instead of the 413). Bodies above DRAIN_MAX_BYTES, or slower than
/// DRAIN_MAX_TIME, get the 413 without the rest read.
pub async fn oversized(
    axum::extract::State(max): axum::extract::State<usize>,
    request: Request,
    next: Next,
) -> Response {
    let length = request
        .headers()
        .get(CONTENT_LENGTH)
        .and_then(|v| v.to_str().ok())
        .and_then(|v| v.parse::<u64>().ok());
    match length {
        Some(length) if length > max as u64 => {
            if length <= DRAIN_MAX_BYTES {
                let mut body = request.into_body();
                let drain = async {
                    use http_body_util::BodyExt;
                    while let Some(Ok(_)) = body.frame().await {}
                };
                let _ = tokio::time::timeout(DRAIN_MAX_TIME, drain).await;
            }
            ApiError::from(Problem::too_large()).into_response()
        }
        _ => next.run(request).await,
    }
}

pub async fn requests(mut request: Request, next: Next) -> Response {
    let id = request
        .headers()
        .get(REQUEST_ID)
        .and_then(|v| v.to_str().ok())
        .filter(|v| SAFE_ID.is_match(v))
        .map(str::to_string)
        .unwrap_or_else(|| Uuid::new_v4().to_string());
    request.extensions_mut().insert(RequestId(id.clone()));
    let method = request.method().clone();
    let path = request.uri().path().to_string();
    let mut response = next.run(request).await;
    let problem = if let Some(ProblemOf(problem)) = response.extensions_mut().remove::<ProblemOf>()
    {
        Some(problem)
    } else if response.extensions().get::<NoBody>().is_some() || is_json(response.headers()) {
        None
    } else {
        match response.status().as_u16() {
            500 => Some(Problem::internal()),
            status => Problem::of_status(status),
        }
    };
    if let Some(cause) = response.extensions().get::<InternalCause>() {
        tracing::error!(request_id = %id, %method, %path, "Unexpected failure: {}", cause.0);
    }
    if let Some(problem) = problem {
        if problem.status >= 500 && response.extensions().get::<InternalCause>().is_none() {
            tracing::warn!(request_id = %id, %method, %path, status = problem.status, "{}", problem.detail);
        }
        response = write(problem, &id);
    }
    if let Ok(value) = HeaderValue::from_str(&id) {
        response.headers_mut().insert(REQUEST_ID, value);
    }
    response
}

fn is_json(headers: &HeaderMap) -> bool {
    headers
        .get(CONTENT_TYPE)
        .and_then(|v| v.to_str().ok())
        .is_some_and(|v| v.contains("json"))
}

fn write(problem: Problem, request_id: &str) -> Response {
    let mut body = json!({
        "type": format!("{ERROR_TYPE}{}", problem.code),
        "title": problem.title,
        "status": problem.status,
        "code": problem.code,
        "detail": problem.detail,
    });
    if let Some(errors) = &problem.errors {
        body["errors"] = json!(errors);
    }
    body["requestId"] = json!(request_id);
    let status = StatusCode::from_u16(problem.status).unwrap_or(StatusCode::INTERNAL_SERVER_ERROR);
    let mut response = (status, body.to_string()).into_response();
    let headers = response.headers_mut();
    headers.insert(
        CONTENT_TYPE,
        HeaderValue::from_static("application/problem+json"),
    );
    headers.remove(CONTENT_LENGTH);
    if problem.status == 503 {
        headers.insert("retry-after", HeaderValue::from_static("1"));
    }
    response
}

/// The JSON body of a request, read as the Java API does: 415 for another content type,
/// 413 above the limit, 400 when it does not parse; None when it is empty or null
pub struct JsonBody(pub Option<Value>);

impl<S: Send + Sync> FromRequest<S> for JsonBody {
    type Rejection = ApiError;

    async fn from_request(request: Request, state: &S) -> Result<Self, Self::Rejection> {
        let content_type = request
            .headers()
            .get(CONTENT_TYPE)
            .and_then(|v| v.to_str().ok())
            .map(str::to_ascii_lowercase);
        let bytes =
            Bytes::from_request(request, state)
                .await
                .map_err(|rejection| match rejection.status().as_u16() {
                    413 => ApiError::from(Problem::too_large()),
                    _ => ApiError::from(Problem::bad_request(rejection.body_text())),
                })?;
        if bytes.iter().all(u8::is_ascii_whitespace) {
            return Ok(JsonBody(None));
        }
        if let Some(kind) = content_type
            && !kind.starts_with("application/json")
            && !kind.contains("+json")
        {
            return Err(Problem::unsupported_media_type().into());
        }
        let value: Value = serde_json::from_slice(&bytes)
            .map_err(|e| Problem::bad_request(format!("JSON inválido: {e}")))?;
        Ok(JsonBody(if value.is_null() { None } else { Some(value) }))
    }
}

impl JsonBody {
    /// The body, or 422 naming it as the parameter of the Java API
    pub fn required(self, name: &str) -> ApiResult<Value> {
        self.0
            .ok_or_else(|| Problem::field(name, "não deve ser nulo").into())
    }

    /// The body as T: 400 when a value is of another type
    pub fn parse<T: DeserializeOwned>(self, name: &str) -> ApiResult<T> {
        let value = self.required(name)?;
        from_value(value)
    }

    pub fn parse_optional<T: DeserializeOwned>(self) -> ApiResult<Option<T>> {
        self.0.map(from_value).transpose()
    }
}

pub fn from_value<T: DeserializeOwned>(value: Value) -> ApiResult<T> {
    serde_json::from_value(value)
        .map_err(|e| Problem::bad_request(format!("JSON inválido: {e}")).into())
}

/// Where the request came to: for the Location of a create and the Link of the pages
#[derive(Clone, Debug)]
pub struct Origin {
    pub scheme: String,
    pub host: String,
    pub path: String,
    /// The query parameters, in their order
    pub params: Vec<(String, String)>,
}

impl<S: Send + Sync> FromRequestParts<S> for Origin {
    type Rejection = ApiError;

    async fn from_request_parts(parts: &mut Parts, _: &S) -> Result<Self, Self::Rejection> {
        let header = |name: &str| {
            parts
                .headers
                .get(name)
                .and_then(|v| v.to_str().ok())
                .map(|v| v.split(',').next().unwrap_or("").trim().to_string())
        };
        // The URI before nest stripped the prefix of the resource
        let uri = parts
            .extensions
            .get::<axum::extract::OriginalUri>()
            .map(|o| o.0.clone())
            .unwrap_or_else(|| parts.uri.clone());
        let params = url::form_urlencoded::parse(uri.query().unwrap_or("").as_bytes())
            .into_owned()
            .collect();
        Ok(Origin {
            scheme: header("x-forwarded-proto")
                .filter(|v| !v.is_empty())
                .unwrap_or_else(|| "http".into()),
            host: header("x-forwarded-host")
                .or_else(|| header("host"))
                .unwrap_or_else(|| "localhost".into()),
            path: uri.path().to_string(),
            params,
        })
    }
}

impl Origin {
    pub fn base(&self) -> String {
        format!("{}://{}", self.scheme, self.host)
    }

    pub fn url(&self) -> String {
        format!("{}{}", self.base(), self.path)
    }

    pub fn values(&self, name: &str) -> Vec<&str> {
        self.params
            .iter()
            .filter(|(k, _)| k == name)
            .map(|(_, v)| v.as_str())
            .collect()
    }

    pub fn param(&self, name: &str) -> Option<&str> {
        self.params
            .iter()
            .find(|(k, _)| k == name)
            .map(|(_, v)| v.as_str())
    }
    fn filled(&self, name: &str) -> Option<&str> {
        self.param(name).filter(|text| !text.trim().is_empty())
    }

    /// A UUID parameter; 400 when it is not one
    pub fn uuid(&self, name: &str) -> Result<Option<Uuid>, Problem> {
        self.filled(name)
            .map(|text| {
                super::model::parse_uuid(text.trim()).ok_or_else(|| {
                    Problem::bad_request(format!("Valor inválido no filtro '{name}'."))
                })
            })
            .transpose()
    }

    /// A yyyy-MM-dd parameter; 400 when it is not one
    pub fn date(&self, name: &str) -> Result<Option<chrono::NaiveDate>, Problem> {
        self.filled(name)
            .map(|text| {
                chrono::NaiveDate::parse_from_str(text, "%Y-%m-%d").map_err(|_| {
                    Problem::bad_request(format!("Valor inválido no filtro '{name}'."))
                })
            })
            .transpose()
    }

    /// true (in any case) or not
    pub fn flag(&self, name: &str) -> bool {
        self.param(name)
            .is_some_and(|text| text.eq_ignore_ascii_case("true"))
    }
}

// Uri.EscapeDataString: everything but the unreserved characters
const DATA: &AsciiSet = &NON_ALPHANUMERIC
    .remove(b'-')
    .remove(b'_')
    .remove(b'.')
    .remove(b'~');

/// page (from 0) and size (20) of a list; 400 when they are not numbers or out of range
pub fn paging(origin: &Origin) -> Result<(i64, i64), Problem> {
    let read = |name: &str, fallback: i64| match origin.param(name) {
        None | Some("") => Ok(fallback),
        Some(text) => text
            .parse::<i32>()
            .map(i64::from)
            .map_err(|_| Problem::bad_request("page ou size inválido.")),
    };
    let page = read("page", 0)?;
    let size = read("size", 20)?;
    if page < 0 || size < 1 {
        return Err(Problem::bad_request("page ou size inválido."));
    }
    Ok((page, size))
}

/// A page of a list: X-Total-Count with the number of matching rows, and Link with the
/// first, last, previous and next pages (the rels of PanacheEntityResource)
pub fn page(origin: &Origin, items: Vec<Value>, page: i64, size: i64, total: i64) -> Response {
    let last = ((total - 1) / size).max(0);
    let mut links = vec![
        link(origin, 0, size, "first"),
        link(origin, last, size, "last"),
    ];
    if page > 0 {
        links.push(link(origin, (page - 1).min(last), size, "previous"));
    }
    if page < last {
        links.push(link(origin, page + 1, size, "next"));
    }
    let mut response = ok(Value::Array(items));
    let headers = response.headers_mut();
    if let Ok(value) = HeaderValue::from_str(&links.join(", ")) {
        headers.insert("link", value);
    }
    headers.insert("x-total-count", HeaderValue::from(total));
    response
}

fn link(origin: &Origin, page: i64, size: i64, rel: &str) -> String {
    let mut query = String::new();
    for (key, value) in origin
        .params
        .iter()
        .filter(|(k, _)| k != "page" && k != "size")
    {
        query.push(if query.is_empty() { '?' } else { '&' });
        query.push_str(&format!(
            "{}={}",
            utf8_percent_encode(key, DATA),
            utf8_percent_encode(value, DATA)
        ));
    }
    query.push(if query.is_empty() { '?' } else { '&' });
    query.push_str(&format!("page={page}&size={size}"));
    format!("<{}{}>; rel=\"{rel}\"", origin.url(), query)
}

/// An id of the path; 400 when it is not a UUID
pub fn path_id(text: &str) -> ApiResult<Uuid> {
    Uuid::parse_str(text).map_err(|_| Problem::bad_request("Parâmetro inválido no caminho.").into())
}

pub fn ok(value: Value) -> Response {
    json_response(StatusCode::OK, value)
}

pub fn json_response(status: StatusCode, value: Value) -> Response {
    let mut response = (status, value.to_string()).into_response();
    response
        .headers_mut()
        .insert(CONTENT_TYPE, HeaderValue::from_static("application/json"));
    response
}

pub fn created(value: Value, location: &str) -> Response {
    let mut response = json_response(StatusCode::CREATED, value);
    if let Ok(location) = HeaderValue::from_str(location) {
        response.headers_mut().insert(LOCATION, location);
    }
    response
}

pub fn no_content() -> Response {
    StatusCode::NO_CONTENT.into_response()
}

pub fn status(code: StatusCode) -> Response {
    let mut response = Response::new(Body::empty());
    *response.status_mut() = code;
    response.extensions_mut().insert(NoBody);
    response
}

/// The router's answer for a path without a route
const NOT_FOUND_PAGE: &str = include_str!("notfound.html");

/// The 404 of the routing: a page for a browser opening an address (GET or HEAD asking for
/// text/html), with the address, the links to the documentation and to the health, and the
/// request id; the problem+json for the clients of the API, which ask for JSON
pub async fn not_found(request: Request) -> Response {
    let method = request.method();
    let wants_page = (method == axum::http::Method::GET || method == axum::http::Method::HEAD)
        && request
            .headers()
            .get(axum::http::header::ACCEPT)
            .and_then(|v| v.to_str().ok())
            .is_some_and(|v| v.contains("text/html"));
    if !wants_page {
        return ApiError::from(Problem::not_found()).into_response();
    }
    let id = request
        .extensions()
        .get::<RequestId>()
        .map(|r| r.0.clone())
        .unwrap_or_default();
    let page = NOT_FOUND_PAGE
        .replace("{{.Path}}", &escape_html(request.uri().path()))
        .replace("{{.RequestID}}", &escape_html(&id));
    let body = if method == axum::http::Method::HEAD {
        Body::empty()
    } else {
        Body::from(page)
    };
    let mut response = (StatusCode::NOT_FOUND, body).into_response();
    let headers = response.headers_mut();
    headers.insert(
        CONTENT_TYPE,
        HeaderValue::from_static("text/html; charset=UTF-8"),
    );
    headers.insert(
        axum::http::header::CACHE_CONTROL,
        HeaderValue::from_static("no-store"),
    );
    // A page, not a problem: the middleware leaves it as it is
    response.extensions_mut().insert(NoBody);
    response
}

/// The escaping of html/template (the Go API) for a text in an element
fn escape_html(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for c in text.chars() {
        match c {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&#34;"),
            '\'' => out.push_str("&#39;"),
            '+' => out.push_str("&#43;"),
            '\0' => out.push('\u{FFFD}'),
            c => out.push(c),
        }
    }
    out
}
