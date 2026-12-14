use std::sync::Arc;

use axum::Router;

use crate::AppState;

pub mod cash;
pub mod charges;
pub mod orders;
pub mod print;

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .merge(orders::routes())
        .merge(cash::routes())
}
