pub mod basic;
pub mod catalog;
pub mod partners;
pub mod products;

use std::sync::Arc;

use axum::Router;

use crate::AppState;

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .merge(basic::routes())
        .merge(catalog::routes())
        .merge(products::routes())
        .merge(partners::routes())
}
