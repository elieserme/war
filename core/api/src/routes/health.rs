//! `/health/live` (the process) and `/health/ready` (the database), for the container
//! healthcheck; open, without token

use axum::Json;
use axum::extract::State;
use axum::http::StatusCode;
use axum::response::IntoResponse;
use serde_json::json;

use crate::state::AppState;

#[utoipa::path(get, path = "/health/live", tag = "Health", summary = "Saúde",
    responses(
        (status = 200, description = "UP", body = serde_json::Value)
    ), security(()))]
pub async fn live() -> impl IntoResponse {
    Json(json!({ "status": "UP", "checks": [] }))
}

#[utoipa::path(get, path = "/health/ready", tag = "Health", summary = "Saúde",
    responses(
        (status = 200, description = "UP", body = serde_json::Value),
        (status = 503, description = "DOWN")
    ), security(()))]
pub async fn ready(state: State<AppState>) -> impl IntoResponse {
    check(state).await
}

/// `/health`, the same as `/health/ready`
#[utoipa::path(get, path = "/health", tag = "Health", summary = "Saúde",
    responses(
        (status = 200, description = "UP", body = serde_json::Value),
        (status = 503, description = "DOWN")
    ), security(()))]
pub async fn health(state: State<AppState>) -> impl IntoResponse {
    check(state).await
}

async fn check(State(state): State<AppState>) -> impl IntoResponse {
    let up = state.db.ping().await.is_ok();
    let status = if up { "UP" } else { "DOWN" };
    let code = if up { StatusCode::OK } else { StatusCode::SERVICE_UNAVAILABLE };
    (code, Json(json!({ "status": status, "checks": [{ "name": "Database connections health check", "status": status }] })))
}
