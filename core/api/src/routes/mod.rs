//! The router: every route with the prefix of its version (`/v1/...`), the health checks,
//! and the layers of docs/02-api.md §3 (request id, panics → 500, gzip, CORS, body limit,
//! the empty error answers as problem+json).

mod auth;
mod finance;
mod health;
mod products;
mod purchases;
mod registers;
mod dashboard;
pub mod docs;
mod reports;
mod sales;
mod service_orders;
mod stock;
mod users;
mod utils;
pub mod middleware;

use axum::Router;
use axum::http::{Method, header};
use tower_http::catch_panic::CatchPanicLayer;
use tower_http::compression::predicate::{NotForContentType, Predicate, SizeAbove};
use tower_http::compression::{CompressionLayer, CompressionLevel};
use tower_http::cors::{AllowOrigin, CorsLayer};
use tower_http::limit::RequestBodyLimitLayer;

use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

/// Every route of the API with its document, without the state
fn tree() -> OpenApiRouter<AppState> {
    OpenApiRouter::with_openapi(crate::openapi::base())
        .routes(utoipa_axum::routes!(health::health))
        .routes(utoipa_axum::routes!(health::live))
        .routes(utoipa_axum::routes!(health::ready))
        .merge(auth::routes())
        .merge(users::routes())
        .merge(registers::routes())
        .merge(products::routes())
        .merge(stock::routes())
        .merge(finance::routes())
        .merge(purchases::routes())
        .merge(dashboard::routes())
        .merge(reports::routes())
        .merge(sales::routes())
        .merge(service_orders::routes())
        .merge(utils::routes())
}

/// The OpenAPI document of the routes (02 §15)
pub fn openapi() -> utoipa::openapi::OpenApi {
    tree().into_openapi()
}

pub fn router(state: AppState) -> Router {
    let settings = state.settings.clone();
    let (routes, api) = tree().split_for_parts();
    let mut app = routes
        .merge(docs::routes(crate::openapi::to_json(&api)))
        .fallback(docs::not_found)
        .with_state(state)
        .layer(axum::extract::DefaultBodyLimit::disable())
        .layer(RequestBodyLimitLayer::new(settings.max_body_bytes));
    if settings.cors_enabled {
        let origins = [settings.admin_url.parse(), settings.web_url.parse()].into_iter().flatten().collect::<Vec<_>>();
        app = app.layer(
            CorsLayer::new()
                .allow_origin(AllowOrigin::list(origins))
                .allow_methods([Method::GET, Method::POST, Method::PUT, Method::PATCH, Method::DELETE, Method::OPTIONS])
                .allow_headers(tower_http::cors::AllowHeaders::mirror_request())
                .allow_credentials(true)
                .expose_headers([
                    header::LINK,
                    header::HeaderName::from_static("x-total-count"),
                    header::HeaderName::from_static("x-request-id"),
                    header::CONTENT_DISPOSITION,
                    header::RETRY_AFTER,
                ]),
        );
    }
    app.layer(axum::middleware::from_fn(middleware::problems))
        .layer(compression())
        .layer(CatchPanicLayer::custom(middleware::panicked))
        .layer(axum::middleware::from_fn(middleware::request_id))
}

/// gzip when the client asks for it, as the Go API (02 §3): the fastest level, since the
/// default one costs a good part of the CPU of a read; from 1 KiB, since below it the
/// Huffman tables cost more than the bytes saved; never a PDF or an image, which are
/// compressed already
fn compression() -> CompressionLayer<impl Predicate> {
    CompressionLayer::new()
        .gzip(true)
        .no_br()
        .no_deflate()
        .no_zstd()
        .quality(CompressionLevel::Fastest)
        .compress_when(
            SizeAbove::new(1024)
                .and(NotForContentType::const_new("application/pdf"))
                .and(NotForContentType::IMAGES)
                .and(NotForContentType::SSE)
                .and(NotForContentType::GRPC),
        )
}
