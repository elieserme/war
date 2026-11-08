//! The routes of a `service::crud::Resource` (docs/02-api.md §8.1): the list, count, trash,
//! the record, POST, PUT, DELETE, the history and the restore. The token comes first (401),
//! then the path and the body (400, 422), then the permission (403).

use axum::Json;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post};
use service::crud::{self, Resource, check_v7};

use crate::body::{RecordBody, validate};
use crate::error::{AppResult, Problem};
use crate::extract::{Caller, Origin, path_id};
use crate::page::{Paged, created};
use crate::openapi;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

/// The routes of the resource at `path`, with their document
pub fn routes<R: Resource>(path: &str) -> OpenApiRouter<AppState> {
    let mut router = OpenApiRouter::new()
        .route(path, get(list::<R>).post(create::<R>))
        .route(&format!("{path}/count"), get(count::<R>))
        .route(&format!("{path}/trash"), get(trash::<R>))
        .route(&format!("{path}/{{id}}"), get(one::<R>).put(put::<R>).delete(remove::<R>))
        .route(&format!("{path}/{{id}}/revisions"), get(revisions::<R>))
        .route(&format!("{path}/{{id}}/restore"), post(restore::<R>));
    let api = router.get_openapi_mut();
    openapi::register::<R::View>(api);
    openapi::register::<R::Body>(api);
    openapi::crud(api, path, &<R::View as utoipa::ToSchema>::name(), &<R::Body as utoipa::ToSchema>::name(), R::PERMISSION);
    router
}

fn changed<R: Resource>(state: &AppState) {
    if R::CHANGES_ACCESS {
        state.accesses.invalidate();
    }
}

async fn list<R: Resource>(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let page = crud::list::<R>(&state.db, &actor, &origin.params).await?;
    Ok(Paged::of(page, origin).into_response())
}

async fn count<R: Resource>(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(crud::count::<R>(&state.db, &actor).await?).into_response())
}

async fn one<R: Resource>(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(crud::one::<R>(&state.db, &actor, id).await?).into_response())
}

/// The body as the resource normalizes it, checked by its rules
fn checked<R: Resource>(mut body: R::Body) -> AppResult<R::Body> {
    R::normalize(&mut body);
    validate(&body)?;
    Ok(body)
}

async fn create<R: Resource>(State(state): State<AppState>, caller: Caller, origin: Origin, record: RecordBody<R::Body>)
    -> AppResult<Response> {
    let body = checked::<R>(record.body)?;
    if let Some(id) = record.id {
        check_v7(id).map_err(|m| Problem::bad_request(format!("JSON inválido: {m}")))?;
    }
    let actor = caller.actor(&state).await?;
    let (id, view) = crud::create::<R>(&state.db, &actor, record.id, body).await?;
    changed::<R>(&state);
    Ok(created(view, &format!("{}/{id}", origin.url().trim_end_matches('/'))))
}

async fn put<R: Resource>(State(state): State<AppState>, caller: Caller, origin: Origin, Path(id): Path<String>,
    record: RecordBody<R::Body>) -> AppResult<Response> {
    let id = path_id(&id)?;
    check_v7(id).map_err(Problem::bad_request)?;
    let body = checked::<R>(record.body)?;
    let actor = caller.actor(&state).await?;
    let made = crud::put::<R>(&state.db, &actor, id, body).await?;
    changed::<R>(&state);
    Ok(match made {
        Some(view) => created(view, &origin.url()),
        None => StatusCode::NO_CONTENT.into_response(),
    })
}

async fn remove<R: Resource>(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    crud::delete::<R>(&state.db, &actor, id).await?;
    changed::<R>(&state);
    Ok(StatusCode::NO_CONTENT.into_response())
}

async fn revisions<R: Resource>(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(crud::revisions::<R>(&state.db, &actor, id).await?).into_response())
}

async fn trash<R: Resource>(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let page = crud::trash::<R>(&state.db, &actor, &origin.params).await?;
    Ok(Paged::of(page, origin).into_response())
}

async fn restore<R: Resource>(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let view = crud::restore::<R>(&state.db, &actor, id).await?;
    changed::<R>(&state);
    Ok(Json(view).into_response())
}
