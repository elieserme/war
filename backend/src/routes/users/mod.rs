pub mod roles;

use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::StatusCode,
    routing::{delete, get, post},
};
use chrono::{DateTime, Duration, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, PgConnection, PgPool, Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_MOD, RevisionView, list_revisions, record_audit},
    auth::Caller,
    billing_limits::check_user_limit,
    crypto::new_opaque_token,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_email, new_id, normalize_email, now_utc},
    mail::Mailer,
    pagination::{PageQuery, PageResponse},
};
use crate::routes::auth::mfa::reset_user_mfa;

pub const MEMBERSHIP_ENTITY: &str = "Membership";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/users", get(list_users))
        .route("/v1/users/invitations", get(list_invitations).post(create_invitation))
        .route("/v1/users/invitations/{id}/resend", post(resend_invitation))
        .route("/v1/users/invitations/{id}", delete(revoke_invitation))
        .route("/v1/users/{id}", get(get_user).put(update_user))
        .route("/v1/users/{id}/revisions", get(user_revisions))
        .route("/v1/users/{id}/reset-mfa", post(reset_member_mfa))
        .merge(roles::routes())
}

#[derive(Debug, Clone, Serialize, ToSchema)]
pub struct RoleRef {
    pub id: Uuid,
    pub code: String,
    pub name: String,
}

#[derive(Debug, Clone)]
pub struct Membership {
    pub id: Uuid,
    pub user_id: Uuid,
    pub status: String,
    pub is_owner: bool,
    pub job_title: Option<String>,
    pub commission_percent: Decimal,
    pub default_store_id: Option<Uuid>,
    pub joined_at: DateTime<Utc>,
    pub roles: Vec<RoleRef>,
    pub store_ids: Vec<Uuid>,
}

impl Membership {
    pub fn has_role(&self, code: &str) -> bool {
        self.roles.iter().any(|r| r.code == code)
    }

    pub fn active_owner(&self) -> bool {
        self.has_role("owner") && self.status == "active"
    }

    pub fn role_codes(&self) -> Vec<String> {
        self.roles.iter().map(|r| r.code.clone()).collect()
    }

    pub fn snapshot(&self) -> Value {
        let stores: Vec<Value> = self
            .store_ids
            .iter()
            .map(|id| json!({ "id": id.to_string() }))
            .collect();
        let roles: Vec<Value> = self
            .roles
            .iter()
            .map(|r| json!({ "id": r.id.to_string(), "code": r.code, "name": r.name }))
            .collect();
        json!({
            "id": self.id.to_string(),
            "userId": self.user_id.to_string(),
            "status": self.status,
            "isOwner": self.is_owner,
            "jobTitle": self.job_title,
            "commissionPercent": format!("{:.4}", self.commission_percent.round_dp(4)),
            "defaultStoreId": self.default_store_id.map(|u| u.to_string()),
            "joinedAt": self.joined_at,
            "roles": roles,
            "stores": stores,
        })
    }
}

#[derive(Debug, FromRow)]
struct MembershipRow {
    id: Uuid,
    user_id: Uuid,
    status: String,
    is_owner: bool,
    job_title: Option<String>,
    commission_percent: Decimal,
    default_store_id: Option<Uuid>,
    joined_at: DateTime<Utc>,
}

fn dedup_uuids(ids: &[Uuid]) -> Vec<Uuid> {
    let mut list = ids.to_vec();
    list.sort();
    list.dedup();
    list
}

pub async fn existing_roles(
    conn: &mut PgConnection,
    tenant_id: &str,
    ids: &[Uuid],
) -> AppResult<Vec<RoleRef>> {
    if ids.is_empty() {
        return Ok(vec![]);
    }
    let rows: Vec<(Uuid, String, String)> = sqlx::query_as(
        r#"
        SELECT id, code, name FROM public.role
        WHERE tenant_id = $1 AND id = ANY($2)
        ORDER BY code
        "#,
    )
    .bind(tenant_id)
    .bind(ids)
    .fetch_all(conn)
    .await?;
    Ok(rows
        .into_iter()
        .map(|(id, code, name)| RoleRef { id, code, name })
        .collect())
}

async fn resolve_roles(
    conn: &mut PgConnection,
    tenant_id: &str,
    ids: &[Uuid],
    field: &str,
) -> AppResult<Vec<RoleRef>> {
    let wanted = dedup_uuids(ids);
    let found = existing_roles(conn, tenant_id, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(AppError::invalid_reference(field));
    }
    Ok(found)
}

