//! `/v1/stock` (04 §6): balances, movements, manual adjustments and their reversal, the
//! transfers between warehouses; `/v1/inventory-counts`; and the stock and the kardex of a
//! product

use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post, put};
use axum::Json;
use service::stock::{self, Adjustment};
use service::stock_documents::{self as documents, Counts, Inventories, Transfers};

use crate::body::Body;
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::Paged;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/stock/balances", get(balances))
        .route("/v1/stock/movements", get(movements))
        .route("/v1/stock/adjustments", post(adjust))
        .route("/v1/stock/movements/{id}/reverse", post(reverse))
        .route("/v1/stock/transfers/{id}/complete", post(complete_transfer))
        .route("/v1/stock/transfers/{id}/cancel", post(cancel_transfer))
        .merge(crud::routes::<Transfers>("/v1/stock/transfers"))
        .route("/v1/inventory-counts/{id}/start", post(start_count))
        .route("/v1/inventory-counts/{id}/items", put(count_items))
        .route("/v1/inventory-counts/{id}/close", post(close_count))
        .route("/v1/inventory-counts/{id}/cancel", post(cancel_count))
        .merge(crud::routes::<Inventories>("/v1/inventory-counts"))
        .route("/v1/products/{id}/stock", get(product_stock))
        .route("/v1/products/{id}/movements", get(product_movements))
}

/// The balance of each product in each warehouse, by product name
async fn balances(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::list_balances(&state.db, &actor, &origin.params).await?, origin).into_response())
}

/// The movements, newest first
async fn movements(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::list_movements(&state.db, &actor, &origin.params).await?, origin).into_response())
}

async fn adjust(State(state): State<AppState>, caller: Caller, Body(adjustment): Body<Adjustment>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok((StatusCode::CREATED, Json(stock::adjust(&state.db, &actor, adjustment).await?)).into_response())
}

/// Reverses a manual movement with the opposite one, once
async fn reverse(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(stock::reverse(&state.db, &actor, id).await?).into_response())
}

async fn complete_transfer(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::complete_transfer(&state.db, &actor, id).await?).into_response())
}

async fn cancel_transfer(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::cancel_transfer(&state.db, &actor, id).await?).into_response())
}

async fn start_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::start_count(&state.db, &actor, id).await?).into_response())
}

/// The counts of the products; the body is checked before the action
async fn count_items(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(counts): Body<Counts>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let id = path_id(&id)?;
    Ok(Json(documents::count(&state.db, &actor, id, counts).await?).into_response())
}

async fn close_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::close_count(&state.db, &actor, id).await?).into_response())
}

async fn cancel_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::cancel_count(&state.db, &actor, id).await?).into_response())
}

/// The balance of the product in each warehouse
async fn product_stock(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(stock::product_stock(&state.db, &actor, id).await?).into_response())
}

/// The kardex: the movements of the product, newest first
async fn product_movements(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::product_movements(&state.db, &actor, id, &origin.params).await?, origin).into_response())
}
