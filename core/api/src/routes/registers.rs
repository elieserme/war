//! The registers (03 §5–8) on the generic CRUD: `/v1/stores`, `/v1/units`, `/v1/brands`
//! (with their models), `/v1/colors`, `/v1/warehouses`, `/v1/product-categories` (and its
//! tree), `/v1/payment-methods` and `/v1/payment-terms`

use axum::extract::{Path, State};
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::categories::{self, Categories};
use service::partners::{self, Partners};
use service::payments::{PaymentMethods, PaymentTerms};
use service::registers::{Brands, Colors, Stores, Units, Warehouses};

use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .merge(crud::routes::<Stores>("/v1/stores"))
        .merge(crud::routes::<Units>("/v1/units"))
        .merge(crud::routes::<Brands>("/v1/brands"))
        .merge(crud::routes::<Colors>("/v1/colors"))
        .merge(crud::routes::<Warehouses>("/v1/warehouses"))
        .routes(routes!(category_tree))
        .merge(crud::routes::<Categories>("/v1/product-categories"))
        .merge(crud::routes::<PaymentMethods>("/v1/payment-methods"))
        .merge(crud::routes::<PaymentTerms>("/v1/payment-terms"))
        .routes(routes!(partner_lookup))
        .routes(routes!(partner_summary))
        .merge(crud::routes::<Partners>("/v1/partners"))
}

/// The partner of a CPF or CNPJ (`?document=`), with or without punctuation
#[utoipa::path(
    get,
    path = "/v1/partners/lookup",
    tag = "Partners",
    summary = "O parceiro do CPF ou CNPJ (partners.read)",
    params(("document" = Option<String>, Query, description = "Com ou sem pontuação")),
    responses(
        (status = 200, description = "O parceiro", body = service::partners::PartnerView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Sem documento", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn partner_lookup(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let document = origin.params.iter().find(|(k, _)| k == "document").map(|(_, v)| v.as_str());
    Ok(Json(partners::lookup(&state.db, &actor, document).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/partners/{id}/summary",
    tag = "Partners",
    summary = "Vendas, compras, contas em aberto e OS do parceiro (partners.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "O resumo", body = service::partners::Summary),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn partner_summary(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(partners::summary(&state.db, &actor, id).await?).into_response())
}

/// Every category, as a tree ordered by sortOrder and name
#[utoipa::path(
    get,
    path = "/v1/product-categories/tree",
    tag = "ProductCategorys",
    summary = "A árvore das categorias (categories.read)",
    responses(
        (status = 200, description = "As raízes, com os filhos", body = [crate::openapi::CategoryNode]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn category_tree(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(categories::category_tree(&state.db, &actor).await?).into_response())
}
