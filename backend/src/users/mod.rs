//! The users of the company (04 §2): its memberships, the invitations to join it, the roles
//! and the catalog of permissions.

pub mod members;
pub mod roles;

use crate::core::db::DbConn;
use crate::entities::company::membership;
use crate::entities::global::{company, custom_user, invitation, user_company};
use sea_orm::sea_query::{Expr, ExprTrait, JoinType};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, EntityTrait, QueryFilter, QueryOrder, QuerySelect, RelationTrait,
};
use std::collections::{BTreeMap, HashMap};

use axum::Router;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::Response;
use axum::routing::{delete, get, post};
use chrono::{DateTime, Duration, Utc};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::access::{Caller, OWNER_ROLE};
use crate::core::audit::{self, Tx};
use crate::core::documents;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::json::{decimal, instant};
use crate::core::mail;
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::security::opaque;
use crate::core::validation::{self, Rule, max};
use crate::state::AppState;
use members::Membership;

// ---- memberships

async fn views(conn: &DbConn, list: &[Membership]) -> ApiResult<Vec<Value>> {
    let ids: Vec<Uuid> = list.iter().map(|m| m.user_id).collect();
    let users: Vec<(Uuid, String, String)> = custom_user::Entity::find()
        .select_only()
        .columns([
            custom_user::Column::Id,
            custom_user::Column::Name,
            custom_user::Column::Email,
        ])
        .filter(custom_user::Column::Id.is_in(ids))
        .into_tuple()
        .all(conn)
        .await?;
    let users: HashMap<Uuid, (String, String)> = users
        .into_iter()
        .map(|(id, name, email)| (id, (name, email)))
        .collect();
    Ok(list
        .iter()
        .map(|m| {
            json!({
                "id": m.id,
                "user": users.get(&m.user_id).map(|(name, email)| json!({"id": m.user_id, "name": name, "email": email})),
                "roles": m.roles.iter().map(|r| json!({"id": r.id, "code": r.code, "name": r.name})).collect::<Vec<_>>(),
                "storeIds": m.store_ids,
                "status": m.status,
                "isOwner": m.is_owner,
                "jobTitle": m.job_title,
                "commissionPercent": decimal(&m.commission_percent, 4),
                "defaultStoreId": m.default_store_id,
                "joinedAt": instant(&m.joined_at),
            })
        })
        .collect())
}

async fn view(state: &AppState, membership: &Membership) -> ApiResult<Value> {
    let conn = state.db.global().await?;
    Ok(views(&conn, std::slice::from_ref(membership))
        .await?
        .remove(0))
}

async fn list(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "users.read").await?;
    let (page, size) = http::paging(&origin)?;
    let conn = state.db.read(caller.company()?).await?;
    let (list, total) = members::page(&conn, page, size).await?;
    let items = views(&conn, &list).await?;
    Ok(http::page(&origin, items, page, size, total))
}

