//! The HTTP layer of the Rust API: axum, the settings, the errors and the routes. The
//! business rules are in `service`, the entities in `entity`, the migrations in `migration`.

pub mod auth;
pub mod db;
pub mod error;
pub mod extract;
pub mod routes;
pub mod settings;
pub mod state;

use std::sync::Arc;

use axum::Router;
use tracing_subscriber::EnvFilter;

use crate::auth::jwt::Jwt;
use crate::settings::Settings;
use crate::state::AppState;

/// The binary: the settings, the migrations, the server, until Ctrl+C or SIGTERM
pub fn main() {
    let settings = match Settings::from_env() {
        Ok(s) => s,
        Err(e) => {
            eprintln!("settings: {e}");
            std::process::exit(1);
        }
    };
    tracing_subscriber::fmt()
        .with_env_filter(EnvFilter::try_new(&settings.log_level).unwrap_or_else(|_| EnvFilter::new("info")))
        .init();
    let runtime = tokio::runtime::Builder::new_multi_thread().enable_all().build().expect("tokio runtime");
    if let Err(e) = runtime.block_on(serve(settings)) {
        tracing::error!("{e}");
        std::process::exit(1);
    }
}

async fn serve(settings: Settings) -> Result<(), String> {
    let port = settings.port;
    let app = build(settings).await?;
    let listener = tokio::net::TcpListener::bind(("0.0.0.0", port)).await.map_err(|e| format!("port {port}: {e}"))?;
    tracing::info!("listening on 0.0.0.0:{port}");
    axum::serve(listener, app).with_graceful_shutdown(shutdown()).await.map_err(|e| e.to_string())
}

/// The application of these settings: migrated (with `MIGRATE_AT_START`), connected, routed
pub async fn build(settings: Settings) -> Result<Router, String> {
    if settings.migrate_at_start {
        db::migrate(&settings).await.map_err(|e| format!("migrations: {e}"))?;
    }
    let db = db::connect(&settings).await.map_err(|e| format!("database: {e}"))?;
    if let Some(problem) = db::row_security_problem(&db).await.map_err(|e| format!("database: {e}"))? {
        tracing::warn!("tenant isolation: {problem}");
    }
    let jwt = Jwt::new(&settings)?;
    let state = AppState { db, settings: Arc::new(settings), jwt: Arc::new(jwt) };
    Ok(routes::router(state))
}

async fn shutdown() {
    let ctrl_c = async { tokio::signal::ctrl_c().await.ok() };
    #[cfg(unix)]
    let terminate = async {
        if let Ok(mut s) = tokio::signal::unix::signal(tokio::signal::unix::SignalKind::terminate()) {
            s.recv().await;
        }
    };
    #[cfg(not(unix))]
    let terminate = std::future::pending::<()>();
    tokio::select! {
        _ = ctrl_c => {},
        _ = terminate => {},
    }
}
