//! `/health/live` (the process) and `/health/ready` (the database), for the container
//! healthcheck; open, without token

use axum::Json;
use axum::extract::State;
use axum::http::StatusCode;
use axum::response::IntoResponse;
use serde_json::json;

use crate::state::AppState;

pub async fn live() -> impl IntoResponse {
    Json(json!({ "status": "UP", "checks": [] }))
}

pub async fn ready(State(state): State<AppState>) -> impl IntoResponse {
    let up = state.db.ping().await.is_ok();
    let status = if up { "UP" } else { "DOWN" };
    let code = if up { StatusCode::OK } else { StatusCode::SERVICE_UNAVAILABLE };
    (code, Json(json!({ "status": status, "checks": [{ "name": "Database connections health check", "status": status }] })))
}