async fn one(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.read").await?;
    let conn = state.db.read(caller.company()?).await?;
    let membership = members::find(&conn, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(views(&conn, &[membership]).await?.remove(0)))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct MemberUpdate {
    role_ids: Option<Vec<Uuid>>,
    store_ids: Option<Vec<Uuid>>,
    status: Option<String>,
    job_title: Option<String>,
    commission_percent: Option<Decimal>,
    default_store_id: Option<Uuid>,
}

fn check_update(update: &MemberUpdate) -> Result<(), Problem> {
    let mut e = Errors::new();
    if update.role_ids.is_none() {
        e.add("roleIds", "não deve ser nulo");
    }
    if let Some(status) = &update.status
        && !validation::matches("active|suspended", status)
    {
        e.add("status", "deve corresponder a \"active|suspended\"");
    }
    validation::text(&mut e, "jobTitle", &update.job_title, &[max(255)]);
    if let Some(percent) = update.commission_percent {
        if percent < Decimal::ZERO {
            e.add("commissionPercent", "deve ser maior que ou igual à 0");
        }
        if percent > Decimal::from(100) {
            e.add("commissionPercent", "deve ser menor que ou igual à 100");
        }
    }
    e.check()
}

async fn update(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let request: MemberUpdate = body.parse("update")?;
    check_update(&request)?;
    caller.require(&state, "users.update").await?;
    let caller_owner = caller.access(&state).await?.owner;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let before = members::find(tx.db(), id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    let roles = members::roles(
        tx.db(),
        request.role_ids.as_deref().unwrap_or(&[]),
        "roleIds",
    )
    .await?;
    let owner_after = roles.iter().any(|r| r.code == OWNER_ROLE);
    if before.has_role(OWNER_ROLE) != owner_after && !caller_owner {
        return Err(Problem::forbidden(
            "forbidden",
            "Só um proprietário pode dar ou tirar o perfil owner.",
        )
        .into());
    }
    let stores = members::stores(
        tx.db(),
        request.store_ids.as_deref().unwrap_or(&[]),
        "storeIds",
    )
    .await?;
    if let Some(store) = request.default_store_id
        && members::existing_stores(tx.db(), &[store])
            .await?
            .is_empty()
    {
        return Err(Problem::invalid_reference("defaultStoreId").into());
    }
    let status = request
        .status
        .clone()
        .unwrap_or_else(|| before.status.clone());
    if before.active_owner() && !(owner_after && status == "active") {
        members::require_other_owner(&mut tx).await?;
    }
    let after = Membership {
        roles,
        store_ids: stores,
        status,
        job_title: request.job_title,
        commission_percent: request.commission_percent.unwrap_or_default().round_dp(4),
        default_store_id: request.default_store_id,
        ..before.clone()
    };
    members::update(&mut tx, &before, &after).await?;
    if after.status != "active" {
        members::revoke_user_in_company(&mut tx, after.user_id).await?;
    }
    tx.commit().await?;
    state.accesses.invalidate();
    let saved = members::find(&*state.db.read(caller.company()?).await?, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(view(&state, &saved).await?))
}

async fn remove(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.delete").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let membership = members::find(tx.db(), id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    if membership.active_owner() {
        members::require_other_owner(&mut tx).await?;
    }
    members::remove(&mut tx, &membership).await?;
    tx.commit().await?;
    state.accesses.invalidate();
    Ok(http::no_content())
}

async fn trash(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "users.delete").await?;
    let (page, size) = http::paging(&origin)?;
    let (revisions, total) = audit::trash(
        &*state.db.read(caller.company()?).await?,
        members::ENTITY,
        page,
        size,
    )
    .await?;
    let items = revisions
        .iter()
        .map(|r| r.to_json(r.data.clone()))
        .collect();
    Ok(http::page(&origin, items, page, size, total))
}

async fn restore(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.delete").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    if members::find(tx.db(), id, false).await?.is_some() {
        return Err(Problem::conflict("conflict", "O registro já existe.").into());
    }
    let snapshot = audit::deleted_snapshot(tx.db(), members::ENTITY, id)
        .await?
        .ok_or_else(Problem::not_found)?;
    let mut membership = members::from_snapshot(&snapshot).ok_or_else(Problem::not_found)?;
    let member = membership::Entity::find()
        .filter(membership::Column::UserId.eq(membership.user_id))
        .one(tx.db())
        .await?
        .is_some();
    if member {
        return Err(
            Problem::conflict("restore_conflict", "O usuário já faz parte da empresa.").into(),
        );
    }
    // The roles and stores of the snapshot that still exist
    let role_ids: Vec<Uuid> = membership.roles.iter().map(|r| r.id).collect();
    membership.roles = members::existing_roles(tx.db(), &role_ids).await?;
    membership.store_ids = members::existing_stores(tx.db(), &membership.store_ids).await?;
    if membership
        .default_store_id
        .is_some_and(|s| !membership.store_ids.contains(&s))
    {
        let found =
            members::existing_stores(tx.db(), &[membership.default_store_id.unwrap_or_default()])
                .await?;
        if found.is_empty() {
            membership.default_store_id = None;
        }
    }
    members::insert(&mut tx, &membership).await?;
    tx.commit().await?;
    state.accesses.invalidate();
    let saved = members::find(&*state.db.read(caller.company()?).await?, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(view(&state, &saved).await?))
}

async fn revisions(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.audit").await?;
    let revisions = audit::revisions(
        &*state.db.read(caller.company()?).await?,
        members::ENTITY,
        id,
    )
    .await?;
    if revisions.is_empty() {
        return Err(Problem::not_found().into());
    }
    Ok(http::ok(Value::Array(
        revisions
            .iter()
            .map(|r| r.to_json(r.data.clone()))
            .collect(),
    )))
}

// ---- invitations

