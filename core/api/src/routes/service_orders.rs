//! The service orders (04 §9, §11.4): the CRUD, the parts of the order replaced, the moves of
//! the status (assign, status, approval, complete, deliver, cancel), the signatures, the
//! board and the printed order

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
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
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(board))
        .routes(routes!(items))
        .routes(routes!(equipments))
        .routes(routes!(assign))
        .routes(routes!(status))
        .routes(routes!(approval))
        .routes(routes!(complete))
        .routes(routes!(deliver))
        .routes(routes!(cancel))
        .routes(routes!(signature))
        .routes(routes!(print))
        .merge(crud::routes::<ServiceOrders>("/v1/service-orders"))
}

/// The open orders by status, with the counts
#[utoipa::path(
    get,
    path = "/v1/service-orders/board",
    tag = "ServiceOrders",
    summary = "As OS em aberto por status, com as contagens (service_orders.read)",
    responses(
        (status = 200, description = "As colunas", body = [service::service_orders::BoardColumn]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn board(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::board(&state.db, &actor).await?).into_response())
}

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/items",
    tag = "ServiceOrders",
    summary = "Troca os itens; a reserva acompanha (service_orders.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::ItemsRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn items(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<ItemsRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::replace_items(&state.db, &actor, id, r).await?).into_response())
}

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/equipments",
    tag = "ServiceOrders",
    summary = "Troca os equipamentos (service_orders.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::EquipmentsRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn equipments(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<EquipmentsRequest>)
    -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::replace_equipments(&state.db, &actor, id, r).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/assign",
    tag = "ServiceOrders",
    summary = "Atribui o técnico (service_orders.assign)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::AssignRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn assign(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<AssignRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::assign(&state.db, &actor, id, r).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/status",
    tag = "ServiceOrders",
    summary = "Move o status; em in_progress as peças são reservadas (service_orders.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::StatusRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn status(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<StatusRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::move_status(&state.db, &actor, id, r).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/approval",
    tag = "ServiceOrders",
    summary = "A resposta do cliente ao orçamento (service_orders.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::ApprovalRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn approval(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<ApprovalRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::approval(&state.db, &actor, id, r).await?).into_response())
}

/// → completed: the parts out of the stock
#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/complete",
    tag = "ServiceOrders",
    summary = "Conclui: as peças saem do estoque (service_orders.complete)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::CompleteRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn complete(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<CompleteRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::complete(&state.db, &actor, id, r).await?).into_response())
}

/// → delivered: the money in
#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/deliver",
    tag = "ServiceOrders",
    summary = "Entrega com os pagamentos ou a condição de pagamento (service_orders.complete)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::service_orders::DeliverRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn deliver(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<DeliverRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::deliver(&state.db, &actor, id, r).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/cancel",
    tag = "ServiceOrders",
    summary = "Cancela, devolvendo as peças (service_orders.cancel)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::sales::CancelRequest,
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cancel(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<CancelRequest>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::cancel(&state.db, &actor, id, r).await?).into_response())
}

/// The customer's or the technician's signature (`kind`), as a multipart image
#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/signature",
    tag = "ServiceOrders",
    summary = "A assinatura do cliente ou do técnico (service_orders.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body(content = crate::openapi::SignatureUpload, content_type = "multipart/form-data"),
    responses(
        (status = 200, description = "A OS", body = service::service_orders::OrderView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Status ou transição inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn signature(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let kind = upload.fields.get("kind").map(String::as_str);
    Ok(Json(service_orders::sign(&state.db, &actor, id, kind, upload.file).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/{id}/print",
    tag = "ServiceOrders",
    summary = "Os dados da OS impressa (service_orders.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O documento", body = service::service_orders::Printed),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn print(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(service_orders::print(&state.db, &actor, id).await?).into_response())
}
