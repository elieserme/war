//! The dashboard (04 §12.1): the summary of the period and the sales over time

use axum::extract::State;
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::dashboard;

use crate::error::AppResult;
use crate::extract::{Caller, Origin};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new().routes(routes!(summary)).routes(routes!(sales_chart))
}

#[utoipa::path(
    get,
    path = "/v1/dashboard/summary",
    tag = "Dashboard",
    summary = "Vendas contra o período anterior, OS, contas, saldos, estoque baixo e mais vendidos (dashboard.read)",
    params(("storeId" = Option<uuid::Uuid>, Query, description = "Da loja"), ("period" = Option<String>, Query, description = "today (padrão do resumo), 7d, 30d (padrão do gráfico), month ou custom"), ("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Com custom"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Com custom (até 366 dias)")),
    responses(
        (status = 200, description = "O resumo", body = service::dashboard::Summary),
        (status = 422, description = "Período inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn summary(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(dashboard::summary(&state.db, &actor, &origin.params).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/dashboard/sales-chart",
    tag = "Dashboard",
    summary = "As vendas no tempo (dashboard.read)",
    params(("storeId" = Option<uuid::Uuid>, Query, description = "Da loja"), ("period" = Option<String>, Query, description = "today (padrão do resumo), 7d, 30d (padrão do gráfico), month ou custom"), ("dateFrom" = Option<chrono::NaiveDate>, Query, description = "Com custom"), ("dateTo" = Option<chrono::NaiveDate>, Query, description = "Com custom (até 366 dias)"), ("groupBy" = Option<String>, Query, description = "day (padrão), week ou month")),
    responses(
        (status = 200, description = "Os pontos, também os sem vendas", body = [service::dashboard::Point]),
        (status = 422, description = "Período ou agrupamento inválido", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn sales_chart(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(dashboard::sales_chart(&state.db, &actor, &origin.params).await?).into_response())
}
