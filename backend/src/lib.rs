//! The Decisão API on axum and PostgreSQL: models, endpoints and JSON contract as ../docs
//! describes them.

pub mod auth;
pub mod core;
pub mod dashboard;
pub mod demo;
pub mod finance;
pub mod purchases;
pub mod registers;
pub mod reports;
pub mod sales;
pub mod service_orders;
pub mod state;
pub mod stock;
pub mod users;
pub mod util;

use std::sync::Arc;

use axum::Router;
use axum::extract::DefaultBodyLimit;
use axum::http::{HeaderName, HeaderValue, Method};
use axum::middleware;
use axum::response::{IntoResponse, Response};
use sqlx::PgPool;
use sqlx::postgres::PgPoolOptions;
use tower_http::catch_panic::CatchPanicLayer;
use tower_http::compression::CompressionLayer;
use tower_http::compression::predicate::{NotForContentType, Predicate, SizeAbove};
use tower_http::cors::{AllowHeaders, CorsLayer};

use crate::core::access::Accesses;
use crate::core::audit::WriteSlots;
use crate::core::images::Images;
use crate::core::mail::{Mailer, MockMailer, SmtpMailer};
use crate::core::problem::ApiError;
use crate::core::security::{Jwt, Passwords};
use crate::core::settings::Settings;
use crate::core::storage::{MemoryStorage, S3Storage, Storage};
use crate::core::{health, http, openapi};
use crate::state::{AppState, Services};
use crate::util::lookups::Lookups;

pub static MIGRATOR: sqlx::migrate::Migrator = sqlx::migrate!("./migrations");

pub async fn connect(settings: &Settings) -> Result<PgPool, String> {
    PgPoolOptions::new()
        .max_connections(settings.database_max_connections)
        .acquire_timeout(settings.database_acquisition_timeout)
        .connect_with(settings.connect_options()?)
        .await
        .map_err(|e| format!("Database: {e}"))
}

/// The schema, and the catalog of permissions in step with the code
pub async fn migrate(db: &PgPool) -> Result<(), String> {
    MIGRATOR
        .run(db)
        .await
        .map_err(|e| format!("Migrations: {e}"))?;
    sync_permissions(db)
        .await
        .map_err(|e| format!("Permissions: {e}"))
}

pub async fn sync_permissions(db: &PgPool) -> Result<(), sqlx::Error> {
    let codes: Vec<&str> = auth::catalog::PERMISSIONS.iter().map(|p| p.0).collect();
    let modules: Vec<&str> = auth::catalog::PERMISSIONS.iter().map(|p| p.1).collect();
    let descriptions: Vec<&str> = auth::catalog::PERMISSIONS.iter().map(|p| p.2).collect();
    let mut tx = db.begin().await?;
    sqlx::query(
        "insert into permission (code, module, description) select * from unnest($1::text[], $2::text[], $3::text[])
         on conflict (code) do update set module = excluded.module, description = excluded.description",
    )
    .bind(&codes)
    .bind(&modules)
    .bind(&descriptions)
    .execute(&mut *tx)
    .await?;
    sqlx::query("delete from permission where code <> all($1)")
        .bind(&codes)
        .execute(&mut *tx)
        .await?;
    tx.commit().await
}

pub fn build_state(settings: Settings, db: PgPool) -> Result<AppState, String> {
    Passwords::limit(&settings);
    let storage: Arc<dyn Storage> = if settings.storage_backend == "memory" {
        Arc::new(MemoryStorage::default())
    } else {
        Arc::new(S3Storage::new(&settings)?)
    };
    let mailer: Arc<dyn Mailer> = if settings.mail_mock {
        Arc::new(MockMailer::default())
    } else {
        Arc::new(SmtpMailer::new(&settings)?)
    };
    Ok(AppState(Arc::new(Services {
        jwt: Jwt::new(&settings)?,
        accesses: Accesses::default(),
        images: Images::new(storage, &settings),
        lookups: Lookups::new(&settings),
        write_slots: WriteSlots::new(
            settings.tenant_write_max_concurrent,
            settings.database_acquisition_timeout,
        ),
        mailer,
        db,
        settings,
    })))
}

fn panicked(_: Box<dyn std::any::Any + Send + 'static>) -> Response {
    ApiError::Internal("panic".into()).into_response()
}

const EXPOSED: [&str; 5] = [
    "link",
    "x-total-count",
    "x-request-id",
    "content-disposition",
    "retry-after",
];

pub fn app(state: AppState) -> Router {
    let settings = &state.settings;
    let compression = CompressionLayer::new().compress_when(
        SizeAbove::new(256)
            .and(NotForContentType::IMAGES)
            .and(NotForContentType::const_new("text/event-stream"))
            // A PDF is compressed already (02 §17.3)
            .and(NotForContentType::const_new("application/pdf")),
    );
    let mut router = Router::new()
        .merge(auth::routes())
        .merge(users::routes())
        .merge(registers::routes())
        .merge(stock::routes())
        .merge(finance::routes())
        .merge(purchases::routes())
        .merge(sales::routes())
        .merge(service_orders::routes())
        .merge(reports::routes())
        .merge(dashboard::routes())
        .merge(util::routes())
        .merge(health::routes())
        .merge(openapi::routes())
        .fallback(http::not_found)
        .layer(DefaultBodyLimit::max(settings.max_body_bytes))
        .layer(CatchPanicLayer::custom(panicked))
        .layer(middleware::from_fn(http::detached))
        .layer(middleware::from_fn(http::requests));
    if settings.cors_enabled {
        let origins: Vec<HeaderValue> = [&settings.admin_url, &settings.web_url]
            .iter()
            .filter_map(|url| url.trim_end_matches('/').parse().ok())
            .collect();
        router = router.layer(
            CorsLayer::new()
                .allow_origin(origins)
                .allow_methods([
                    Method::GET,
                    Method::POST,
                    Method::PUT,
                    Method::PATCH,
                    Method::DELETE,
                    Method::OPTIONS,
                ])
                .allow_headers(AllowHeaders::mirror_request())
                .allow_credentials(true)
                .expose_headers(EXPOSED.map(HeaderName::from_static)),
        );
    }
    router.layer(compression).with_state(state)
}
