//! The users of the company (04 §2): its memberships, the invitations to join it, the roles
//! and the catalog of permissions.

pub mod members;
pub mod roles;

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
use sqlx::PgConnection;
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

async fn views(conn: &mut PgConnection, list: &[Membership]) -> ApiResult<Vec<Value>> {
    let ids: Vec<Uuid> = list.iter().map(|m| m.user_id).collect();
    let users: Vec<(Uuid, String, String)> =
        sqlx::query_as("select id, name, email from custom_user where id = any($1)")
            .bind(&ids)
            .fetch_all(conn)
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
    let mut conn = state.db.acquire().await?;
    Ok(views(&mut conn, std::slice::from_ref(membership))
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
    let mut conn = state.db.acquire().await?;
    let (list, total) = members::page(&mut conn, caller.company()?, page, size).await?;
    let items = views(&mut conn, &list).await?;
    Ok(http::page(&origin, items, page, size, total))
}

async fn one(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "users.read").await?;
    let mut conn = state.db.acquire().await?;
    let membership = members::find(&mut conn, caller.company()?, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(views(&mut conn, &[membership]).await?.remove(0)))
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
    let tenant = tx.tenant.clone();
    let before = members::find(tx.db(), &tenant, id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    let roles = members::roles(
        tx.db(),
        &tenant,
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
        &tenant,
        request.store_ids.as_deref().unwrap_or(&[]),
        "storeIds",
    )
    .await?;
    if let Some(store) = request.default_store_id
        && members::existing_stores(tx.db(), &tenant, &[store])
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
    let saved = members::find(&mut *state.db.acquire().await?, &tenant, id, false)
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
    let tenant = tx.tenant.clone();
    let membership = members::find(tx.db(), &tenant, id, true)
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
    let (revisions, total) =
        audit::trash(&state.db, caller.company()?, members::ENTITY, page, size).await?;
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
    let tenant = tx.tenant.clone();
    if members::find(tx.db(), &tenant, id, false).await?.is_some() {
        return Err(Problem::conflict("conflict", "O registro já existe.").into());
    }
    let snapshot = audit::deleted_snapshot(tx.db(), &tenant, members::ENTITY, id)
        .await?
        .ok_or_else(Problem::not_found)?;
    let mut membership = members::from_snapshot(&snapshot).ok_or_else(Problem::not_found)?;
    let member: bool = sqlx::query_scalar(
        "select exists (select 1 from membership where tenant_id = $1 and user_id = $2)",
    )
    .bind(&tenant)
    .bind(membership.user_id)
    .fetch_one(tx.db())
    .await?;
    if member {
        return Err(
            Problem::conflict("restore_conflict", "O usuário já faz parte da empresa.").into(),
        );
    }
    // The roles and stores of the snapshot that still exist
    let role_ids: Vec<Uuid> = membership.roles.iter().map(|r| r.id).collect();
    membership.roles = members::existing_roles(tx.db(), &tenant, &role_ids).await?;
    membership.store_ids =
        members::existing_stores(tx.db(), &tenant, &membership.store_ids).await?;
    if membership
        .default_store_id
        .is_some_and(|s| !membership.store_ids.contains(&s))
    {
        let found = members::existing_stores(
            tx.db(),
            &tenant,
            &[membership.default_store_id.unwrap_or_default()],
        )
        .await?;
        if found.is_empty() {
            membership.default_store_id = None;
        }
    }
    members::insert(&mut tx, &membership).await?;
    tx.commit().await?;
    state.accesses.invalidate();
    let saved = members::find(&mut *state.db.acquire().await?, &tenant, id, false)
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
    let revisions = audit::revisions(&state.db, caller.company()?, members::ENTITY, id).await?;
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

type InvitationRow = (
    Uuid,
    String,
    Option<String>,
    Vec<Uuid>,
    Vec<Uuid>,
    String,
    DateTime<Utc>,
    DateTime<Utc>,
    Option<DateTime<Utc>>,
);

const INVITATION: &str = "select id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at from invitation where company_id = $1";

impl Invitation {
    fn of(
        (id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at): InvitationRow,
    ) -> Self {
        Invitation {
            id,
            email,
            name,
            role_ids,
            store_ids,
            status,
            expires_at,
            created_at,
            accepted_at,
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

async fn find_invitation(
    conn: &mut PgConnection,
    company: &str,
    id: Uuid,
) -> ApiResult<Invitation> {
    let sql = format!("{INVITATION} and id = $2 for update");
    let row: Option<InvitationRow> = sqlx::query_as(sqlx::AssertSqlSafe(sql))
        .bind(company)
        .bind(id)
        .fetch_optional(conn)
        .await?;
    row.map(Invitation::of)
        .ok_or_else(|| Problem::not_found().into())
}

async fn invitations(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, "users.read").await?;
    let sql = format!("{INVITATION} order by created_at desc, id desc");
    let rows: Vec<InvitationRow> = sqlx::query_as(sqlx::AssertSqlSafe(sql))
        .bind(caller.company()?)
        .fetch_all(&state.db)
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
    sqlx::query(
        "update invitation set token_hash = $1, expires_at = $2, status = 'pending' where id = $3",
    )
    .bind(opaque::hash(&token))
    .bind(tx.now + Duration::hours(hours))
    .bind(id)
    .execute(tx.db())
    .await?;
    let trade_name: String = sqlx::query_scalar("select trade_name from company where id = $1")
        .bind(&company)
        .fetch_one(tx.db())
        .await?;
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
        &tenant,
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
        &tenant,
        request.store_ids.as_deref().unwrap_or(&[]),
        "storeIds",
    )
    .await?;
    let member: bool = sqlx::query_scalar(
        "select exists (select 1 from custom_user u join user_company c on c.user_id = u.id where u.email = $1 and c.company_id = $2)",
    )
    .bind(&email)
    .bind(&tenant)
    .fetch_one(tx.db())
    .await?;
    if member {
        return Err(Problem::conflict("duplicate", "Este e-mail já faz parte da empresa.").into());
    }
    let live: bool = sqlx::query_scalar(
        "select exists (select 1 from invitation where company_id = $1 and email = $2 and status = 'pending' and expires_at > now())",
    )
    .bind(&tenant)
    .bind(&email)
    .fetch_one(tx.db())
    .await?;
    if live {
        return Err(Problem::conflict(
            "duplicate",
            "Já existe um convite pendente para este e-mail.",
        )
        .into());
    }
    // A pending one that expired gives way to the new one (unique pending per e-mail)
    sqlx::query("update invitation set status = 'expired' where company_id = $1 and email = $2 and status = 'pending'")
        .bind(&tenant)
        .bind(&email)
        .execute(tx.db())
        .await?;
    let id = ids::new_id();
    let role_ids: Vec<Uuid> = roles.iter().map(|r| r.id).collect();
    sqlx::query(
        "insert into invitation (id, company_id, email, name, role_ids, store_ids, token_hash, status, expires_at, created_at,
             created_by) values ($1, $2, $3, $4, $5, $6, $7, 'pending', $8, $8, $9)",
    )
    .bind(id)
    .bind(&tenant)
    .bind(&email)
    .bind(&request.name)
    .bind(&role_ids)
    .bind(&stores)
    .bind(opaque::hash(&opaque::generate()))
    .bind(tx.now)
    .bind(caller.user_id)
    .execute(tx.db())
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
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let tenant = tx.tenant.clone();
    let invitation = find_invitation(tx.db(), &tenant, id).await?;
    if invitation.status == "accepted" {
        return Err(Problem::conflict("conflict", "Este convite já foi aceito.").into());
    }
    sqlx::query("update invitation set status = 'revoked' where id = $1")
        .bind(id)
        .execute(tx.db())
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