pub async fn existing_stores(
    conn: &mut PgConnection,
    tenant_id: &str,
    ids: &[Uuid],
) -> AppResult<Vec<Uuid>> {
    if ids.is_empty() {
        return Ok(vec![]);
    }
    let rows: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.store WHERE tenant_id = $1 AND id = ANY($2) ORDER BY id",
    )
    .bind(tenant_id)
    .bind(ids)
    .fetch_all(conn)
    .await?;
    Ok(rows)
}

async fn resolve_stores(
    conn: &mut PgConnection,
    tenant_id: &str,
    ids: &[Uuid],
    field: &str,
) -> AppResult<Vec<Uuid>> {
    let wanted = dedup_uuids(ids);
    let found = existing_stores(conn, tenant_id, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(AppError::invalid_reference(field));
    }
    Ok(found)
}

async fn fill_memberships(
    conn: &mut PgConnection,
    tenant_id: &str,
    list: &mut [Membership],
) -> AppResult<()> {
    if list.is_empty() {
        return Ok(());
    }
    let ids: Vec<Uuid> = list.iter().map(|m| m.id).collect();
    let idx: HashMap<Uuid, usize> = list
        .iter()
        .enumerate()
        .map(|(i, m)| (m.id, i))
        .collect();

    let role_rows: Vec<(Uuid, Uuid, String, String)> = sqlx::query_as(
        r#"
        SELECT mr.membership_id, r.id, r.code, r.name
        FROM public.membership_role mr
        JOIN public.role r ON r.tenant_id = mr.tenant_id AND r.id = mr.role_id
        WHERE mr.tenant_id = $1 AND mr.membership_id = ANY($2)
        ORDER BY r.code
        "#,
    )
    .bind(tenant_id)
    .bind(&ids)
    .fetch_all(&mut *conn)
    .await?;
    for (mid, id, code, name) in role_rows {
        if let Some(&i) = idx.get(&mid) {
            list[i].roles.push(RoleRef { id, code, name });
        }
    }

    let store_rows: Vec<(Uuid, Uuid)> = sqlx::query_as(
        r#"
        SELECT membership_id, store_id
        FROM public.membership_store
        WHERE tenant_id = $1 AND membership_id = ANY($2)
        ORDER BY store_id
        "#,
    )
    .bind(tenant_id)
    .bind(&ids)
    .fetch_all(&mut *conn)
    .await?;
    for (mid, sid) in store_rows {
        if let Some(&i) = idx.get(&mid) {
            list[i].store_ids.push(sid);
        }
    }
    Ok(())
}

async fn find_membership(
    conn: &mut PgConnection,
    tenant_id: &str,
    id: Uuid,
    for_update: bool,
) -> AppResult<Option<Membership>> {
    let sql = if for_update {
        r#"
        SELECT id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
        FROM public.membership
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#
    } else {
        r#"
        SELECT id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
        FROM public.membership
        WHERE tenant_id = $1 AND id = $2
        "#
    };
    let row: Option<MembershipRow> = sqlx::query_as(sql)
        .bind(tenant_id)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?;
    let Some(r) = row else {
        return Ok(None);
    };
    let mut list = vec![Membership {
        id: r.id,
        user_id: r.user_id,
        status: r.status,
        is_owner: r.is_owner,
        job_title: r.job_title,
        commission_percent: r.commission_percent,
        default_store_id: r.default_store_id,
        joined_at: r.joined_at,
        roles: vec![],
        store_ids: vec![],
    }];
    fill_memberships(&mut *conn, tenant_id, &mut list).await?;
    Ok(list.into_iter().next())
}

