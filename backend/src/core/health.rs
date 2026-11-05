//! The health checks: live always answers UP; ready
//! (and the whole /health) also asks the database.

use axum::Router;
use axum::extract::State;
use axum::http::StatusCode;
use axum::response::Response;
use axum::routing::get;
use serde_json::json;

use super::http;
use crate::state::AppState;

async fn live() -> Response {
    http::ok(json!({"status": "UP", "checks": []}))
}

async fn ready(State(state): State<AppState>) -> Response {
    let up = sqlx::query("select 1").execute(&state.db).await.is_ok();
    let status = if up { "UP" } else { "DOWN" };
    let body = json!({"status": status, "checks": [{"name": "Database connections health check", "status": status}]});
    http::json_response(
        if up {
            StatusCode::OK
        } else {
            StatusCode::SERVICE_UNAVAILABLE
        },
        body,
    )
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/health", get(ready))
        .route("/health/live", get(live))
        .route("/health/ready", get(ready))
}
