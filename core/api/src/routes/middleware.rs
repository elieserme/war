use std::any::Any;

use axum::extract::Request;
use axum::http::{HeaderValue, StatusCode, header};
use axum::middleware::Next;
use axum::response::{IntoResponse, Response};
use uuid::Uuid;

use crate::error::{Problem, REQUEST_ID};

const REQUEST_ID_HEADER: &str = "x-request-id";

/// The request id: the client's `X-Request-Id` when it is a safe token
/// (`[A-Za-z0-9._-]{1,64}`), else a new UUID; on every answer and in every problem+json
pub async fn request_id(request: Request, next: Next) -> Response {
    let id = request
        .headers()
        .get(REQUEST_ID_HEADER)
        .and_then(|v| v.to_str().ok())
        .filter(|v| {
            (1..=64).contains(&v.len()) && v.bytes().all(|c| c.is_ascii_alphanumeric() || matches!(c, b'.' | b'_' | b'-'))
        })
        .map(str::to_string)
        .unwrap_or_else(|| Uuid::new_v4().to_string());
    let header = HeaderValue::from_str(&id).unwrap_or(HeaderValue::from_static(""));
    let method = request.method().clone();
    let path = request.uri().path().to_string();
    let mut response = REQUEST_ID.scope(id.clone(), next.run(request)).await;
    if response.status().is_server_error() {
        tracing::error!(request_id = %id, %method, %path, status = response.status().as_u16(), "server error");
    }
    response.headers_mut().insert(REQUEST_ID_HEADER, header);
    response
}

/// An error answered without a problem (routing, body limit, extractors) becomes one; the
/// 409 of a constraint stays without a body (§8.2)
pub async fn problems(request: Request, next: Next) -> Response {
    let response = next.run(request).await;
    let status = response.status();
    if !status.is_client_error() && !status.is_server_error() || status == StatusCode::CONFLICT {
        return response;
    }
    let is_problem = response
        .headers()
        .get(header::CONTENT_TYPE)
        .and_then(|v| v.to_str().ok())
        // The page of the 404 of the routing, for a browser
        .is_some_and(|v| v.starts_with("application/problem+json") || status == StatusCode::NOT_FOUND && v.starts_with("text/html"));
    if is_problem { response } else { Problem::of_status(status).into_response() }
}

pub fn panicked(_: Box<dyn Any + Send + 'static>) -> Response {
    Problem::internal().into_response()
}
