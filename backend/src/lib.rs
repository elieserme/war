//! The Decisão API on axum and PostgreSQL: models, endpoints and JSON contract as ../docs
//! describes them.
// The futures of the handlers nest deep (axum, SeaORM and the DbConn of core/db.rs): their
// layouts need more than the default 128 levels
#![recursion_limit = "256"]

pub mod auth;
pub mod core;
pub mod dashboard;
pub mod demo;
pub mod entities;
pub mod finance;
pub mod migrations;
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
use entities::global::permission;
use sea_orm::sea_query::OnConflict;
use sea_orm::{ActiveValue::Set, ColumnTrait, EntityTrait, QueryFilter};
use tower_http::catch_panic::CatchPanicLayer;
use tower_http::cors::{AllowHeaders, CorsLayer};

use crate::core::access::Accesses;
use crate::core::audit::WriteSlots;
use crate::core::db::Db;
use crate::core::images::Images;
use crate::core::mail::{Mailer, MockMailer, SmtpMailer};
use crate::core::problem::ApiError;
use crate::core::security::{Jwt, Passwords};
use crate::core::settings::Settings;
use crate::core::storage::{MemoryStorage, S3Storage, Storage};
use crate::core::{health, http, openapi};
use crate::state::{AppState, Services};
use crate::util::lookups::Lookups;

pub async fn connect(settings: &Settings) -> Result<Db, String> {
    let mut options = sea_orm::ConnectOptions::new(settings.connect_url()?);
    options
        .max_connections(settings.database_max_connections)
        .acquire_timeout(settings.database_acquisition_timeout)
        // A ping only for a connection idle for a while, not before every statement
        .test_before_acquire_if_idle_for(std::time::Duration::from_secs(1))
        .sqlx_logging(false);
    Db::connect(options, settings.database_company_pools)
        .await
        .map_err(|e| format!("Database: {e}"))
}

/// The global tables and the schema of each company, and the catalog of permissions in step
/// with the code
pub async fn migrate(db: &Db) -> Result<(), String> {
    core::migrate::run(db)
        .await
        .map_err(|e| format!("Migrations: {e}"))?;
    sync_permissions(db)
        .await
        .map_err(|e| format!("Permissions: {e}"))
}

pub async fn sync_permissions(db: &Db) -> Result<(), sea_orm::DbErr> {
    let codes: Vec<String> = auth::catalog::PERMISSIONS
        .iter()
        .map(|p| p.0.to_string())
        .collect();
    let modules: Vec<String> = auth::catalog::PERMISSIONS
        .iter()
        .map(|p| p.1.to_string())
        .collect();
    let descriptions: Vec<String> = auth::catalog::PERMISSIONS
        .iter()
        .map(|p| p.2.to_string())
        .collect();
    let tx = db.global().await?;
    permission::Entity::insert_many(codes.iter().zip(modules).zip(descriptions).map(
        |((code, module), description)| permission::ActiveModel {
            code: Set(code.clone()),
            module: Set(module),
            description: Set(description),
        },
    ))
    .on_conflict(
        OnConflict::column(permission::Column::Code)
            .update_columns([permission::Column::Module, permission::Column::Description])
            .to_owned(),
    )
    .exec_without_returning(&*tx)
    .await?;
    permission::Entity::delete_many()
        .filter(permission::Column::Code.is_not_in(codes))
        .exec(&*tx)
        .await?;
    tx.commit().await
}

pub fn build_state(settings: Settings, db: Db) -> Result<AppState, String> {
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
        .layer(middleware::from_fn_with_state(
            settings.max_body_bytes,
            http::oversized,
        ))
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
    router.with_state(state)
}
