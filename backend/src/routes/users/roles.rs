use std::collections::BTreeMap;
use std::sync::{Arc, OnceLock};

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Utc};
use regex::Regex;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::FromRow;
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::catalog::{PERMISSIONS, is_known_permission};
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
    pagination::{PageQuery, PageResponse, search_pattern},
};

const ROLE_ENTITY: &str = "Role";

fn role_code_regex() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"^[a-z][a-z0-9_]{1,49}$").unwrap())
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/roles", get(list_roles).post(create_role))
        .route("/v1/roles/trash", get(trash_roles))
        .route(
            "/v1/roles/{id}",
            get(get_role).put(update_role).delete(delete_role),
        )
        .route("/v1/roles/{id}/restore", post(restore_role))
        .route("/v1/roles/{id}/revisions", get(role_revisions))
        .route("/v1/permissions", get(list_permissions))
}

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RoleView {
    pub id: Uuid,
    pub code: String,
    pub name: String,
    pub description: Option<String>,
    pub is_system: bool,
    pub permission_codes: Vec<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RoleRequest {
    pub code: Option<String>,
    pub name: Option<String>,
    pub description: Option<String>,
    pub permission_codes: Option<Vec<String>>,
}

fn validate_role_input(
    caller: &Caller,
    req: &RoleRequest,
    existing: Option<&RoleView>,
) -> AppResult<(String, String, Option<String>, Vec<String>)> {
    let code = req.code.as_deref().unwrap_or_default().to_string();
    if let Some(ex) = existing {
        if ex.code == "owner" {
            return Err(AppError::conflict(
                "conflict",
                "O perfil owner não pode ser alterado.",
            ));
        }
        if ex.is_system && ex.code != code {
            return Err(AppError::invalid(
                "code",
                "O código de um perfil de sistema não pode ser alterado.",
            ));
        }
        if !caller.access.owner {
            for perm in &ex.permission_codes {
                if !caller.can(perm) {
                    return Err(AppError::forbidden(
                        "forbidden",
                        "Você não pode alterar um perfil com permissões que não possui.",
                    ));
                }
            }
        }
    }

    let mut errs = ValidationErrors::new();
    if let Some(name) = req.name.as_deref() {
        if name.chars().count() > 255 {
            errs.add("name", "deve ter no máximo 255 caracteres");
        }
    }
    if let Some(desc) = req.description.as_deref() {
        if desc.chars().count() > 1000 {
            errs.add("description", "deve ter no máximo 1000 caracteres");
        }
    }
    errs.check()?;

    if !role_code_regex().is_match(&code) {
        return Err(AppError::invalid(
            "code",
            "Use de 2 a 50 letras minúsculas, números ou _, começando por uma letra.",
        ));
    }
    let name = req.name.as_deref().unwrap_or_default().trim().to_string();
    if name.is_empty() {
        return Err(AppError::invalid("name", "Informe o nome."));
    }

    let mut codes = req.permission_codes.clone().unwrap_or_default();
    codes.sort();
    codes.dedup();

    let unknown: Vec<&str> = codes
        .iter()
        .map(String::as_str)
        .filter(|c| !is_known_permission(c))
        .collect();
    if !unknown.is_empty() {
        return Err(AppError::invalid(
            "permissionCodes",
            format!("Permissões desconhecidas: {}", unknown.join(", ")),
        ));
    }
    if !caller.access.owner {
        for perm in &codes {
            if !caller.can(perm) {
                return Err(AppError::forbidden(
                    "forbidden",
                    "Você não pode atribuir permissões que não possui.",
                ));
            }
        }
    }

    Ok((code, name, req.description.clone(), codes))
}

fn role_snapshot(r: &RoleView) -> Value {
    json!({
        "id": r.id,
        "code": r.code,
        "name": r.name,
        "description": r.description,
        "isSystem": r.is_system,
        "permissionCodes": r.permission_codes,
        "createdAt": r.created_at,
        "updatedAt": r.updated_at,
    })
}

#[utoipa::path(
    get,
    path = "/v1/roles",
    tag = "users",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Lista paginada de perfis", body = [RoleView]))
)]
pub async fn list_roles(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RoleView>> {
    let tenant = caller.allow("roles.read")?;
    let (page, size) = query.paging()?;
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.role
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(code) LIKE public.search_text($3)
               OR public.search_text(name) LIKE public.search_text($3))
        "#,
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let items: Vec<RoleView> = sqlx::query_as(
        r#"
        SELECT id, code, name, description, is_system, permission_codes, created_at, updated_at
        FROM public.role
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(code) LIKE public.search_text($3)
               OR public.search_text(name) LIKE public.search_text($3))
        ORDER BY code, id
        LIMIT $4 OFFSET $5
        "#,
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/roles".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/roles/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do perfil")),
    responses((status = 200, description = "Perfil encontrado", body = RoleView))
)]
pub async fn get_role(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<RoleView>> {
    let tenant = caller.allow("roles.read")?;
    let role: RoleView = sqlx::query_as(
        r#"
        SELECT id, code, name, description, is_system, permission_codes, created_at, updated_at
        FROM public.role
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(role))
}

#[utoipa::path(
    post,
    path = "/v1/roles",
    tag = "users",
    security(("bearerAuth" = [])),
    request_body = RoleRequest,
    responses((status = 201, description = "Perfil criado", body = RoleView))
)]
pub async fn create_role(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<RoleRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("roles.create")?;
    caller.require_writable()?;
    let (code, name, description, perms) = validate_role_input(&caller, &req, None)?;

    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let created: RoleView = sqlx::query_as(
        r#"
        INSERT INTO public.role (tenant_id, id, code, name, description, is_system, permission_codes, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, false, $6, $7, $8, $7, $8)
        RETURNING id, code, name, description, is_system, permission_codes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(&description)
    .bind(&perms)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ROLE_ENTITY,
        created.id,
        REV_ADD,
        &role_snapshot(&created),
    )
    .await?;

    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, tenant).await;

    let mut res = (StatusCode::CREATED, Json(created)).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/roles/{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    put,
    path = "/v1/roles/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do perfil")),
    request_body = RoleRequest,
    responses((status = 200, description = "Perfil atualizado", body = RoleView))
)]
pub async fn update_role(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<RoleRequest>,
) -> AppResult<Json<RoleView>> {
    let tenant = caller.allow("roles.update")?;
    caller.require_writable()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: RoleView = sqlx::query_as(
        r#"
        SELECT id, code, name, description, is_system, permission_codes, created_at, updated_at
        FROM public.role
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let (code, name, description, perms) = validate_role_input(&caller, &req, Some(&existing))?;
    let updated: RoleView = sqlx::query_as(
        r#"
        UPDATE public.role
        SET code = $3, name = $4, description = $5, permission_codes = $6, updated_at = $7, updated_by = $8
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, code, name, description, is_system, permission_codes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(&description)
    .bind(&perms)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ROLE_ENTITY,
        updated.id,
        REV_MOD,
        &role_snapshot(&updated),
    )
    .await?;

    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, tenant).await;
    Ok(Json(updated))
}