async fn insert_links(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    membership_id: Uuid,
    role_ids: &[Uuid],
    store_ids: &[Uuid],
) -> AppResult<()> {
    for &rid in role_ids {
        sqlx::query(
            "INSERT INTO public.membership_role (tenant_id, membership_id, role_id) VALUES ($1, $2, $3)",
        )
        .bind(tenant_id)
        .bind(membership_id)
        .bind(rid)
        .execute(&mut **tx)
        .await?;
    }
    for &sid in store_ids {
        sqlx::query(
            "INSERT INTO public.membership_store (tenant_id, membership_id, store_id) VALUES ($1, $2, $3)",
        )
        .bind(tenant_id)
        .bind(membership_id)
        .bind(sid)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

async fn index_membership(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    m: &Membership,
) -> AppResult<()> {
    let codes = m.role_codes();
    sqlx::query(
        r#"
        INSERT INTO public.user_company (membership_id, user_id, company_id, status, roles)
        VALUES ($1, $2, $3, $4, $5)
        ON CONFLICT (membership_id) DO UPDATE
        SET status = EXCLUDED.status, roles = EXCLUDED.roles
        "#,
    )
    .bind(m.id)
    .bind(m.user_id)
    .bind(tenant_id)
    .bind(&m.status)
    .bind(&codes)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

#[allow(clippy::too_many_arguments)]
pub async fn create_membership(
    tx: &mut Transaction<'_, Postgres>,
    revision_id: &mut Option<i64>,
    tenant_id: &str,
    actor: Option<Uuid>,
    now: DateTime<Utc>,
    user_id: Uuid,
    mut roles: Vec<RoleRef>,
    store_ids: Vec<Uuid>,
    is_owner: bool,
) -> AppResult<Membership> {
    roles.sort_by(|a, b| a.code.cmp(&b.code));
    let m = Membership {
        id: new_id(),
        user_id,
        status: "active".to_string(),
        is_owner,
        job_title: None,
        commission_percent: Decimal::new(0, 4),
        default_store_id: None,
        joined_at: now,
        roles,
        store_ids: dedup_uuids(&store_ids),
    };

    sqlx::query(
        r#"
        INSERT INTO public.membership (
            tenant_id, id, user_id, status, is_owner, job_title, commission_percent,
            default_store_id, joined_at, created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $9, $10, $9, $10)
        "#,
    )
    .bind(tenant_id)
    .bind(m.id)
    .bind(m.user_id)
    .bind(&m.status)
    .bind(m.is_owner)
    .bind(&m.job_title)
    .bind(m.commission_percent)
    .bind(m.default_store_id)
    .bind(m.joined_at)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    let rids: Vec<Uuid> = m.roles.iter().map(|r| r.id).collect();
    insert_links(tx, tenant_id, m.id, &rids, &m.store_ids).await?;
    index_membership(tx, tenant_id, &m).await?;
    record_audit(
        tx,
        revision_id,
        tenant_id,
        actor,
        now,
        MEMBERSHIP_ENTITY,
        m.id,
        REV_ADD,
        &m.snapshot(),
    )
    .await?;
    Ok(m)
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MemberUserSummary {
    pub id: String,
    pub name: String,
    pub email: String,
    pub mfa_enabled: bool,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MemberRoleView {
    pub id: String,
    pub code: String,
    pub name: String,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MembershipView {
    pub id: String,
    pub user: Option<MemberUserSummary>,
    pub roles: Vec<MemberRoleView>,
    pub store_ids: Vec<String>,
    pub status: String,
    pub is_owner: bool,
    pub job_title: Option<String>,
    pub commission_percent: String,
    pub default_store_id: Option<String>,
    pub joined_at: DateTime<Utc>,
}

async fn render_memberships(
    pool: &PgPool,
    list: Vec<Membership>,
) -> AppResult<Vec<MembershipView>> {
    if list.is_empty() {
        return Ok(vec![]);
    }
    let user_ids: Vec<Uuid> = list.iter().map(|m| m.user_id).collect();
    let user_rows: Vec<(Uuid, String, String, bool)> = sqlx::query_as(
        r#"
        SELECT id, name, email, (totp_enabled_at IS NOT NULL) AS mfa_enabled
        FROM public.custom_user
        WHERE id = ANY($1)
        "#,
    )
    .bind(&user_ids)
    .fetch_all(pool)
    .await?;

    let users_map: HashMap<Uuid, MemberUserSummary> = user_rows
        .into_iter()
        .map(|(id, name, email, mfa_enabled)| {
            (
                id,
                MemberUserSummary {
                    id: id.to_string(),
                    name,
                    email,
                    mfa_enabled,
                },
            )
        })
        .collect();

    Ok(list
        .into_iter()
        .map(|m| MembershipView {
            id: m.id.to_string(),
            user: users_map.get(&m.user_id).map(|u| MemberUserSummary {
                id: u.id.clone(),
                name: u.name.clone(),
                email: u.email.clone(),
                mfa_enabled: u.mfa_enabled,
            }),
            roles: m
                .roles
                .into_iter()
                .map(|r| MemberRoleView {
                    id: r.id.to_string(),
                    code: r.code,
                    name: r.name,
                })
                .collect(),
            store_ids: m.store_ids.into_iter().map(|s| s.to_string()).collect(),
            status: m.status,
            is_owner: m.is_owner,
            job_title: m.job_title,
            commission_percent: format!("{:.4}", m.commission_percent.round_dp(4)),
            default_store_id: m.default_store_id.map(|u| u.to_string()),
            joined_at: m.joined_at,
        })
        .collect())
}

async fn load_membership_view(pool: &PgPool, tenant: &str, id: Uuid) -> AppResult<MembershipView> {
    let mut conn = pool.acquire().await?;
    let m = find_membership(&mut conn, tenant, id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    let mut views = render_memberships(pool, vec![m]).await?;
    Ok(views.remove(0))
}

#[utoipa::path(
    get,
    path = "/v1/users",
    tag = "users",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Lista paginada de usuários da empresa", body = [MembershipView]))
)]
pub async fn list_users(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<MembershipView>> {
    let tenant = caller.allow("users.read")?;
    let (page, size) = query.paging()?;

    let total: i64 =
        sqlx::query_scalar("SELECT COUNT(*) FROM public.membership WHERE tenant_id = $1")
            .bind(tenant)
            .fetch_one(&state.db)
            .await?;

    let rows: Vec<MembershipRow> = sqlx::query_as(
        r#"
        SELECT id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
        FROM public.membership
        WHERE tenant_id = $1
        ORDER BY joined_at, id
        LIMIT $2 OFFSET $3
        "#,
    )
    .bind(tenant)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let mut list: Vec<Membership> = rows
        .into_iter()
        .map(|r| Membership {
            id: r.id,
            user_id: r.user_id,
            status: r.status,
            is_owner: r.is_owner,
            job_title: r.job_title,
            commission_percent: r.commission_percent,
            default_store_id: r.default_store_id,
            joined_at: r.joined_at,
            roles: vec![],
            store_ids: vec![],
        })
        .collect();
    {
        let mut conn = state.db.acquire().await?;
        fill_memberships(&mut conn, tenant, &mut list).await?;
    }
    let items = render_memberships(&state.db, list).await?;

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/users".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/users/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do vínculo")),
    responses((status = 200, description = "Usuário da empresa", body = MembershipView))
)]
pub async fn get_user(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<MembershipView>> {
    let tenant = caller.allow("users.read")?;
    Ok(Json(load_membership_view(&state.db, tenant, id).await?))
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UpdateMemberRequest {
    pub role_ids: Option<Vec<Uuid>>,
    pub store_ids: Option<Vec<Uuid>>,
    pub status: Option<String>,
    pub job_title: Option<String>,
    pub commission_percent: Option<Decimal>,
    pub default_store_id: Option<Uuid>,
}

async fn require_role_subset(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    caller: &Caller,
    roles: &[RoleRef],
) -> AppResult<()> {
    if caller.access.owner || roles.is_empty() {
        return Ok(());
    }
    let rids: Vec<Uuid> = roles.iter().map(|r| r.id).collect();
    let perms: Vec<String> = sqlx::query_scalar(
        "SELECT DISTINCT unnest(permission_codes) FROM public.role WHERE tenant_id = $1 AND id = ANY($2)",
    )
    .bind(tenant_id)
    .bind(&rids)
    .fetch_all(&mut **tx)
    .await?;

    for code in perms {
        if !caller.can(&code) {
            return Err(AppError::forbidden(
                "forbidden",
                "Você não pode atribuir perfis com permissões que não possui.",
            ));
        }
    }
    Ok(())
}

#[utoipa::path(
    put,
    path = "/v1/users/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do vínculo")),
    request_body = UpdateMemberRequest,
    responses((status = 200, description = "Vínculo atualizado", body = MembershipView))
)]
pub async fn update_user(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<UpdateMemberRequest>,
) -> AppResult<Json<MembershipView>> {
    let tenant = caller.allow("users.update")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    if req.role_ids.is_none() {
        errs.add("roleIds", "não deve ser nulo");
    }
    if let Some(st) = req.status.as_deref() {
        if st != "active" && st != "suspended" {
            errs.add("status", "deve corresponder a \"active|suspended\"");
        }
    }
    if let Some(jt) = req.job_title.as_deref() {
        if jt.chars().count() > 255 {
            errs.add("jobTitle", "deve ter no máximo 255 caracteres");
        }
    }
    if let Some(cp) = req.commission_percent {
        if cp.is_sign_negative() {
            errs.add("commissionPercent", "deve ser maior que ou igual à 0");
        }
        if cp > Decimal::from(100) {
            errs.add("commissionPercent", "deve ser menor que ou igual à 100");
        }
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let before = find_membership(&mut tx, tenant, id, true)
        .await?
        .ok_or_else(AppError::not_found)?;

    let role_ids_in = req.role_ids.unwrap_or_default();
    let roles = resolve_roles(&mut tx, tenant, &role_ids_in, "roleIds").await?;
    let owner_after = roles.iter().any(|r| r.code == "owner");

    if !caller.access.owner && before.has_role("owner") {
        return Err(AppError::forbidden(
            "forbidden",
            "Só um proprietário pode alterar um proprietário.",
        ));
    }
    if before.has_role("owner") != owner_after && !caller.access.owner {
        return Err(AppError::forbidden(
            "forbidden",
            "Só um proprietário pode dar ou tirar o perfil owner.",
        ));
    }
    require_role_subset(&mut tx, tenant, &caller, &roles).await?;

    let store_ids_in = req.store_ids.unwrap_or_default();
    let stores = resolve_stores(&mut tx, tenant, &store_ids_in, "storeIds").await?;
    if let Some(def_store) = req.default_store_id {
        let found = existing_stores(&mut tx, tenant, &[def_store]).await?;
        if found.is_empty() {
            return Err(AppError::invalid_reference("defaultStoreId"));
        }
    }

    let next_status = req.status.unwrap_or_else(|| before.status.clone());
    if before.active_owner() && !(owner_after && next_status == "active") {
        let owners: i64 = sqlx::query_scalar(
            r#"
            SELECT COUNT(*) FROM public.membership m
            JOIN public.membership_role mr ON mr.tenant_id = m.tenant_id AND mr.membership_id = m.id
            JOIN public.role r ON r.tenant_id = mr.tenant_id AND r.id = mr.role_id
            WHERE m.tenant_id = $1 AND m.status = 'active' AND r.code = 'owner'
            "#,
        )
        .bind(tenant)
        .fetch_one(&mut *tx)
        .await?;
        if owners <= 1 {
            return Err(AppError::conflict(
                "last_owner",
                "A empresa precisa de ao menos um proprietário ativo.",
            ));
        }
    }

    let mut after = before.clone();
    after.roles = roles;
    after.store_ids = stores;
    after.status = next_status;
    after.job_title = req.job_title;
    after.default_store_id = req.default_store_id;
    after.commission_percent = req
        .commission_percent
        .map(|d| d.round_dp(4))
        .unwrap_or_else(|| Decimal::new(0, 4));

    sqlx::query(
        r#"
        UPDATE public.membership
        SET status = $1, job_title = $2, commission_percent = $3, default_store_id = $4,
            updated_at = $5, updated_by = $6
        WHERE tenant_id = $7 AND id = $8
        "#,
    )
    .bind(&after.status)
    .bind(&after.job_title)
    .bind(after.commission_percent)
    .bind(after.default_store_id)
    .bind(now)
    .bind(caller.user_id)
    .bind(tenant)
    .bind(after.id)
    .execute(&mut *tx)
    .await?;

    sqlx::query(
        "DELETE FROM public.membership_role WHERE tenant_id = $1 AND membership_id = $2",
    )
    .bind(tenant)
    .bind(after.id)
    .execute(&mut *tx)
    .await?;
    sqlx::query(
        "DELETE FROM public.membership_store WHERE tenant_id = $1 AND membership_id = $2",
    )
    .bind(tenant)
    .bind(after.id)
    .execute(&mut *tx)
    .await?;

    let rids: Vec<Uuid> = after.roles.iter().map(|r| r.id).collect();
    insert_links(&mut tx, tenant, after.id, &rids, &after.store_ids).await?;
    index_membership(&mut tx, tenant, &after).await?;

    let after_snap = after.snapshot();
    if after_snap != before.snapshot() {
        let mut rev_id = None;
        record_audit(
            &mut tx,
            &mut rev_id,
            tenant,
            Some(caller.user_id),
            now,
            MEMBERSHIP_ENTITY,
            after.id,
            REV_MOD,
            &after_snap,
        )
        .await?;
    }

    if after.status != "active" {
        sqlx::query(
            r#"
            UPDATE public.refresh_token
            SET revoked_at = $1
            WHERE user_id = $2 AND company_id = $3 AND revoked_at IS NULL
            "#,
        )
        .bind(now)
        .bind(after.user_id)
        .bind(tenant)
        .execute(&mut *tx)
        .await?;
    } else if before.status != "active" {
        check_user_limit(&mut tx, tenant).await?;
    }

    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, tenant).await;
    Ok(Json(load_membership_view(&state.db, tenant, id).await?))
}

#[utoipa::path(
    get,
    path = "/v1/users/{id}/revisions",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do vínculo")),
    responses((status = 200, description = "Histórico de alterações", body = [RevisionView]))
)]
pub async fn user_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("users.audit")?;
    let revs = list_revisions(&state.db, tenant, MEMBERSHIP_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

#[utoipa::path(
    post,
    path = "/v1/users/{id}/reset-mfa",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do vínculo")),
    responses(
        (status = 200, description = "MFA redefinido", body = MembershipView),
        (status = 403, description = "Apenas proprietário ou usuário multi-empresa"),
        (status = 409, description = "MFA inativo ou tentativa em si mesmo")
    )
)]
pub async fn reset_member_mfa(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<MembershipView>> {
    let tenant = caller.allow("users.update")?;
    caller.require_writable()?;
    if !caller.access.owner {
        return Err(AppError::forbidden(
            "forbidden",
            "Só um proprietário pode desativar o segundo fator de outro usuário.",
        ));
    }

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let m = find_membership(&mut tx, tenant, id, true)
        .await?
        .ok_or_else(AppError::not_found)?;

    if m.status != "active" {
        return Err(AppError::conflict(
            "membership_inactive",
            "Só para um usuário ativo na empresa.",
        ));
    }
    if m.user_id == caller.user_id {
        return Err(AppError::conflict(
            "self",
            "Para desativar o seu segundo fator, use Minha conta > Segurança.",
        ));
    }

    let other_company: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.user_company WHERE user_id = $1 AND company_id <> $2 AND status = 'active')",
    )
    .bind(m.user_id)
    .bind(tenant)
    .fetch_one(&mut *tx)
    .await?;
    if other_company {
        return Err(AppError::forbidden(
            "multi_company_user",
            "Este usuário pertence a mais de uma empresa; o segundo fator só pode ser redefinido pelo próprio usuário ou pelo suporte da plataforma.",
        ));
    }

    let was_enabled = reset_user_mfa(&mut tx, m.user_id, now).await?;
    if !was_enabled {
        return Err(AppError::conflict(
            "mfa_disabled",
            "O segundo fator deste usuário não está ativo.",
        ));
    }

    let mut snap = m.snapshot();
    if let Some(obj) = snap.as_object_mut() {
        obj.insert("mfaResetAt".to_string(), json!(now));
    }
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        MEMBERSHIP_ENTITY,
        m.id,
        REV_MOD,
        &snap,
    )
    .await?;

    let (member_name, member_email): (String, String) =
        sqlx::query_as("SELECT name, email FROM public.custom_user WHERE id = $1")
            .bind(m.user_id)
            .fetch_one(&mut *tx)
            .await?;
    let owner_name: String =
        sqlx::query_scalar("SELECT name FROM public.custom_user WHERE id = $1")
            .bind(caller.user_id)
            .fetch_one(&mut *tx)
            .await?;
    let trade_name: String =
        sqlx::query_scalar("SELECT trade_name FROM public.company WHERE id = $1")
            .bind(tenant)
            .fetch_one(&mut *tx)
            .await?;

    Mailer::enqueue(
        &mut *tx,
        Some(tenant),
        &member_email,
        "mfa_disabled",
        &json!({
            "name": member_name,
            "by": format!("{owner_name}, proprietário de {trade_name}"),
            "link": format!("{}/account/security", state.settings.web_url.trim_end_matches('/')),
        }),
    )
    .await?;

    tx.commit().await?;
    Ok(Json(load_membership_view(&state.db, tenant, id).await?))
}

