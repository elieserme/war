//! The reports (04 §12.2, 02 §17): the catalog of what the caller may emit, and a report in
//! JSON, CSV or PDF (?format=, else the Accept header)

use axum::extract::{Path, State};
use axum::http::{HeaderMap, HeaderValue, header};
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::error::Error;
use service::reports::{self, Emitted};

use crate::error::AppResult;
use crate::extract::{Caller, Origin};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new().routes(routes!(list)).routes(routes!(emit))
}

#[utoipa::path(
    get,
    path = "/v1/reports",
    tag = "Reports",
    summary = "Os relatórios que o usuário pode emitir",
    responses(
        (status = 200, description = "O catálogo", body = [crate::openapi::ReportEntry]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn list(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(reports::list(&actor)).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/reports/{id}",
    tag = "Reports",
    summary = "Emite o relatório em JSON, CSV ou PDF",
    params(("format" = Option<String>, Query, description = "json (padrão), csv ou pdf; sem ele, vale o Accept"), ("id" = uuid::Uuid, Path)),
    responses((status = 200, description = "O relatório; os demais parâmetros de consulta são os filtros do catálogo", content((crate::openapi::ReportResult = "application/json"), (String = "text/csv"), (String = "application/pdf"))), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 404, description = "Relatório não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 422, description = "Parâmetros inválidos ou relatório muito grande", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 503, description = "Muitos PDFs sendo gerados", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn emit(State(state): State<AppState>, caller: Caller, origin: Origin, headers: HeaderMap, Path(id): Path<String>)
    -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let accept = headers.get(header::ACCEPT).and_then(|v| v.to_str().ok()).unwrap_or("");
    match reports::emit(&state.db, &actor, &state.reports, &id, &origin.params, accept).await {
        Ok(Emitted::Json(body)) => Ok(Json(body).into_response()),
        Ok(Emitted::File { body, content_type, file_name }) => Ok((
            [(header::CONTENT_TYPE, content_type.to_string()),
                (header::CONTENT_DISPOSITION, format!("attachment; filename=\"{file_name}\"")),
                (header::CACHE_CONTROL, "no-store".to_string())],
            body,
        ).into_response()),
        // Too many PDFs at once: try again in a second
        Err(e @ Error::Status(503, ..)) => {
            let mut response = crate::error::AppError::from(e).into_response();
            response.headers_mut().insert(header::RETRY_AFTER, HeaderValue::from_static("1"));
            Ok(response)
        }
        Err(e) => Err(e.into()),
    }
}
