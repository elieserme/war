use std::sync::Arc;

use axum::Router;

use crate::AppState;

pub mod accounts;
pub mod service;
pub mod titles;

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .merge(accounts::routes())
        .merge(titles::routes())
}