struct Invitation {
    id: Uuid,
    email: String,
    name: Option<String>,
    role_ids: Vec<Uuid>,
    store_ids: Vec<Uuid>,
    status: String,
    expires_at: DateTime<Utc>,
    created_at: DateTime<Utc>,
    accepted_at: Option<DateTime<Utc>>,
}

impl Invitation {
    fn of(row: invitation::Model) -> Self {
        Invitation {
            id: row.id,
            email: row.email,
            name: row.name,
            role_ids: row.role_ids,
            store_ids: row.store_ids,
            status: row.status,
            expires_at: row.expires_at,
            created_at: row.created_at,
            accepted_at: row.accepted_at,
        }
    }

    // A pending one past its expiry reads as expired
    fn current_status(&self) -> &str {
        if self.status == "pending" && self.expires_at <= ids::now() {
            "expired"
        } else {
            &self.status
        }
    }

    fn view(&self) -> Value {
        json!({
            "id": self.id,
            "email": self.email,
            "name": self.name,
            "roleIds": self.role_ids,
            "storeIds": self.store_ids,
            "status": self.current_status(),
            "expiresAt": instant(&self.expires_at),
            "createdAt": instant(&self.created_at),
            "acceptedAt": self.accepted_at.map(|a| instant(&a)),
        })
    }
}

async fn find_invitation(conn: &DbConn, company: &str, id: Uuid) -> ApiResult<Invitation> {
    let row = invitation::Entity::find_by_id(id)
        .filter(invitation::Column::CompanyId.eq(company))
        .lock_exclusive()
        .one(conn)
        .await?;
    row.map(Invitation::of)
        .ok_or_else(|| Problem::not_found().into())
}

async fn invitations(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, "users.read").await?;
    let rows = invitation::Entity::find()
        .filter(invitation::Column::CompanyId.eq(caller.company()?))
        .order_by_desc(invitation::Column::CreatedAt)
        .order_by_desc(invitation::Column::Id)
        .all(&*state.db.read(caller.company()?).await?)
        .await?;
    Ok(http::ok(Value::Array(
        rows.into_iter().map(|r| Invitation::of(r).view()).collect(),
    )))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct InvitationRequest {
    email: Option<String>,
    name: Option<String>,
    role_ids: Option<Vec<Uuid>>,
    store_ids: Option<Vec<Uuid>>,
}

/// A new token and expiry, and the e-mail with the link; the old link stops working
async fn send(tx: &mut Tx, id: Uuid, email: &str, name: Option<&str>) -> ApiResult<()> {
    let state = tx.state.clone();
    let token = opaque::generate();
    let hours = state.settings.invite_ttl_hours;
    let company = tx.tenant.clone();
    invitation::Entity::update_many()
        .col_expr(
            invitation::Column::TokenHash,
            Expr::val(opaque::hash(&token)),
        )
        .col_expr(
            invitation::Column::ExpiresAt,
            Expr::val(tx.now + Duration::hours(hours)),
        )
        .col_expr(invitation::Column::Status, Expr::val("pending"))
        .filter(invitation::Column::Id.eq(id))
        .exec(tx.db())
        .await?;
    let trade_name: String = company::Entity::find_by_id(company.clone())
        .select_only()
        .column(company::Column::TradeName)
        .into_tuple()
        .one(tx.db())
        .await?
        .unwrap_or_default();
    let payload = BTreeMap::from([
        ("name", name.unwrap_or("").to_string()),
        ("company", trade_name),
        (
            "link",
            format!(
                "{}/auth/accept-invite?token={token}",
                state.settings.web_url
            ),
        ),
        ("hours", hours.to_string()),
    ]);
    mail::enqueue(tx, Some(&company), email, "invite", payload).await
}