// ---- Invitations (/v1/users/invitations)

#[derive(Debug, FromRow)]
struct InvitationRow {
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

impl InvitationRow {
    fn current_status(&self) -> String {
        if self.status == "pending" && self.expires_at <= now_utc() {
            "expired".to_string()
        } else {
            self.status.clone()
        }
    }

    fn into_view(self) -> InvitationView {
        let status = self.current_status();
        InvitationView {
            id: self.id.to_string(),
            email: self.email,
            name: self.name,
            role_ids: self.role_ids.into_iter().map(|u| u.to_string()).collect(),
            store_ids: self.store_ids.into_iter().map(|u| u.to_string()).collect(),
            status,
            expires_at: self.expires_at,
            created_at: self.created_at,
            accepted_at: self.accepted_at,
        }
    }
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InvitationView {
    pub id: String,
    pub email: String,
    pub name: Option<String>,
    pub role_ids: Vec<String>,
    pub store_ids: Vec<String>,
    pub status: String,
    pub expires_at: DateTime<Utc>,
    pub created_at: DateTime<Utc>,
    pub accepted_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CreateInvitationRequest {
    pub email: Option<String>,
    pub name: Option<String>,
    pub role_ids: Option<Vec<Uuid>>,
    pub store_ids: Option<Vec<Uuid>>,
}

async fn find_invitation_for_update(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
) -> AppResult<InvitationRow> {
    sqlx::query_as(
        r#"
        SELECT id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
        FROM public.invitation
        WHERE company_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut **tx)
    .await?
    .ok_or_else(AppError::not_found)
}

async fn send_invitation_email(
    state: &AppState,
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
    email: &str,
    name: Option<&str>,
    now: DateTime<Utc>,
) -> AppResult<()> {
    let (token, hash) = new_opaque_token();
    let hours = state.settings.invite_ttl_hours;
    let expires = now + Duration::hours(hours);

    sqlx::query(
        r#"
        UPDATE public.invitation
        SET token_hash = $1, expires_at = $2, status = 'pending'
        WHERE id = $3
        "#,
    )
    .bind(&hash)
    .bind(expires)
    .bind(id)
    .execute(&mut **tx)
    .await?;

    let trade_name: String =
        sqlx::query_scalar("SELECT trade_name FROM public.company WHERE id = $1")
            .bind(tenant)
            .fetch_one(&mut **tx)
            .await?;

    Mailer::enqueue(
        &mut **tx,
        Some(tenant),
        email,
        "invite",
        &json!({
            "name": name.unwrap_or_default(),
            "company": trade_name,
            "link": format!("{}/auth/accept-invite?token={token}", state.settings.web_url.trim_end_matches('/')),
            "hours": hours.to_string(),
        }),
    )
    .await?;
    Ok(())
}

#[utoipa::path(
    get,
    path = "/v1/users/invitations",
    tag = "users",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Convites da empresa", body = [InvitationView]))
)]
pub async fn list_invitations(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<Vec<InvitationView>>> {
    let tenant = caller.allow("users.read")?;
    let rows: Vec<InvitationRow> = sqlx::query_as(
        r#"
        SELECT id, email, name, role_ids, store_ids, status, expires_at, created_at, accepted_at
        FROM public.invitation
        WHERE company_id = $1
        ORDER BY created_at DESC, id DESC
        "#,
    )
    .bind(tenant)
    .fetch_all(&state.db)
    .await?;
    Ok(Json(rows.into_iter().map(InvitationRow::into_view).collect()))
}

#[utoipa::path(
    post,
    path = "/v1/users/invitations",
    tag = "users",
    security(("bearerAuth" = [])),
    request_body = CreateInvitationRequest,
    responses(
        (status = 201, description = "Convite criado", body = InvitationView),
        (status = 409, description = "Já é membro ou convite pendente")
    )
)]
pub async fn create_invitation(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<CreateInvitationRequest>,
) -> AppResult<(StatusCode, Json<InvitationView>)> {
    let tenant = caller.allow("users.invite")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    match req.email.as_deref() {
        Some(e) if !e.trim().is_empty() => {
            if !is_valid_email(e) {
                errs.add("email", "e-mail inválido");
            }
            if e.chars().count() > 255 {
                errs.add("email", "deve ter no máximo 255 caracteres");
            }
        }
        _ => errs.add("email", "obrigatório"),
    }
    if let Some(n) = req.name.as_deref() {
        if n.chars().count() > 255 {
            errs.add("name", "deve ter no máximo 255 caracteres");
        }
    }
    if req.role_ids.as_ref().is_none_or(|v| v.is_empty()) {
        errs.add("roleIds", "não deve estar vazio");
    }
    errs.check()?;

    let email = normalize_email(req.email.as_deref().unwrap());
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let role_ids_in = req.role_ids.unwrap_or_default();
    let roles = resolve_roles(&mut tx, tenant, &role_ids_in, "roleIds").await?;
    if roles.iter().any(|r| r.code == "owner") && !caller.access.owner {
        return Err(AppError::forbidden(
            "forbidden",
            "Só um proprietário pode convidar outro proprietário.",
        ));
    }
    require_role_subset(&mut tx, tenant, &caller, &roles).await?;
    let stores = resolve_stores(&mut tx, tenant, &req.store_ids.unwrap_or_default(), "storeIds").await?;

    let is_member: bool = sqlx::query_scalar(
        r#"
        SELECT EXISTS (
            SELECT 1 FROM public.user_company uc
            JOIN public.custom_user u ON u.id = uc.user_id
            WHERE u.email = $1 AND uc.company_id = $2
        )
        "#,
    )
    .bind(&email)
    .bind(tenant)
    .fetch_one(&mut *tx)
    .await?;
    if is_member {
        return Err(AppError::conflict(
            "duplicate",
            "Este e-mail já faz parte da empresa.",
        ));
    }

    let has_live: bool = sqlx::query_scalar(
        r#"
        SELECT EXISTS (
            SELECT 1 FROM public.invitation
            WHERE company_id = $1 AND email = $2 AND status = 'pending' AND expires_at > now()
        )
        "#,
    )
    .bind(tenant)
    .bind(&email)
    .fetch_one(&mut *tx)
    .await?;
    if has_live {
        return Err(AppError::conflict(
            "duplicate",
            "Já existe um convite pendente para este e-mail.",
        ));
    }

    sqlx::query(
        r#"
        UPDATE public.invitation
        SET status = 'expired'
        WHERE company_id = $1 AND email = $2 AND status = 'pending' AND expires_at <= now()
        "#,
    )
    .bind(tenant)
    .bind(&email)
    .execute(&mut *tx)
    .await?;

    let id = new_id();
    let (_, placeholder_hash) = new_opaque_token();
    let rids: Vec<Uuid> = roles.iter().map(|r| r.id).collect();
    sqlx::query(
        r#"
        INSERT INTO public.invitation (
            id, company_id, email, name, role_ids, store_ids, token_hash, status, expires_at, created_at, created_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, 'pending', $8, $8, $9)
        "#,
    )
    .bind(id)
    .bind(tenant)
    .bind(&email)
    .bind(&req.name)
    .bind(&rids)
    .bind(&stores)
    .bind(&placeholder_hash)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    send_invitation_email(&state, &mut tx, tenant, id, &email, req.name.as_deref(), now).await?;
    check_user_limit(&mut tx, tenant).await?;
    let inv = find_invitation_for_update(&mut tx, tenant, id).await?;
    tx.commit().await?;
    Ok((StatusCode::CREATED, Json(inv.into_view())))
}

