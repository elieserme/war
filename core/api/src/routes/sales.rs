//! The sales (04 §8): the orders and their actions (quote, confirm, complete, cancel,
//! duplicate), the cart of the POS, the printed sale, and the cash sessions

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post};
use axum::Json;
use service::cash::{self, CloseRequest, MoveRequest, OpenRequest};
use service::sales::{self, CancelRequest, CompleteRequest, SaleBody, SalesOrders};

use crate::body::{Body, OptionalBody};
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::{Paged, created};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/sales-orders/calculate", post(calculate))
        .route("/v1/sales-orders/{id}/quote", post(quote))
        .route("/v1/sales-orders/{id}/confirm", post(confirm))
        .route("/v1/sales-orders/{id}/complete", post(complete))
        .route("/v1/sales-orders/{id}/cancel", post(cancel))
        .route("/v1/sales-orders/{id}/duplicate", post(duplicate))
        .route("/v1/sales-orders/{id}/print", get(print))
        .merge(crud::routes::<SalesOrders>("/v1/sales-orders"))
        .route("/v1/cash-sessions", get(sessions))
        .route("/v1/cash-sessions/current", get(current))
        .route("/v1/cash-sessions/open", post(open))
        .route("/v1/cash-sessions/{id}", get(session))
        .route("/v1/cash-sessions/{id}/withdrawal", post(withdrawal))
        .route("/v1/cash-sessions/{id}/supply", post(supply))
        .route("/v1/cash-sessions/{id}/summary", get(summary))
        .route("/v1/cash-sessions/{id}/close", post(close))
}

fn base(origin: &Origin) -> String {
    format!("{}://{}", origin.scheme, origin.host)
}

/// The cart of the POS: the totals, nothing saved
async fn calculate(State(state): State<AppState>, caller: Caller, Body(body): Body<SaleBody>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::calculate(&state.db, &actor, body).await?).into_response())
}

/// draft → quote
async fn quote(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::quote(&state.db, &actor, id).await?).into_response())
}

/// draft or quote → confirmed, reserving the stock
async fn confirm(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::confirm(&state.db, &actor, id).await?).into_response())
}

/// → completed: the payments given replace the sale's
async fn complete(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, OptionalBody(request): OptionalBody<CompleteRequest>)
    -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::complete_sale(&state.db, &actor, id, request).await?).into_response())
}

/// → cancelled, undoing the reservation or the completion
async fn cancel(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::cancel(&state.db, &actor, id, request).await?).into_response())
}

/// A new draft with the items at the current prices
async fn duplicate(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let (new, view) = sales::duplicate(&state.db, &actor, id).await?;
    Ok(created(view, &format!("{}/v1/sales-orders/{new}", base(&origin))))
}

/// The data of the printed sale
async fn print(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::print(&state.db, &actor, id).await?).into_response())
}

/// The sessions, newest first
async fn sessions(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(cash::list(&state.db, &actor, &origin.params).await?, origin).into_response())
}

/// The open session of the caller in the store
async fn current(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::current(&state.db, &actor, &origin.params).await?).into_response())
}

async fn open(State(state): State<AppState>, caller: Caller, origin: Origin, Body(request): Body<OpenRequest>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let view = cash::open(&state.db, &actor, request).await?;
    let location = format!("{}/v1/cash-sessions/{}", base(&origin), view.id);
    Ok(created(view, &location))
}

async fn session(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::one(&state.db, &actor, id).await?).into_response())
}

/// Sangria
async fn withdrawal(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<MoveRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::move_cash(&state.db, &actor, id, false, request).await?).into_response())
}

/// Suprimento
async fn supply(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<MoveRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::move_cash(&state.db, &actor, id, true, request).await?).into_response())
}

/// The totals by payment method and the cash expected
async fn summary(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::summary(&state.db, &actor, id).await?).into_response())
}

async fn close(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CloseRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::close(&state.db, &actor, id, request).await?).into_response())
}