#[utoipa::path(
    delete,
    path = "/v1/roles/{id}",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do perfil")),
    responses(
        (status = 204, description = "Perfil excluído"),
        (status = 409, description = "Perfil de sistema ou em uso")
    )
)]
pub async fn delete_role(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("roles.delete")?;
    caller.require_writable()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: RoleView = sqlx::query_as(
        r#"
        SELECT id, code, name, description, is_system, permission_codes, created_at, updated_at
        FROM public.role
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.is_system {
        return Err(AppError::conflict(
            "cannot_delete",
            "Perfis de sistema não podem ser excluídos.",
        ));
    }

    sqlx::query("DELETE FROM public.role WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ROLE_ENTITY,
        existing.id,
        REV_DEL,
        &role_snapshot(&existing),
    )
    .await?;

    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, tenant).await;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/roles/trash",
    tag = "users",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Perfis excluídos", body = [RevisionView]))
)]
pub async fn trash_roles(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("roles.delete")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, ROLE_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/roles/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/roles/{id}/restore",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do perfil excluído")),
    responses((status = 200, description = "Perfil restaurado", body = RoleView))
)]
pub async fn restore_role(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<RoleView>> {
    let tenant = caller.allow("roles.delete")?;
    caller.require_writable()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let last: Option<(i16, Value)> = sqlx::query_as(
        r#"
        SELECT r.rev_type, r.data
        FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3
        ORDER BY r.revision_id DESC
        LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(ROLE_ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((rev_type, data)) = last else {
        return Err(AppError::not_found());
    };
    if rev_type != REV_DEL {
        return Err(AppError::conflict("conflict", "Este registro não está na lixeira."));
    }

    let code = data
        .get("code")
        .and_then(|v| v.as_str())
        .unwrap_or_default()
        .to_string();
    let name = data
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or_default()
        .to_string();
    let description = data
        .get("description")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let perms: Vec<String> = data
        .get("permissionCodes")
        .and_then(|v| v.as_array())
        .map(|arr| {
            arr.iter()
                .filter_map(|x| x.as_str().map(ToOwned::to_owned))
                .collect()
        })
        .unwrap_or_default();

    let restored: RoleView = sqlx::query_as(
        r#"
        INSERT INTO public.role (tenant_id, id, code, name, description, is_system, permission_codes, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, false, $6, $7, $8, $7, $8)
        RETURNING id, code, name, description, is_system, permission_codes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(&description)
    .bind(&perms)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ROLE_ENTITY,
        restored.id,
        REV_ADD,
        &role_snapshot(&restored),
    )
    .await?;

    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, tenant).await;
    Ok(Json(restored))
}

#[utoipa::path(
    get,
    path = "/v1/roles/{id}/revisions",
    tag = "users",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do perfil")),
    responses((status = 200, description = "Histórico do perfil", body = [RevisionView]))
)]
pub async fn role_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("roles.audit")?;
    let revs = list_revisions(&state.db, tenant, ROLE_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

#[derive(Debug, Serialize, ToSchema)]
pub struct PermissionItem {
    pub code: &'static str,
    pub description: &'static str,
}

#[derive(Debug, Serialize, ToSchema)]
pub struct PermissionModuleGroup {
    pub module: &'static str,
    pub permissions: Vec<PermissionItem>,
}

#[utoipa::path(
    get,
    path = "/v1/permissions",
    tag = "users",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Catálogo de permissões por módulo", body = [PermissionModuleGroup]))
)]
pub async fn list_permissions(caller: Caller) -> AppResult<Json<Vec<PermissionModuleGroup>>> {
    let _ = caller.allow("roles.read")?;
    let mut by_module: BTreeMap<&'static str, Vec<PermissionItem>> = BTreeMap::new();
    for p in PERMISSIONS {
        by_module.entry(p.module).or_default().push(PermissionItem {
            code: p.code,
            description: p.description,
        });
    }
    let groups = by_module
        .into_iter()
        .map(|(module, mut permissions)| {
            permissions.sort_by(|a, b| a.code.cmp(b.code));
            PermissionModuleGroup {
                module,
                permissions,
            }
        })
        .collect();
    Ok(Json(groups))
}
