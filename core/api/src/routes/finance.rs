//! The finance (04 §10): cost centers, accounts and their statement, the chart of accounts,
//! titles and their installments (the agenda, settlements), the entries of the accounts and
//! the transfers between accounts

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post};
use axum::Json;
use service::finance::{self, Accounts, CancelRequest, CostCenters, FinancialCategories, FinancialTransfers, Titles};
use service::ledger::{self, Entry, ReverseRequest, SettleBatch, SettleRequest};

use crate::body::{Body, OptionalBody};
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::{Paged, created};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .merge(crud::routes::<CostCenters>("/v1/cost-centers"))
        .route("/v1/financial-accounts/{id}/statement", get(statement))
        .merge(crud::routes::<Accounts>("/v1/financial-accounts"))
        .route("/v1/financial-categories/tree", get(category_tree))
        .merge(crud::routes::<FinancialCategories>("/v1/financial-categories"))
        .route("/v1/financial-titles/{id}/cancel", post(cancel_title))
        .merge(crud::routes::<Titles>("/v1/financial-titles"))
        .route("/v1/financial-installments", get(installments))
        .route("/v1/financial-installments/settle-batch", post(settle_batch))
        .route("/v1/financial-installments/{id}", get(installment))
        .route("/v1/financial-installments/{id}/settle", post(settle))
        .route("/v1/financial-transactions", get(transactions).post(create_transaction))
        .route("/v1/financial-transactions/{id}", get(transaction))
        .route("/v1/financial-transactions/{id}/reverse", post(reverse))
        .merge(crud::routes::<FinancialTransfers>("/v1/financial-transfers"))
}

/// Every category, as a tree ordered by code and name
async fn category_tree(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(finance::category_tree(&state.db, &actor).await?).into_response())
}

/// The statement of the days (the last 30 by default)
async fn statement(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::statement(&state.db, &actor, id, &origin.params).await?).into_response())
}

/// Cancels a manual title, only without settlements
async fn cancel_title(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let id = path_id(&id)?;
    Ok(Json(finance::cancel_title(&state.db, &actor, id, request).await?).into_response())
}

/// The installments by due date
async fn installments(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(ledger::list_installments(&state.db, &actor, &origin.params).await?, origin).into_response())
}

async fn installment(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::one_installment(&state.db, &actor, id).await?).into_response())
}

async fn settle(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<SettleRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::settle_one(&state.db, &actor, id, request).await?).into_response())
}

/// Every item in the same account, method and date; all or none
async fn settle_batch(State(state): State<AppState>, caller: Caller, Body(batch): Body<SettleBatch>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::settle_batch(&state.db, &actor, batch).await?).into_response())
}

/// The entries, newest first
async fn transactions(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(ledger::list_transactions(&state.db, &actor, &origin.params).await?, origin).into_response())
}

async fn transaction(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::one_transaction(&state.db, &actor, id).await?).into_response())
}

/// An income or expense paid on the spot
async fn create_transaction(State(state): State<AppState>, caller: Caller, origin: Origin, Body(entry): Body<Entry>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let view = ledger::create_transaction(&state.db, &actor, entry).await?;
    let location = format!("{}/{}", origin.url().trim_end_matches('/'), view.id);
    Ok(created(view, &location))
}

async fn reverse(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, OptionalBody(request): OptionalBody<ReverseRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::reverse_transaction(&state.db, &actor, id, request).await?).into_response())
}
