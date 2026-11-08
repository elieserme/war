//! `/v1/users` (the members of the company and the invitations), `/v1/roles` (the generic
//! CRUD) and `/v1/permissions` (04 §2). The rules are in `service::memberships`,
//! `service::invitations` and `service::roles`.

use axum::Json;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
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
use utoipa_axum::routes;

pub fn routes() -> OpenApiRouter<AppState> {
    OpenApiRouter::new()
        .routes(routes!(list))
        .routes(routes!(trash))
        .routes(routes!(invitations, invite))
        .routes(routes!(resend))
        .routes(routes!(revoke))
        .routes(routes!(one, update, remove))
        .routes(routes!(restore))
        .routes(routes!(revisions))
        .merge(crate::crud::routes::<Roles>("/v1/roles"))
        .routes(routes!(permissions))
}

#[utoipa::path(
    get,
    path = "/v1/users",
    tag = "Users",
    summary = "Lista os membros (users.read)",
    params(crate::openapi::PageParams),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [service::memberships::MemberView], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn list(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(memberships::page(&state.db, &actor, &origin.params).await?, origin).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/users/{id}",
    tag = "Users",
    summary = "Um membro (users.read)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "OK", body = service::memberships::MemberView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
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
#[schema(as = MemberUpdate)]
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

#[utoipa::path(
    put,
    path = "/v1/users/{id}",
    tag = "Users",
    summary = "Altera perfis, lojas e situação (users.update)",
    params(("id" = uuid::Uuid, Path)),
    request_body = UpdateRequest,
    responses(
        (status = 200, description = "OK", body = service::memberships::MemberView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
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

#[utoipa::path(
    delete,
    path = "/v1/users/{id}",
    tag = "Users",
    summary = "Remove da empresa (users.delete)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 204, description = "Feito"),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        (status = 409, description = "Último proprietário", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn remove(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    memberships::remove(&state.db, &actor, id).await?;
    state.accesses.invalidate();
    Ok(StatusCode::NO_CONTENT.into_response())
}

#[utoipa::path(
    get,
    path = "/v1/users/trash",
    tag = "Users",
    summary = "Lixeira (users.delete)",
    params(crate::openapi::PageParams),
    responses((status = 200, description = "Uma página; X-Total-Count tem o total e Link as outras páginas", body = [crate::openapi::MembershipRevision], headers(("X-Total-Count" = u64), ("Link" = String))), (status = 401, description = "Autenticação necessária", body = crate::openapi::Problem, content_type = "application/problem+json"), (status = 403, description = "Sem a permissão", body = crate::openapi::Problem, content_type = "application/problem+json")),
    security(("Bearer" = []))
)]
async fn trash(State(state): State<AppState>, caller: Caller, origin: Origin) -> AppResult<Response> {
    let actor = caller.actor(&state).await?;
    Ok(Paged::of(memberships::trash(&state.db, &actor, &origin.params).await?, origin).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/users/{id}/restore",
    tag = "Users",
    summary = "Restaura (users.delete)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "OK", body = service::memberships::MemberView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn restore(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    let view = memberships::restore(&state.db, &actor, id).await?;
    state.accesses.invalidate();
    Ok(Json(view).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/users/{id}/revisions",
    tag = "Users",
    summary = "Histórico (users.audit)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "OK", body = [crate::openapi::MembershipRevision]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn revisions(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(memberships::revisions(&state.db, &actor, id).await?).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/users/invitations",
    tag = "Invitations",
    summary = "Os convites (users.read)",
    responses(
        (status = 200, description = "OK", body = [service::invitations::InvitationView]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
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
#[schema(as = InvitationRequest)]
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

#[utoipa::path(
    post,
    path = "/v1/users/invitations",
    tag = "Invitations",
    summary = "Convida (users.invite)",
    request_body = InviteRequest,
    responses(
        (status = 201, description = "Criado", body = service::invitations::InvitationView),
        (status = 409, description = "Já convidado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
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

#[utoipa::path(
    post,
    path = "/v1/users/invitations/{id}/resend",
    tag = "Invitations",
    summary = "Reenvia (users.invite)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 200, description = "OK", body = service::invitations::InvitationView),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn resend(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    Ok(Json(state.auth.resend(&actor, id).await?).into_response())
}

#[utoipa::path(
    delete,
    path = "/v1/users/invitations/{id}",
    tag = "Invitations",
    summary = "Revoga (users.invite)",
    params(("id" = uuid::Uuid, Path)),
    responses(
        (status = 204, description = "Feito"),
        (status = 404, description = "Não encontrado", body = crate::openapi::Problem, content_type = "application/problem+json"),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn revoke(State(state): State<AppState>, caller: Caller, Path(id): Path<String>) -> AppResult<Response> {
    let id = path_id(&id)?;
    let actor = caller.actor(&state).await?;
    state.auth.revoke(&actor, id).await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

/// The catalog by module, for the role editor
#[utoipa::path(
    get,
    path = "/v1/permissions",
    tag = "Permissions",
    summary = "O catálogo de permissões (roles.read)",
    responses(
        (status = 200, description = "OK", body = [service::roles::ModuleView]),
        crate::openapi::Guarded
    ),
    security(("Bearer" = []))
)]
async fn permissions(State(state): State<AppState>, caller: Caller) -> AppResult<Response> {
    caller.require(&state, "roles.read").await?;
    Ok(Json(roles::permissions_by_module()).into_response())
}
