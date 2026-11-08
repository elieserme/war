//! `/v1/users` (the members of the company and the invitations), `/v1/roles` (the generic
//! CRUD) and `/v1/permissions` (04 §2). The rules are in `service::memberships`,
//! `service::invitations` and `service::roles`.

use axum::Json;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::{delete, get, post};
use rust_decimal::Decimal;
use serde::Deserialize;
use service::invitations::Invite;
use service::memberships::{self, MemberUpdate};
use service::roles::{self, Roles};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::body::{Body, not_blank};
use crate::error::AppResult;
use crate::extract::{Caller, Origin, path_id};
use crate::page::Paged;
use crate::state::AppState;
use utoipa_axum::router::OpenApiRouter;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .route("/v1/users", get(list))
        .route("/v1/users/trash", get(trash))
        .route("/v1/users/invitations", get(invitations).post(invite))
        .route("/v1/users/invitations/{id}/resend", post(resend))
        .route("/v1/users/invitations/{id}", delete(revoke))
        .route("/v1/users/{id}", get(one).put(update).delete(remove))
        .route("/v1/users/{id}/restore", post(restore))
        .route("/v1/users/{id}/revisions", get(revisions))
        .merge(crate::crud::routes::<Roles>("/v1/roles"))
        .route("/v1/permissions", get(permissions))
}

async fn list(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(memberships::page(&state.db, &actor, &origin.params).await?, origin).into_response())
}

async fn one(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(memberships::one(&state.db, &actor, id).await?).into_response())
}

fn active_or_suspended(value: &str) -> Result<(), ValidationError> {
    if value == "active" || value == "suspended" {
        return Ok(());
    }
    let mut e = ValidationError::new("pattern");
    e.message = Some("deve corresponder a \"active|suspended\"".into());
    Err(e)
}

fn percent(value: &Decimal) -> Result<(), ValidationError> {
    let message = if value.is_sign_negative() && !value.is_zero() {
        "deve ser maior que ou igual à 0"
    } else if *value > Decimal::ONE_HUNDRED {
        "deve ser menor que ou igual à 100"
    } else {
        return Ok(());
    };
    let mut e = ValidationError::new("range");
    e.message = Some(message.into());
    Err(e)
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct UpdateRequest {
    #[validate(required(message = "não deve ser nulo"))]
    role_ids: Option<Vec<Uuid>>,
    store_ids: Option<Vec<Uuid>>,
    #[validate(custom(function = "active_or_suspended"))]
    status: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    job_title: Option<String>,
    #[validate(custom(function = "percent"))]
    commission_percent: Option<Decimal>,
    default_store_id: Option<Uuid>,
}

async fn update(State(state): State<AppState>, caller: Caller, Path(id): Path<String>, Body(r): Body<UpdateRequest>)
    -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let view = memberships::update(&state.db, &actor, id, MemberUpdate {
        role_ids: r.role_ids.unwrap_or_default(),
        store_ids: r.store_ids.unwrap_or_default(),
        status: r.status,
        job_title: r.job_title,
        commission_percent: r.commission_percent,
        default_store_id: r.default_store_id,
    })
    .await?;
    state.accesses.invalidate();
    Ok(Json(view).into_response())
}

async fn remove(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    memberships::remove(&state.db, &actor, id).await?;
    state.accesses.invalidate();
    Ok(StatusCode::NO_CONTENT.into_response())
}

async fn trash(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(memberships::trash(&state.db, &actor, &origin.params).await?, origin).into_response())
}

async fn restore(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let view = memberships::restore(&state.db, &actor, id).await?;
    state.accesses.invalidate();
    Ok(Json(view).into_response())
}

async fn revisions(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(memberships::revisions(&state.db, &actor, id).await?).into_response())
}

async fn invitations(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Json(state.auth.invitations(&actor).await?).into_response())
}

fn not_empty(ids: &[Uuid]) -> Result<(), ValidationError> {
    if ids.is_empty() {
        let mut e = ValidationError::new("not_empty");
        e.message = Some("não deve estar vazio".into());
        return Err(e);
    }
    Ok(())
}

#[derive(Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
struct InviteRequest {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"),
        email(message = "deve ser um endereço de e-mail bem formado"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    email: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    name: Option<String>,
    #[validate(required(message = "não deve estar vazio"), custom(function = "not_empty"))]
    role_ids: Option<Vec<Uuid>>,
    store_ids: Option<Vec<Uuid>>,
}

async fn invite(State(state): State<AppState>, caller: Caller, Body(r): Body<InviteRequest>) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    let view = state
        .auth
        .invite(&actor, Invite {
            email: r.email.unwrap_or_default(),
            name: r.name,
            role_ids: r.role_ids.unwrap_or_default(),
            store_ids: r.store_ids.unwrap_or_default(),
        })
        .await?;
    Ok((StatusCode::CREATED, Json(view)).into_response())
}

async fn resend(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(state.auth.resend(&actor, id).await?).into_response())
}

async fn revoke(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    state.auth.revoke(&actor, id).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

/// The catalog by module, for the role editor
async fn permissions(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    caller.require(&state, "roles.read").await?;
    Ok(Json(roles::permissions_by_module()).into_response())
}
