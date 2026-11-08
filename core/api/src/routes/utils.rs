//! The lookups of public data and the enums (04 §13): CEP and CNPJ are public, as the signup
//! uses them; cities, banks and the enums need a session

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::documents::{STATES, is_valid_cnpj, normalize_cnpj};
use service::error::Error;

use crate::error::AppResult;
use crate::extract::{Caller, Origin};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(cep))
        .routes(routes!(cnpj))
        .routes(routes!(cities))
        .routes(routes!(banks))
        .routes(routes!(enums))
}

#[utoipa::path(
    get,
    path = "/v1/utils/cep/{cep}",
    tag = "Utils",
    summary = "Endereço do CEP",
    params(("cep" = String, Path)),
    responses(
        (status = 200, description = "OK", body = serde_json::Value),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn cep(State(state): State<AppState>, Path(cep): Path<String>) -> AppResult<Response> {
    let cep = normalize_cnpj(&cep);
    if cep.len() != 8 || !cep.bytes().all(|c| c.is_ascii_digit()) {
        return Err(Error::invalid("cep", "CEP deve ter 8 dígitos.").into());
    }
    Ok(Json(state.lookups.cep(&cep).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/utils/cnpj/{cnpj}",
    tag = "Utils",
    summary = "Dados públicos do CNPJ",
    params(("cnpj" = String, Path)),
    responses(
        (status = 200, description = "OK", body = serde_json::Value),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json")
    ),
    security(())
)]
async fn cnpj(State(state): State<AppState>, Path(cnpj): Path<String>) -> AppResult<Response> {
    let cnpj = normalize_cnpj(&cnpj);
    if !is_valid_cnpj(&cnpj) {
        return Err(Error::invalid("cnpj", "CNPJ inválido.").into());
    }
    Ok(Json(state.lookups.cnpj(&cnpj).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/utils/ibge/cities",
    tag = "Utils",
    summary = "Municípios da UF",
    params(("state" = String, Query)),
    responses(
        (status = 200, description = "OK", body = [serde_json::Value]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn cities(State(state): State<AppState>, _caller: Caller, origin: Origin) -> AppResult<Response> {
    let uf = origin.params.iter().find(|(k, _)| k == "state").map(|(_, v)| v.trim().to_uppercase()).unwrap_or_default();
    if !STATES.contains(&uf.as_str()) {
        return Err(Error::invalid("state", "UF inválida.").into());
    }
    Ok(Json(state.lookups.cities(&uf).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/utils/banks",
    tag = "Utils",
    summary = "Bancos",
    responses(
        (status = 200, description = "OK", body = [serde_json::Value]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn banks(State(state): State<AppState>, _caller: Caller) -> AppResult<Response> {
    Ok(Json(state.lookups.banks().await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/enums",
    tag = "Utils",
    summary = "Os valores e rótulos dos enums",
    responses(
        (status = 200, description = "OK", body = serde_json::Value),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn enums(_caller: Caller) -> Json<serde_json::Value> {
    Json(service::lookups::enums())
}
