//! `/v1/products` (03 §5): the CRUD, the lookup by barcode or SKU, the prices in bulk, the
//! main image and the gallery; and the image of the product categories

use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::Json;
use service::categories::Categories;
use service::crud as service_crud;
use service::products::{self, BulkPrice, ImageOrder, Products};

use crate::body::Body;
use crate::crud;
use crate::error::AppResult;
use crate::extract::{Caller, Origin, Upload, path_id};
use crate::page::created;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(lookup))
        .routes(routes!(bulk_price))
        .routes(routes!(product_image, remove_product_image))
        .routes(routes!(gallery, add_image))
        .routes(routes!(order_images))
        .routes(routes!(remove_image))
        .merge(crud::routes::<Products>("/v1/products"))
        .routes(routes!(category_image, remove_category_image))
}

/// The product of a barcode or SKU (`?code=`)
#[utoipa::path(
    get,
    path = "/v1/products/lookup",
    tag = "Products",
    summary = "O produto do código de barras ou SKU (products.read)",
    params(("code" = Option<String>, Query, description = "Código de barras ou SKU")),
    responses(
        (status = 200, description = "O produto", body = service::products::ProductView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Sem código", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn lookup(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let code = origin.params.iter().find(|(k, _)| k == "code").map(|(_, v)| v.as_str());
    Ok(Json(products::lookup(&state.db, &actor, code).await?).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/products/bulk-price",
    tag = "Products",
    summary = "Muda o preço de venda em lote (products.update)",
    request_body = service::products::BulkPrice,
    responses(
        (status = 200, description = "Quantos mudaram", body = service::products::Updated),
        (status = 422, description = "Dados inválidos", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn bulk_price(State(state): State<AppState>, caller: Caller, Body(request): Body<BulkPrice>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(products::bulk_price(&state.db, &actor, request).await?).into_response())
}

#[utoipa::path(
    put,
    path = "/v1/products/{id}/image",
    tag = "Products",
    summary = "Troca a imagem (products.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body(content = crate::openapi::FileUpload, content_type = "multipart/form-data"),
    responses(
        (status = 200, description = "Com a imagem", body = service::products::ProductView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 415, description = "Não é multipart", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Imagem inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn product_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Products>(&state.db, &actor, "products", id, Some(upload.file)).await?;
    Ok(Json(service_crud::one::<Products>(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    delete,
    path = "/v1/products/{id}/image",
    tag = "Products",
    summary = "Remove a imagem (products.update)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 204, description = "Removida"),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn remove_product_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Products>(&state.db, &actor, "products", id, None).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

#[utoipa::path(
    put,
    path = "/v1/product-categories/{id}/image",
    tag = "ProductCategorys",
    summary = "Troca a imagem (categories.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body(content = crate::openapi::FileUpload, content_type = "multipart/form-data"),
    responses(
        (status = 200, description = "Com a imagem", body = service::categories::CategoryView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 415, description = "Não é multipart", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Imagem inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn category_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Categories>(&state.db, &actor, "categories", id, Some(upload.file)).await?;
    Ok(Json(service_crud::one::<Categories>(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    delete,
    path = "/v1/product-categories/{id}/image",
    tag = "ProductCategorys",
    summary = "Remove a imagem (categories.update)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 204, description = "Removida"),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn remove_category_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Categories>(&state.db, &actor, "categories", id, None).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

/// The gallery of the product, in order
#[utoipa::path(
    get,
    path = "/v1/products/{id}/images",
    tag = "Products",
    summary = "A galeria (products.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "Em ordem", body = [service::products::ImageView]),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn gallery(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(products::gallery(&state.db, &actor, id).await?).into_response())
}

/// Adds the image in the file field to the end of the gallery
#[utoipa::path(
    post,
    path = "/v1/products/{id}/images",
    tag = "Products",
    summary = "Adiciona à galeria (products.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body(content = crate::openapi::GalleryUpload, content_type = "multipart/form-data"),
    responses(
        (status = 201, description = "A imagem", body = service::products::ImageView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 422, description = "Imagem inválida", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn add_image(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let alt_text = upload.fields.get("altText").map(String::as_str);
    let view = products::add_image(&state.db, &actor, id, upload.file, alt_text).await?;
    let location = format!("{}/{}", origin.url().trim_end_matches('/'), view.id);
    Ok(created(view, &location))
}

#[utoipa::path(
    put,
    path = "/v1/products/{id}/images/order",
    tag = "Products",
    summary = "Ordena a galeria (products.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = service::products::ImageOrder,
    responses(
        (status = 200, description = "Em ordem", body = [service::products::ImageView]),
        (status = 422, description = "Faltam imagens", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn order_images(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(order): Body<ImageOrder>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(products::order_images(&state.db, &actor, id, order).await?).into_response())
}

#[utoipa::path(
    delete,
    path = "/v1/products/{id}/images/{imageId}",
    tag = "Products",
    summary = "Remove da galeria (products.update)",
    params(("id" = uuid::Uuid, Path), ("imageId" = String, Path)),
    responses(
        (status = 204, description = "Removida"),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn remove_image(State(state): State<AppState>, caller: Caller, Path((id, image_id)): Path<(String, String)>) -> AppResult<Response> {
    let (id, image_id) = (path_id(&id)?, path_id(&image_id)?);
    let actor = caller.actor(&state).await?;
    products::remove_image(&state.db, &actor, id, image_id).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}
