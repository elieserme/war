//! The sales (04 §8): the orders and their actions (quote, confirm, complete, cancel,
//! duplicate), the cart of the POS, the printed sale, and the cash sessions

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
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
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(calculate))
        .routes(routes!(quote))
        .routes(routes!(confirm))
        .routes(routes!(complete))
        .routes(routes!(cancel))
        .routes(routes!(duplicate))
        .routes(routes!(print))
        .merge(crud::routes::<SalesOrders>("/v1/sales-orders"))
        .routes(routes!(sessions))
        .routes(routes!(current))
        .routes(routes!(open))
        .routes(routes!(session))
        .routes(routes!(withdrawal))
        .routes(routes!(supply))
        .routes(routes!(summary))
        .routes(routes!(close))
}

fn base(origin: &Origin) -> String {
    format!("{}://{}", origin.scheme, origin.host)
}

/// The cart of the POS: the totals, nothing saved
#[utoipa::path(
    post,
    path = "/v1/sales-orders/calculate",
    tag = "SalesOrders",
    summary = "Os totais do carrinho, sem salvar (sales.create)",
    request_body = service::sales::SaleBody,
    responses(
        (status = 200, description = "A venda calculada", body = service::sales::SaleView),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn calculate(State(state): State<AppState>, caller: Caller, Body(body): Body<SaleBody>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::calculate(&state.db, &actor, body).await?).into_response())
}

/// draft → quote
#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/quote",
    tag = "SalesOrders",
    summary = "Rascunho vira orçamento (sales.update)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "A venda", body = service::sales::SaleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido, estoque insuficiente ou caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn quote(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::quote(&state.db, &actor, id).await?).into_response())
}

/// draft or quote → confirmed, reserving the stock
#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/confirm",
    tag = "SalesOrders",
    summary = "Confirma, reservando o estoque (sales.update)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "A venda", body = service::sales::SaleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido, estoque insuficiente ou caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn confirm(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::confirm(&state.db, &actor, id).await?).into_response())
}

/// → completed: the payments given replace the sale's
#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/complete",
    tag = "SalesOrders",
    summary = "Conclui: estoque e dinheiro; os pagamentos dados substituem os da venda (sales.complete)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::sales::CompleteRequest,
    responses(
        (status = 200, description = "A venda", body = service::sales::SaleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido, estoque insuficiente ou caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn complete(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, OptionalBody(request): OptionalBody<CompleteRequest>)
    -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::complete_sale(&state.db, &actor, id, request).await?).into_response())
}

/// → cancelled, undoing the reservation or the completion
#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/cancel",
    tag = "SalesOrders",
    summary = "Cancela, desfazendo a reserva ou a conclusão (sales.cancel)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::sales::CancelRequest,
    responses(
        (status = 200, description = "A venda", body = service::sales::SaleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido, estoque insuficiente ou caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::cancel(&state.db, &actor, id, request).await?).into_response())
}

/// A new draft with the items at the current prices
#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/duplicate",
    tag = "SalesOrders",
    summary = "Novo rascunho com os itens a preço atual (sales.create)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 201, description = "A cópia", body = service::sales::SaleView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn duplicate(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let (new, view) = sales::duplicate(&state.db, &actor, id).await?;
    Ok(created(view, &format!("{}/v1/sales-orders/{new}", base(&origin))))
}

/// The data of the printed sale
#[utoipa::path(
    get,
    path = "/v1/sales-orders/{id}/print",
    tag = "SalesOrders",
    summary = "Os dados da venda impressa (sales.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::sales::Printed),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn print(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(sales::print(&state.db, &actor, id).await?).into_response())
}

/// The sessions, newest first
#[utoipa::path(
    get,
    path = "/v1/cash-sessions",
    tag = "CashSessions",
    summary = "Caixas, do mais novo; sem read_all, só os seus",
    params(crate::openapi::PageParams, ("storeId" = Option<uuid::Uuid>, Query, description = "Da loja"), ("status" = Option<String>, Query, description = "Aberto ou fechado"), ("operatorId" = Option<uuid::Uuid>, Query, description = "Do operador (com cash_sessions.read_all)")),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::cash::CashSessionView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn sessions(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(cash::list(&state.db, &actor, &origin.params).await?, origin).into_response())
}

/// The open session of the caller in the store
#[utoipa::path(
    get,
    path = "/v1/cash-sessions/current",
    tag = "CashSessions",
    summary = "O seu caixa aberto na loja",
    params(("storeId" = Option<uuid::Uuid>, Query, description = "A loja")),
    responses(
        (status = 200, description = "O caixa aberto", body = service::cash::CashSessionView),
        (status = 404, description = "Nenhum aberto", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Sem loja", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn current(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::current(&state.db, &actor, &origin.params).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/open",
    tag = "CashSessions",
    summary = "Abre o caixa (cash_sessions.open)",
    request_body = service::cash::OpenRequest,
    responses(
        (status = 201, description = "O caixa", body = service::cash::CashSessionView),
        (status = 409, description = "Já há um aberto", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn open(State(state): State<AppState>, caller: Caller, origin: Origin, Body(request): Body<OpenRequest>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let view = cash::open(&state.db, &actor, request).await?;
    let location = format!("{}/v1/cash-sessions/{}", base(&origin), view.id);
    Ok(created(view, &location))
}

#[utoipa::path(
    get,
    path = "/v1/cash-sessions/{id}",
    tag = "CashSessions",
    summary = "Um caixa",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O caixa", body = service::cash::CashSessionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn session(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::one(&state.db, &actor, id).await?).into_response())
}

/// Sangria
#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/withdrawal",
    tag = "CashSessions",
    summary = "Sangria (cash_sessions.open)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::cash::MoveRequest,
    responses(
        (status = 200, description = "O lançamento", body = service::ledger::TransactionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn withdrawal(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<MoveRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::move_cash(&state.db, &actor, id, false, request).await?).into_response())
}

/// Suprimento
#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/supply",
    tag = "CashSessions",
    summary = "Suprimento (cash_sessions.open)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::cash::MoveRequest,
    responses(
        (status = 200, description = "O lançamento", body = service::ledger::TransactionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Caixa fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn supply(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<MoveRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::move_cash(&state.db, &actor, id, true, request).await?).into_response())
}

/// The totals by payment method and the cash expected
#[utoipa::path(
    get,
    path = "/v1/cash-sessions/{id}/summary",
    tag = "CashSessions",
    summary = "Totais por forma de pagamento e o esperado (cash_sessions.open)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O resumo", body = service::cash::Summary),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn summary(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::summary(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/close",
    tag = "CashSessions",
    summary = "Fecha com o valor contado, lançando a diferença (cash_sessions.close)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::cash::CloseRequest,
    responses(
        (status = 200, description = "O caixa", body = service::cash::CashSessionView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Já fechado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn close(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(request): Body<CloseRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(cash::close(&state.db, &actor, id, request).await?).into_response())
}