async fn invite(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: InvitationRequest = body.parse("request")?;
    let mut e = Errors::new();
    validation::text(
        &mut e,
        "email",
        &request.email,
        &[Rule::NotBlank, Rule::Email, max(255)],
    );
    validation::text(&mut e, "name", &request.name, &[max(255)]);
    if request.role_ids.as_ref().is_none_or(Vec::is_empty) {
        e.add("roleIds", "não deve estar vazio");
    }
    e.check()?;
    caller.require(&state, "users.invite").await?;
    let caller_owner = caller.access(&state).await?.owner;
    let email = documents::normalize_email(request.email.as_deref().unwrap_or(""));
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let tenant = tx.tenant.clone();
    let roles = members::roles(
        tx.db(),
        request.role_ids.as_deref().unwrap_or(&[]),
        "roleIds",
    )
    .await?;
    if roles.iter().any(|r| r.code == OWNER_ROLE) && !caller_owner {
        return Err(Problem::forbidden(
            "forbidden",
            "Só um proprietário pode convidar outro proprietário.",
        )
        .into());
    }
    let stores = members::stores(
        tx.db(),
        request.store_ids.as_deref().unwrap_or(&[]),
        "storeIds",
    )
    .await?;
    let member = user_company::Entity::find()
        .join(
            JoinType::InnerJoin,
            user_company::Relation::CustomUser.def(),
        )
        .filter(custom_user::Column::Email.eq(&email))
        .filter(user_company::Column::CompanyId.eq(&tenant))
        .one(tx.db())
        .await?
        .is_some();
    if member {
        return Err(Problem::conflict("duplicate", "Este e-mail já faz parte da empresa.").into());
    }
    let live = invitation::Entity::find()
        .filter(invitation::Column::CompanyId.eq(&tenant))
        .filter(invitation::Column::Email.eq(&email))
        .filter(invitation::Column::Status.eq("pending"))
        .filter(Expr::col(invitation::Column::ExpiresAt).gt(Expr::current_timestamp()))
        .one(tx.db())
        .await?
        .is_some();
    if live {
        return Err(Problem::conflict(
            "duplicate",
            "Já existe um convite pendente para este e-mail.",
        )
        .into());
    }
    // A pending one that expired gives way to the new one (unique pending per e-mail)
    invitation::Entity::update_many()
        .col_expr(invitation::Column::Status, Expr::val("expired"))
        .filter(invitation::Column::CompanyId.eq(&tenant))
        .filter(invitation::Column::Email.eq(&email))
        .filter(invitation::Column::Status.eq("pending"))
        .exec(tx.db())
        .await?;
    let id = ids::new_id();
    let role_ids: Vec<Uuid> = roles.iter().map(|r| r.id).collect();
    invitation::Entity::insert(invitation::ActiveModel {
        id: Set(id),
        company_id: Set(tenant.clone()),
        email: Set(email.clone()),
        name: Set(request.name.clone()),
        role_ids: Set(role_ids),
        store_ids: Set(stores),
        token_hash: Set(opaque::hash(&opaque::generate())),
        status: Set("pending".into()),
        expires_at: Set(tx.now),
        created_at: Set(tx.now),
        created_by: Set(Some(caller.user_id)),
        ..Default::default()
    })
    .exec_without_returning(tx.db())
    .await?;
    send(&mut tx, id, &email, request.name.as_deref()).await?;
    let invitation = find_invitation(tx.db(), &tenant, id).await?;
    tx.commit().await?;
    Ok(http::json_response(StatusCode::CREATED, invitation.view()))
}

async fn resend(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.invite").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let tenant = tx.tenant.clone();
    let invitation = find_invitation(tx.db(), &tenant, id).await?;
    match invitation.current_status() {
        "pending" | "expired" => {}
        "accepted" => {
            return Err(Problem::conflict("conflict", "Este convite já foi aceito.").into());
        }
        _ => return Err(Problem::conflict("conflict", "Este convite já foi revogado.").into()),
    }
    send(&mut tx, id, &invitation.email, invitation.name.as_deref()).await?;
    let invitation = find_invitation(tx.db(), &tenant, id).await?;
    tx.commit().await?;
    Ok(http::ok(invitation.view()))
}

async fn revoke(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.invite").await?;
    let tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let tenant = tx.tenant.clone();
    let invitation = find_invitation(tx.db(), &tenant, id).await?;
    if invitation.status == "accepted" {
        return Err(Problem::conflict("conflict", "Este convite já foi aceito.").into());
    }
    invitation::Entity::update_many()
        .col_expr(invitation::Column::Status, Expr::val("revoked"))
        .filter(invitation::Column::Id.eq(id))
        .exec(tx.db())
        .await?;
    tx.commit().await?;
    Ok(http::no_content())
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/v1/users", get(list))
        .route("/v1/users/trash", get(trash))
        .route("/v1/users/invitations", get(invitations).post(invite))
        .route("/v1/users/invitations/{id}/resend", post(resend))
        .route("/v1/users/invitations/{id}", delete(revoke))
        .route("/v1/users/{id}", get(one).put(update).delete(remove))
        .route("/v1/users/{id}/restore", post(restore))
        .route("/v1/users/{id}/revisions", get(revisions))
        .merge(roles::routes())
}
