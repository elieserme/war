//! The purchases (04 §7): orders to suppliers (send, cancel, receive) and receipts of goods
//! (confirm, cancel)

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::routing::post;
use axum::Json;
use service::purchases::{self, CancelRequest, Orders, Receipts};

use crate::body::Body;
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::created;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/purchase-orders/{id}/send", post(send))
        .route("/v1/purchase-orders/{id}/cancel", post(cancel_order))
        .route("/v1/purchase-orders/{id}/receive", post(receive))
        .merge(crud::routes::<Orders>("/v1/purchase-orders"))
        .route("/v1/purchase-receipts/{id}/confirm", post(confirm))
        .route("/v1/purchase-receipts/{id}/cancel", post(cancel_receipt))
        .merge(crud::routes::<Receipts>("/v1/purchase-receipts"))
}

/// draft → sent
async fn send(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::send_order(&state.db, &actor, id).await?).into_response())
}

/// Only a draft or sent order
async fn cancel_order(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::cancel_order(&state.db, &actor, id, request).await?).into_response())
}

/// A draft receipt of what is still to be received (201, at its own URL)
async fn receive(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let (receipt, view) = purchases::receive_order(&state.db, &actor, id).await?;
    Ok(created(view, &format!("{}://{}/v1/purchase-receipts/{receipt}", origin.scheme, origin.host)))
}

/// Moves the stock in, the costs, the order and the payable: draft → confirmed
async fn confirm(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::confirm_receipt(&state.db, &actor, id).await?).into_response())
}

/// A confirmed receipt takes its goods back out and its payable is cancelled
async fn cancel_receipt(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::cancel_receipt(&state.db, &actor, id).await?).into_response())
}
