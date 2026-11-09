//! The HTTP layer of the Rust API: axum, the settings, the errors and the routes. The
//! business rules are in `service`, the entities in `entity`, the migrations in `migration`.

pub mod body;
pub mod crud;
pub mod page;
pub mod db;
pub mod error;
pub mod extract;
pub mod openapi;
pub mod routes;
pub mod settings;
pub mod state;

use std::sync::Arc;

use axum::Router;
use tracing_subscriber::EnvFilter;

use service::access::Accesses;
use service::auth::Auth;
use service::jwt::Jwt;
use service::security::Passwords;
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
    let mailer = settings.mailer()?;
    let state = state(settings).await?;
    let jobs = service::jobs::Jobs {
        db: state.db.clone(), mailer, images: state.images.clone(), accesses: state.accesses.clone(),
        inactive_days: state.settings.tenant_inactive_days, retention: state.settings.tenant_retention_enabled,
        web_url: state.settings.web_url.clone(),
    }
    .start();
    let app = routes::router(state);
    let listener = tokio::net::TcpListener::bind(("0.0.0.0", port)).await.map_err(|e| format!("port {port}: {e}"))?;
    tracing::info!("listening on 0.0.0.0:{port}");
    let served = axum::serve(listener, app.into_make_service_with_connect_info::<std::net::SocketAddr>()).with_graceful_shutdown(shutdown())
        .await.map_err(|e| e.to_string());
    for job in jobs {
        job.abort();
    }
    served
}

/// The application of these settings: migrated (with `MIGRATE_AT_START`), connected, routed;
/// without the jobs, which the binary starts
pub async fn build(settings: Settings) -> Result<Router, String> {
    Ok(routes::router(state(settings).await?))
}

/// What the handlers share, of these settings: migrated (with `MIGRATE_AT_START`), connected
pub async fn state(settings: Settings) -> Result<AppState, String> {
    if settings.migrate_at_start {
        db::migrate(&settings).await.map_err(|e| format!("migrations: {e}"))?;
    }
    let db = db::connect(&settings).await.map_err(|e| format!("database: {e}"))?;
    if let Some(problem) = db::row_security_problem(&db).await.map_err(|e| format!("database: {e}"))? {
        tracing::warn!("tenant isolation: {problem}");
    }
    let leaky = db::leaky_search_functions(&db).await.map_err(|e| format!("database: {e}"))?;
    if !leaky.is_empty() {
        tracing::warn!("searches: {} not leakproof, so ?q= reads every row of the company instead of the trigram \
            indexes; set DATABASE_ADMIN_URL to a superuser to apply migration/src/privileged.sql", leaky.join(", "));
    }
    service::seeder::sync_permissions(&db).await.map_err(|e| format!("permissions: {e}"))?;
    let jwt = Arc::new(Jwt::new(&settings.jwt_issuer, &settings.jwt_audience, &settings.jwt_public_key_location,
        &settings.jwt_private_key_location, settings.jwt_access_ttl_seconds)?);
    let accesses = Accesses::default();
    let images = settings.images()?;
    let auth = Auth {
        db: db.clone(),
        jwt: jwt.clone(),
        passwords: Passwords::new(settings.password_hash_max_concurrent),
        accesses: accesses.clone(),
        refresh_ttl_days: settings.refresh_token_ttl_days,
        invite_ttl_hours: settings.invite_ttl_hours,
        reset_ttl_minutes: settings.password_reset_ttl_minutes,
        web_url: settings.web_url.clone(),
        images: images.clone(),
    };
    let reports = service::reports::Reports::new(settings.report_max_rows, settings.report_max_concurrent,
        std::time::Duration::from_secs(settings.report_timeout_seconds));
    let lookups = service::lookups::Lookups::new(service::lookups::LookupSettings {
        enabled: settings.external_lookups_enabled, brasil_api: settings.brasilapi_url.clone(),
        via_cep: settings.viacep_url.clone(), ibge: settings.ibge_url.clone(),
    });
    let writes = service::tenant::WriteSlots::new(settings.tenant_write_max_concurrent, settings.database_acquisition_timeout);
    Ok(AppState { db, settings: Arc::new(settings), jwt, accesses, auth, images, reports, lookups, writes })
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
