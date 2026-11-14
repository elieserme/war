//! `/v1/stock` (04 §6): balances, movements, manual adjustments and their reversal, the
//! transfers between warehouses; `/v1/inventory-counts`; and the stock and the kardex of a
//! product

use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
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
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(balances))
        .routes(routes!(movements))
        .routes(routes!(adjust))
        .routes(routes!(reverse))
        .routes(routes!(complete_transfer))
        .routes(routes!(cancel_transfer))
        .merge(crud::routes::<Transfers>("/v1/stock/transfers"))
        .routes(routes!(start_count))
        .routes(routes!(count_items))
        .routes(routes!(close_count))
        .routes(routes!(cancel_count))
        .merge(crud::routes::<Inventories>("/v1/inventory-counts"))
        .routes(routes!(product_stock))
        .routes(routes!(product_movements))
}

/// The balance of each product in each warehouse, by product name
#[utoipa::path(
    get,
    path = "/v1/stock/balances",
    tag = "Stock",
    summary = "Saldos, por nome do produto (stock.read)",
    params(crate::openapi::PageParams, ("q" = Option<String>, Query, description = "Busca por texto"), ("warehouseId" = Option<uuid::Uuid>, Query, description = "Do depósito"), ("storeId" = Option<uuid::Uuid>, Query, description = "Dos depósitos da loja"), ("productId" = Option<uuid::Uuid>, Query, description = "Do produto"), ("categoryId" = Option<uuid::Uuid>, Query, description = "Da categoria e das subcategorias"), ("belowMin" = Option<bool>, Query, description = "Abaixo do estoque mínimo"), ("nonZero" = Option<bool>, Query, description = "Com saldo")),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::stock::BalanceView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn balances(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::list_balances(&state.db, &actor, &origin.params).await?, origin).into_response())
}

/// The movements, newest first
#[utoipa::path(
    get,
    path = "/v1/stock/movements",
    tag = "Stock",
    summary = "Movimentos, do mais novo (stock.read)",
    params(crate::openapi::PageParams, ("productId" = Option<uuid::Uuid>, Query, description = "Do produto"), ("warehouseId" = Option<uuid::Uuid>, Query, description = "Do depósito"), ("reason" = Option<String>, Query, description = "initial, purchase, sale, adjustment, transfer_in, inventory, loss, reversal ..."), ("direction" = Option<String>, Query, description = "Entrada ou saída"), ("sourceType" = Option<String>, Query, description = "manual, stock_transfer, inventory_count ..."), ("sourceId" = Option<uuid::Uuid>, Query, description = "Do documento"), ("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Desde o dia"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Até o dia")),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::stock::MovementView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn movements(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::list_movements(&state.db, &actor, &origin.params).await?, origin).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/stock/adjustments",
    tag = "Stock",
    summary = "Ajuste manual (stock.adjust)",
    request_body = service::stock::Adjustment,
    responses(
        (status = 201, description = "Os movimentos", body = service::stock::Adjusted),
        (status = 409, description = "Estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn adjust(State(state): State<AppState>, caller: Caller, Body(adjustment): Body<Adjustment>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok((StatusCode::CREATED, Json(stock::adjust(&state.db, &actor, adjustment).await?)).into_response())
}

/// Reverses a manual movement with the opposite one, once
#[utoipa::path(
    post,
    path = "/v1/stock/movements/{id}/reverse",
    tag = "Stock",
    summary = "Estorna um movimento manual (stock.adjust)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O estorno", body = service::stock::MovementView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Não estornável, já estornado ou sem saldo", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn reverse(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(stock::reverse(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/stock/transfers/{id}/complete",
    tag = "StockTransfers",
    summary = "Conclui: move o estoque (stock.transfer)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::TransferView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn complete_transfer(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::complete_transfer(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/stock/transfers/{id}/cancel",
    tag = "StockTransfers",
    summary = "Cancela o rascunho (stock.transfer)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::TransferView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel_transfer(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::cancel_transfer(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/start",
    tag = "InventoryCounts",
    summary = "Inicia: fotografa os saldos (stock.inventory)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::InventoryView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn start_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::start_count(&state.db, &actor, id).await?).into_response())
}

/// The counts of the products; the body is checked before the action
#[utoipa::path(
    put,
    path = "/v1/inventory-counts/{id}/items",
    tag = "InventoryCounts",
    summary = "Registra as contagens (stock.inventory)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::stock_documents::Counts,
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::InventoryView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn count_items(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(counts): Body<Counts>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let id = path_id(&id)?;
    Ok(Json(documents::count(&state.db, &actor, id, counts).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/close",
    tag = "InventoryCounts",
    summary = "Fecha: ajusta as diferenças (stock.inventory)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::InventoryView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn close_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::close_count(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/cancel",
    tag = "InventoryCounts",
    summary = "Cancela (stock.inventory)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::stock_documents::InventoryView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status inválido ou estoque insuficiente", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel_count(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(documents::cancel_count(&state.db, &actor, id).await?).into_response())
}

/// The balance of the product in each warehouse
#[utoipa::path(
    get,
    path = "/v1/products/{id}/stock",
    tag = "Products",
    summary = "Saldo do produto em cada depósito (stock.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "Os saldos", body = [service::stock::BalanceView]),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn product_stock(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(stock::product_stock(&state.db, &actor, id).await?).into_response())
}

/// The kardex: the movements of the product, newest first
#[utoipa::path(
    get,
    path = "/v1/products/{id}/movements",
    tag = "Products",
    summary = "Kardex do produto (stock.read)",
    params(crate::openapi::PageParams, ("warehouseId" = Option<uuid::Uuid>, Query, description = "Do depósito"), ("reason" = Option<String>, Query, description = "Do motivo"), ("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Desde o dia"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Até o dia"), ("id" = uuid::Uuid, Path)),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::stock::MovementView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn product_movements(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(stock::product_movements(&state.db, &actor, id, &origin.params).await?, origin).into_response())
}
