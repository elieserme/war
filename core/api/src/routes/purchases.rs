//! The purchases (04 §7): orders to suppliers (send, cancel, receive) and receipts of goods
//! (confirm, cancel)

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::purchases::{self, CancelRequest, Orders, Receipts};

use crate::body::Body;
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::created;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(send))
        .routes(routes!(cancel_order))
        .routes(routes!(receive))
        .merge(crud::routes::<Orders>("/v1/purchase-orders"))
        .routes(routes!(confirm))
        .routes(routes!(cancel_receipt))
        .merge(crud::routes::<Receipts>("/v1/purchase-receipts"))
}

/// draft → sent
#[utoipa::path(
    post,
    path = "/v1/purchase-orders/{id}/send",
    tag = "PurchaseOrders",
    summary = "Envia o rascunho (purchase_orders.approve)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::purchases::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn send(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::send_order(&state.db, &actor, id).await?).into_response())
}

/// Only a draft or sent order
#[utoipa::path(
    post,
    path = "/v1/purchase-orders/{id}/cancel",
    tag = "PurchaseOrders",
    summary = "Cancela sem recebimentos (purchase_orders.approve)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::purchases::CancelRequest,
    responses(
        (status = 200, description = "O documento", body = service::purchases::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel_order(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::cancel_order(&state.db, &actor, id, request).await?).into_response())
}

/// A draft receipt of what is still to be received (201, at its own URL)
#[utoipa::path(
    post,
    path = "/v1/purchase-orders/{id}/receive",
    tag = "PurchaseOrders",
    summary = "Rascunho de recebimento do que falta (purchase_receipts.create)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 201, description = "O recebimento", body = service::purchases::ReceiptView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn receive(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let (receipt, view) = purchases::receive_order(&state.db, &actor, id).await?;
    Ok(created(view, &format!("{}://{}/v1/purchase-receipts/{receipt}", origin.scheme, origin.host)))
}

/// Moves the stock in, the costs, the order and the payable: draft → confirmed
#[utoipa::path(
    post,
    path = "/v1/purchase-receipts/{id}/confirm",
    tag = "PurchaseReceipts",
    summary = "Confirma: estoque, custos, pedido e conta a pagar (purchase_receipts.confirm)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::purchases::ReceiptView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn confirm(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::confirm_receipt(&state.db, &actor, id).await?).into_response())
}

/// A confirmed receipt takes its goods back out and its payable is cancelled
#[utoipa::path(
    post,
    path = "/v1/purchase-receipts/{id}/cancel",
    tag = "PurchaseReceipts",
    summary = "Cancela, estornando o confirmado (purchase_receipts.confirm)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::purchases::ReceiptView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel_receipt(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(purchases::cancel_receipt(&state.db, &actor, id).await?).into_response())
}
