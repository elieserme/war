use std::sync::{Arc, Mutex};
use std::sync::atomic::Ordering;
use std::time::{Duration, Instant};

use axum::{Json, Router, extract::State, http::StatusCode, response::IntoResponse, routing::get};
use serde::Serialize;
use utoipa::ToSchema;

use crate::AppState;

const STORAGE_HEALTH_TTL: Duration = Duration::from_secs(30);

#[derive(Default)]
pub struct HealthCache {
    storage: Mutex<Option<(Instant, Result<(), String>)>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
pub struct HealthCheckItem {
    pub name: &'static str,
    pub status: &'static str,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
pub struct HealthResponse {
    pub status: &'static str,
    pub checks: Vec<HealthCheckItem>,
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/health", get(full_health))
        .route("/health/live", get(live_health))
        .route("/health/ready", get(ready_health))
}

#[utoipa::path(
    get,
    path = "/health/live",
    tag = "health",
    responses(
        (status = 200, description = "Liveness probe", body = HealthResponse)
    )
)]
pub async fn live_health() -> impl IntoResponse {
    (
        StatusCode::OK,
        Json(HealthResponse {
            status: "UP",
            checks: vec![],
        }),
    )
}

#[utoipa::path(
    get,
    path = "/health/ready",
    tag = "health",
    responses(
        (status = 200, description = "Readiness probe OK", body = HealthResponse),
        (status = 503, description = "Readiness probe DOWN", body = HealthResponse)
    )
)]
pub async fn ready_health(State(state): State<Arc<AppState>>) -> impl IntoResponse {
    if state.draining.load(Ordering::Acquire) {
        return (
            StatusCode::SERVICE_UNAVAILABLE,
            Json(HealthResponse {
                status: "DOWN",
                checks: vec![HealthCheckItem {
                    name: "Shutting down",
                    status: "DOWN",
                }],
            }),
        );
    }

    let db_ok = tokio::time::timeout(
        Duration::from_secs(5),
        sqlx::query("SELECT 1").execute(&state.db),
    )
    .await
    .map(|r| r.is_ok())
    .unwrap_or(false);

    let (status, code) = if db_ok {
        ("UP", StatusCode::OK)
    } else {
        ("DOWN", StatusCode::SERVICE_UNAVAILABLE)
    };
    (
        code,
        Json(HealthResponse {
            status,
            checks: vec![HealthCheckItem {
                name: "Database connections health check",
                status,
            }],
        }),
    )
}

#[utoipa::path(
    get,
    path = "/health",
    tag = "health",
    responses(
        (status = 200, description = "Full health check OK", body = HealthResponse),
        (status = 503, description = "Full health check DOWN", body = HealthResponse)
    )
)]
pub async fn full_health(State(state): State<Arc<AppState>>) -> impl IntoResponse {
    if state.draining.load(Ordering::Acquire) {
        return (
            StatusCode::SERVICE_UNAVAILABLE,
            Json(HealthResponse {
                status: "DOWN",
                checks: vec![HealthCheckItem {
                    name: "Shutting down",
                    status: "DOWN",
                }],
            }),
        );
    }

    let db_ok = tokio::time::timeout(
        Duration::from_secs(5),
        sqlx::query("SELECT 1").execute(&state.db),
    )
    .await
    .map(|r| r.is_ok())
    .unwrap_or(false);

    let storage_ok = check_storage_cached(&state).await;

    let db_status = if db_ok { "UP" } else { "DOWN" };
    let storage_status = if storage_ok { "UP" } else { "DOWN" };
    let (overall, code) = if db_ok && storage_ok {
        ("UP", StatusCode::OK)
    } else {
        ("DOWN", StatusCode::SERVICE_UNAVAILABLE)
    };

    (
        code,
        Json(HealthResponse {
            status: overall,
            checks: vec![
                HealthCheckItem {
                    name: "Database connections health check",
                    status: db_status,
                },
                HealthCheckItem {
                    name: "Storage health check",
                    status: storage_status,
                },
            ],
        }),
    )
}

async fn check_storage_cached(state: &AppState) -> bool {
    if let Ok(guard) = state.health_cache.storage.lock() {
        if let Some((checked_at, res)) = guard.as_ref() {
            if checked_at.elapsed() < STORAGE_HEALTH_TTL {
                return res.is_ok();
            }
        }
    }

    let res = match tokio::time::timeout(Duration::from_secs(3), state.images.storage.ping()).await
    {
        Ok(Ok(())) => Ok(()),
        Ok(Err(err)) => {
            tracing::warn!(error = %err, "storage health check failed");
            Err(err.to_string())
        }
        Err(_) => {
            tracing::warn!("storage health check timed out");
            Err("timeout".to_string())
        }
    };
    let ok = res.is_ok();
    if let Ok(mut guard) = state.health_cache.storage.lock() {
        *guard = Some((Instant::now(), res));
    }
    ok
}
