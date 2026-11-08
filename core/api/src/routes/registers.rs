//! The registers (03 §5–6) on the generic CRUD: `/v1/stores`, `/v1/units`, `/v1/brands`
//! (with their models), `/v1/colors` and `/v1/warehouses`

use axum::Router;
use service::registers::{Brands, Colors, Stores, Units, Warehouses};

use crate::crud;
use crate::state::AppState;

pub fn routes() -> Router<AppState> {
    Router::new()
        .merge(crud::routes::<Stores>("/v1/stores"))
        .merge(crud::routes::<Units>("/v1/units"))
        .merge(crud::routes::<Brands>("/v1/brands"))
        .merge(crud::routes::<Colors>("/v1/colors"))
        .merge(crud::routes::<Warehouses>("/v1/warehouses"))
}
