//! Lookups of public data (04 §13). CEP and CNPJ are public, as the signup uses them; cities
//! and banks need a session. And the enums of the API with their labels.

pub mod enums;
pub mod lookups;

use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::get;

use crate::core::access::Caller;
use crate::core::documents;
use crate::core::http::{self, Origin};
use crate::core::problem::{ApiResult, Problem};
use crate::state::AppState;

async fn cep(State(state): State<AppState>, Path(cep): Path<String>) -> ApiResult<Response> {
    let digits = documents::digits(&cep).filter(|d| documents::is_valid_zip_code(d));
    let digits = digits.ok_or_else(|| Problem::field("cep", "CEP deve ter 8 dígitos."))?;
    Ok(http::ok(state.lookups.cep(&digits).await?))
}

async fn cnpj(State(state): State<AppState>, Path(cnpj): Path<String>) -> ApiResult<Response> {
    let value = documents::normalize_cnpj(&cnpj);
    if !documents::is_valid_cnpj(&value) {
        return Err(Problem::field("cnpj", "CNPJ inválido.").into());
    }
    Ok(http::ok(state.lookups.cnpj(&value).await?))
}

async fn cities(State(state): State<AppState>, _: Caller, origin: Origin) -> ApiResult<Response> {
    let uf = origin
        .param("state")
        .map(|s| s.trim().to_uppercase())
        .unwrap_or_default();
    if !documents::is_valid_state(&uf) {
        return Err(Problem::field("state", "UF inválida.").into());
    }
    Ok(http::ok(state.lookups.cities(&uf).await?))
}

async fn banks(State(state): State<AppState>, _: Caller) -> ApiResult<Response> {
    Ok(http::ok(state.lookups.banks().await?))
}

async fn all_enums(_: Caller) -> Response {
    http::ok(enums::all())
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/v1/utils/cep/{cep}", get(cep))
        .route("/v1/utils/cnpj/{cnpj}", get(cnpj))
        .route("/v1/utils/ibge/cities", get(cities))
        .route("/v1/utils/banks", get(banks))
        .route("/v1/enums", get(all_enums))
}
