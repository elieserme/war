//! The service orders (04 §9, §11.4): the CRUD, the parts of the order replaced, the moves of
//! the status (assign, status, approval, complete, deliver, cancel), the signatures, the
//! board and the printed order

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post, put};
use axum::Json;
use service::sales::CancelRequest;
use service::service_orders::{self, ApprovalRequest, AssignRequest, CompleteRequest, DeliverRequest, EquipmentsRequest, ItemsRequest,
    ServiceOrders, StatusRequest};

use crate::body::Body;
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Upload, path_id};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/service-orders/board", get(board))
        .route("/v1/service-orders/{id}/items", put(items))
        .route("/v1/service-orders/{id}/equipments", put(equipments))
        .route("/v1/service-orders/{id}/assign", post(assign))
        .route("/v1/service-orders/{id}/status", post(status))
        .route("/v1/service-orders/{id}/approval", post(approval))
        .route("/v1/service-orders/{id}/complete", post(complete))
        .route("/v1/service-orders/{id}/deliver", post(deliver))
        .route("/v1/service-orders/{id}/cancel", post(cancel))
        .route("/v1/service-orders/{id}/signature", put(signature))
        .route("/v1/service-orders/{id}/print", get(print))
        .merge(crud::routes::<ServiceOrders>("/v1/service-orders"))
}

/// The open orders by status, with the counts
async fn board(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::board(&state.db, &actor).await?).into_response())
}

async fn items(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<ItemsRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::replace_items(&state.db, &actor, id, r).await?).into_response())
}

async fn equipments(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<EquipmentsRequest>)
    -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::replace_equipments(&state.db, &actor, id, r).await?).into_response())
}

async fn assign(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<AssignRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::assign(&state.db, &actor, id, r).await?).into_response())
}

async fn status(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<StatusRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::move_status(&state.db, &actor, id, r).await?).into_response())
}

async fn approval(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<ApprovalRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::approval(&state.db, &actor, id, r).await?).into_response())
}

/// → completed: the parts out of the stock
async fn complete(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<CompleteRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::complete(&state.db, &actor, id, r).await?).into_response())
}

/// → delivered: the money in
async fn deliver(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<DeliverRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::deliver(&state.db, &actor, id, r).await?).into_response())
}

async fn cancel(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::cancel(&state.db, &actor, id, r).await?).into_response())
}

/// The customer's or the technician's signature (`kind`), as a multipart image
async fn signature(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let kind = upload.fields.get("kind").map(String::as_str);
    Ok(Json(service_orders::sign(&state.db, &actor, id, kind, upload.file).await?).into_response())
}

async fn print(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::print(&state.db, &actor, id).await?).into_response())
}
