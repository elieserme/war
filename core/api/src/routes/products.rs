//! `/v1/products` (03 §5): the CRUD, the lookup by barcode or SKU, the prices in bulk, the
//! main image and the gallery; and the image of the product categories

use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::{delete, get, post, put};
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

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/products/lookup", get(lookup))
        .route("/v1/products/bulk-price", post(bulk_price))
        .route("/v1/products/{id}/image", put(product_image).delete(remove_product_image))
        .route("/v1/products/{id}/images", get(gallery).post(add_image))
        .route("/v1/products/{id}/images/order", put(order_images))
        .route("/v1/products/{id}/images/{image_id}", delete(remove_image))
        .merge(crud::routes::<Products>("/v1/products"))
        .route("/v1/product-categories/{id}/image", put(category_image).delete(remove_category_image))
}

/// The product of a barcode or SKU (`?code=`)
async fn lookup(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let code = origin.params.iter().find(|(k, _)| k == "code").map(|(_, v)| v.as_str());
    Ok(Json(products::lookup(&state.db, &actor, code).await?).into_response())
}

async fn bulk_price(State(state): State<AppState>, caller: Caller, Body(request): Body<BulkPrice>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(products::bulk_price(&state.db, &actor, request).await?).into_response())
}

async fn product_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Products>(&state.db, &actor, "products", id, Some(upload.file)).await?;
    Ok(Json(service_crud::one::<Products>(&state.db, &actor, id).await?).into_response())
}

async fn remove_product_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Products>(&state.db, &actor, "products", id, None).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

async fn category_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Categories>(&state.db, &actor, "categories", id, Some(upload.file)).await?;
    Ok(Json(service_crud::one::<Categories>(&state.db, &actor, id).await?).into_response())
}

async fn remove_category_image(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    service_crud::replace_image::<Categories>(&state.db, &actor, "categories", id, None).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

/// The gallery of the product, in order
async fn gallery(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(products::gallery(&state.db, &actor, id).await?).into_response())
}

/// Adds the image in the file field to the end of the gallery
async fn add_image(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>, upload: Upload) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let alt_text = upload.fields.get("altText").map(String::as_str);
    let view = products::add_image(&state.db, &actor, id, upload.file, alt_text).await?;
    let location = format!("{}/{}", origin.url().trim_end_matches('/'), view.id);
    Ok(created(view, &location))
}

async fn order_images(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(order): Body<ImageOrder>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(products::order_images(&state.db, &actor, id, order).await?).into_response())
}

async fn remove_image(State(state): State<AppState>, caller: Caller, Path((id, image_id)): Path<(String, String)>) -> AppResult<Response> {
    let (id, image_id) = (path_id(&id)?, path_id(&image_id)?);
    let actor = caller.actor(&state).await?;
    products::remove_image(&state.db, &actor, id, image_id).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}