#[utoipa::path(
    post,
    path = "/v1/users/invitations/{id}/resend",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do convite")),
    responses((status = 200, description = "Convite reenviado", body = InvitationView))
)]
pub async fn resend_invitation(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InvitationView>> {
    let tenant = caller.allow("users.invite")?;
    caller.require_writable()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let inv = find_invitation_for_update(&mut tx, tenant, id).await?;
    let cur = inv.current_status();
    let was_expired = cur == "expired";
    match cur.as_str() {
        "pending" | "expired" => {}
        "accepted" => return Err(AppError::conflict("conflict", "Este convite já foi aceito.")),
        _ => return Err(AppError::conflict("conflict", "Este convite já foi revogado.")),
    }

    send_invitation_email(
        &state,
        &mut tx,
        tenant,
        id,
        &inv.email,
        inv.name.as_deref(),
        now,
    )
    .await?;
    let updated = find_invitation_for_update(&mut tx, tenant, id).await?;
    if was_expired {
        check_user_limit(&mut tx, tenant).await?;
    }
    tx.commit().await?;
    Ok(Json(updated.into_view()))
}

#[utoipa::path(
    delete,
    path = "/v1/users/invitations/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do convite")),
    responses((status = 204, description = "Convite revogado"))
)]
pub async fn revoke_invitation(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("users.invite")?;
    caller.require_writable()?;

    let mut tx = state.db.begin().await?;
    let inv = find_invitation_for_update(&mut tx, tenant, id).await?;
    if inv.status == "accepted" {
        return Err(AppError::conflict("conflict", "Este convite já foi aceito."));
    }
    sqlx::query("UPDATE public.invitation SET status = 'revoked' WHERE id = $1")
        .bind(id)
        .execute(&mut *tx)
        .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}
