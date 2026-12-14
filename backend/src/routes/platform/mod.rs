pub mod admin;
pub mod commerce;
pub mod session;

use std::sync::Arc;

use axum::Router;

use crate::AppState;

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .merge(session::router())
        .merge(admin::router())
        .merge(commerce::router())
}
