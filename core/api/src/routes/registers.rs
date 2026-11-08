//! The registers (03 §5–8) on the generic CRUD: `/v1/stores`, `/v1/units`, `/v1/brands`
//! (with their models), `/v1/colors`, `/v1/warehouses`, `/v1/product-categories` (and its
//! tree), `/v1/payment-methods` and `/v1/payment-terms`

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use axum::Json;
use service::categories::{self, Categories};
use service::partners::{self, Partners};
use service::payments::{PaymentMethods, PaymentTerms};
use service::registers::{Brands, Colors, Stores, Units, Warehouses};

use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .merge(crud::routes::<Stores>("/v1/stores"))
        .merge(crud::routes::<Units>("/v1/units"))
        .merge(crud::routes::<Brands>("/v1/brands"))
        .merge(crud::routes::<Colors>("/v1/colors"))
        .merge(crud::routes::<Warehouses>("/v1/warehouses"))
        .route("/v1/product-categories/tree", get(category_tree))
        .merge(crud::routes::<Categories>("/v1/product-categories"))
        .merge(crud::routes::<PaymentMethods>("/v1/payment-methods"))
        .merge(crud::routes::<PaymentTerms>("/v1/payment-terms"))
        .route("/v1/partners/lookup", get(partner_lookup))
        .route("/v1/partners/{id}/summary", get(partner_summary))
        .merge(crud::routes::<Partners>("/v1/partners"))
}

/// The partner of a CPF or CNPJ (`?document=`), with or without punctuation
async fn partner_lookup(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let document = origin.params.iter().find(|(k, _)| k == "document").map(|(_, v)| v.as_str());
    Ok(Json(partners::lookup(&state.db, &actor, document).await?).into_response())
}

async fn partner_summary(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(partners::summary(&state.db, &actor, id).await?).into_response())
}

/// Every category, as a tree ordered by sortOrder and name
async fn category_tree(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(categories::category_tree(&state.db, &actor).await?).into_response())
}
