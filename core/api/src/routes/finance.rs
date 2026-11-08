//! The finance (04 §10): cost centers, accounts and their statement, the chart of accounts,
//! titles and their installments (the agenda, settlements), the entries of the accounts and
//! the transfers between accounts

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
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
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .merge(crud::routes::<CostCenters>("/v1/cost-centers"))
        .routes(routes!(statement))
        .merge(crud::routes::<Accounts>("/v1/financial-accounts"))
        .routes(routes!(category_tree))
        .merge(crud::routes::<FinancialCategories>("/v1/financial-categories"))
        .routes(routes!(cancel_title))
        .merge(crud::routes::<Titles>("/v1/financial-titles"))
        .routes(routes!(installments))
        .routes(routes!(settle_batch))
        .routes(routes!(installment))
        .routes(routes!(settle))
        .routes(routes!(transactions, create_transaction))
        .routes(routes!(transaction))
        .routes(routes!(reverse))
        .merge(crud::routes::<FinancialTransfers>("/v1/financial-transfers"))
}

/// Every category, as a tree ordered by code and name
#[utoipa::path(
    get,
    path = "/v1/financial-categories/tree",
    tag = "FinancialCategorys",
    summary = "O plano de contas (financial_categories.read)",
    responses(
        (status = 200, description = "As raízes, com os filhos", body = [crate::openapi::FinancialCategoryNode]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn category_tree(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(finance::category_tree(&state.db, &actor).await?).into_response())
}

/// The statement of the days (the last 30 by default)
#[utoipa::path(
    get,
    path = "/v1/financial-accounts/{id}/statement",
    tag = "FinancialAccounts",
    summary = "Extrato da conta (financial_transactions.read)",
    params(("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Desde o dia (30 dias antes do fim)"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Até o dia (hoje)"), ("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O extrato", body = service::ledger::Statement),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Datas inválidas", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn statement(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::statement(&state.db, &actor, id, &origin.params).await?).into_response())
}

/// Cancels a manual title, only without settlements
#[utoipa::path(
    post,
    path = "/v1/financial-titles/{id}/cancel",
    tag = "FinancialTitles",
    summary = "Cancela o título sem baixas (financial_titles.cancel)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::finance::CancelRequest,
    responses(
        (status = 200, description = "O título", body = service::finance::TitleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido, com baixas ou de um documento", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Sem motivo", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel_title(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let id = path_id(&id)?;
    Ok(Json(finance::cancel_title(&state.db, &actor, id, request).await?).into_response())
}

/// The installments by due date
#[utoipa::path(
    get,
    path = "/v1/financial-installments",
    tag = "FinancialInstallments",
    summary = "Agenda das parcelas, por vencimento (financial_titles.read)",
    params(crate::openapi::PageParams, ("q" = Option<String>, Query, description = "Busca por texto"), ("kind" = Option<String>, Query, description = "A receber ou a pagar"), ("status" = Option<String>, Query, description = "open, partial, paid ou cancelled"), ("partnerId" = Option<uuid::Uuid>, Query, description = "Do parceiro"), ("categoryId" = Option<uuid::Uuid>, Query, description = "Da categoria"), ("dueFrom" = Option<chrono::NaiveDate>, Query, description = "Vence desde"), ("dueTo" = Option<chrono::NaiveDate>, Query, description = "Vence até"), ("overdue" = Option<bool>, Query, description = "Vencidas em aberto"), ("sourceType" = Option<String>, Query, description = "manual, sales_order, purchase_receipt ...")),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::ledger::AgendaView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn installments(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(ledger::list_installments(&state.db, &actor, &origin.params).await?, origin).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-installments/{id}",
    tag = "FinancialInstallments",
    summary = "Uma parcela (financial_titles.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "A parcela", body = service::ledger::AgendaView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn installment(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::one_installment(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/financial-installments/{id}/settle",
    tag = "FinancialInstallments",
    summary = "Baixa a parcela (financial_titles.settle)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::ledger::SettleRequest,
    responses(
        (status = 200, description = "A parcela", body = service::ledger::AgendaView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn settle(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<SettleRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::settle_one(&state.db, &actor, id, request).await?).into_response())
}

/// Every item in the same account, method and date; all or none
#[utoipa::path(
    post,
    path = "/v1/financial-installments/settle-batch",
    tag = "FinancialInstallments",
    summary = "Baixa várias parcelas, todas ou nenhuma (financial_titles.settle)",
    request_body = service::ledger::SettleBatch,
    responses(
        (status = 200, description = "As parcelas", body = [service::ledger::AgendaView]),
        (status = 409, description = "Status inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn settle_batch(State(state): State<AppState>, caller: Caller, Body(batch): Body<SettleBatch>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::settle_batch(&state.db, &actor, batch).await?).into_response())
}

/// The entries, newest first
#[utoipa::path(
    get,
    path = "/v1/financial-transactions",
    tag = "FinancialTransactions",
    summary = "Lançamentos, do mais novo (financial_transactions.read)",
    params(crate::openapi::PageParams, ("accountId" = Option<uuid::Uuid>, Query, description = "Da conta"), ("direction" = Option<String>, Query, description = "Crédito ou débito"), ("kind" = Option<String>, Query, description = "manual, settlement, transfer, reversal, cash_* ..."), ("categoryId" = Option<uuid::Uuid>, Query, description = "Da categoria"), ("cashSessionId" = Option<uuid::Uuid>, Query, description = "Do caixa"), ("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Desde o dia"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Até o dia")),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::ledger::TransactionView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn transactions(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(ledger::list_transactions(&state.db, &actor, &origin.params).await?, origin).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-transactions/{id}",
    tag = "FinancialTransactions",
    summary = "Um lançamento (financial_transactions.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O lançamento", body = service::ledger::TransactionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn transaction(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::one_transaction(&state.db, &actor, id).await?).into_response())
}

/// An income or expense paid on the spot
#[utoipa::path(
    post,
    path = "/v1/financial-transactions",
    tag = "FinancialTransactions",
    summary = "Receita ou despesa à vista (financial_transactions.create)",
    request_body = service::ledger::Entry,
    responses(
        (status = 201, description = "O lançamento", body = service::ledger::TransactionView),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn create_transaction(State(state): State<AppState>, caller: Caller, origin: Origin, Body(entry): Body<Entry>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let view = ledger::create_transaction(&state.db, &actor, entry).await?;
    let location = format!("{}/{}", origin.url().trim_end_matches('/'), view.id);
    Ok(created(view, &location))
}

#[utoipa::path(
    post,
    path = "/v1/financial-transactions/{id}/reverse",
    tag = "FinancialTransactions",
    summary = "Estorna o lançamento (financial_transactions.reverse)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::ledger::ReverseRequest,
    responses(
        (status = 200, description = "O estorno", body = service::ledger::TransactionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Não estornável ou já estornado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn reverse(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, OptionalBody(request): OptionalBody<ReverseRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(ledger::reverse_transaction(&state.db, &actor, id, request).await?).into_response())
}
