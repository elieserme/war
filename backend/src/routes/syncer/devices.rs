use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, put},
};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgPool};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::now_utc,
};

const USERS_READ: &str = "users.read";
const USERS_UPDATE: &str = "users.update";

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/sync/devices", get(list_devices))
        .route(
            "/v1/sync/devices/{id}",
            put(put_device).get(get_device).delete(delete_device),
        )
}

#[derive(Debug, Clone, FromRow)]
struct DeviceRow {
    id: Uuid,
    user_id: Uuid,
    number: i32,
    platform: String,
    name: Option<String>,
    app_version: Option<String>,
    push_token: Option<String>,
    pending: i32,
    last_seen_at: DateTime<Utc>,
    revoked_at: Option<DateTime<Utc>>,
    created_at: DateTime<Utc>,
}

const DEVICE_COLUMNS: &str = "id, user_id, number, platform, name, app_version, push_token, pending, last_seen_at, revoked_at, created_at";

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SyncDeviceView {
    pub id: Uuid,
    pub user_id: Uuid,
    pub number: i32,
    pub platform: String,
    pub name: Option<String>,
    pub app_version: Option<String>,
    pub has_push_token: bool,
    pub pending: i32,
    pub last_seen_at: DateTime<Utc>,
    pub revoked_at: Option<DateTime<Utc>>,
    pub created_at: DateTime<Utc>,
}

impl From<DeviceRow> for SyncDeviceView {
    fn from(d: DeviceRow) -> Self {
        let has_push_token = d
            .push_token
            .as_deref()
            .map(|s| !s.is_empty())
            .unwrap_or(false);
        Self {
            id: d.id,
            user_id: d.user_id,
            number: d.number,
            platform: d.platform,
            name: d.name,
            app_version: d.app_version,
            has_push_token,
            pending: d.pending,
            last_seen_at: d.last_seen_at,
            revoked_at: d.revoked_at,
            created_at: d.created_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SyncDeviceInput {
    pub platform: String,
    pub name: Option<String>,
    pub app_version: Option<String>,
    pub push_token: Option<String>,
    pub pending: Option<i64>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct ListDevicesQuery {
    pub user_id: Option<Uuid>,
    pub include_revoked: Option<bool>,
}

fn err_revoked() -> AppError {
    AppError::unauthorized(
        "device_revoked",
        "Este aparelho foi desconectado: entre de novo.",
    )
}

fn err_other_users() -> AppError {
    AppError::conflict(
        "device_conflict",
        "Este aparelho está registrado para outro usuário.",
    )
}

/// Validates optional `X-Device-Id` header or `deviceId` query param on `/v1/sync/changes` and `/v1/sync/events`.
pub async fn check_device(
    pool: &PgPool,
    headers: &HeaderMap,
    query_device_id: Option<&str>,
    caller: &Caller,
    tenant: &str,
) -> AppResult<()> {
    let raw = headers
        .get("x-device-id")
        .and_then(|v| v.to_str().ok())
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .or_else(|| query_device_id.map(str::trim).filter(|s| !s.is_empty()));
    let Some(raw) = raw else {
        return Ok(());
    };
    let id = Uuid::parse_str(raw)
        .map_err(|_| AppError::invalid("deviceId", "Identificador do aparelho inválido."))?;

    let row: Option<(Uuid, Option<DateTime<Utc>>)> = sqlx::query_as(
        "SELECT user_id, revoked_at FROM public.sync_device WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(pool)
    .await?;

    let Some((user_id, revoked_at)) = row else {
        return Ok(());
    };
    if revoked_at.is_some() {
        return Err(err_revoked());
    }
    if user_id != caller.user_id {
        return Err(err_other_users());
    }
    let _ = sqlx::query(
        "UPDATE public.sync_device SET last_seen_at = $3 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now_utc())
    .execute(pool)
    .await;
    Ok(())
}

#[utoipa::path(
    put,
    path = "/v1/sync/devices/{id}",
    tag = "Sync",
    params(("id" = Uuid, Path, description = "ID do aparelho")),
    request_body = SyncDeviceInput,
    responses(
        (status = 201, body = SyncDeviceView),
        (status = 200, body = SyncDeviceView)
    ),
    security(("Bearer" = []))
)]
pub async fn put_device(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<SyncDeviceInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("products.read")?;
    let mut errs = ValidationErrors::default();
    if !matches!(input.platform.as_str(), "ios" | "android" | "windows") {
        errs.add("platform", "Informe ios, android ou windows.");
    }
    if let Some(ref n) = input.name {
        if n.chars().count() > 100 {
            errs.add("name", "O nome pode ter no máximo 100 caracteres.");
        }
    }
    if let Some(ref v) = input.app_version {
        if v.chars().count() > 30 {
            errs.add("appVersion", "A versão pode ter no máximo 30 caracteres.");
        }
    }
    if let Some(ref t) = input.push_token {
        if t.chars().count() > 255 {
            errs.add("pushToken", "O token pode ter no máximo 255 caracteres.");
        }
    }
    if let Some(p) = input.pending {
        if !(0..=1_000_000).contains(&p) {
            errs.add("pending", "Informe de 0 a 1000000.");
        }
    }
    errs.check()?;

    let pending = input.pending.unwrap_or(0) as i32;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let select_sql = format!(
        "SELECT {DEVICE_COLUMNS} FROM public.sync_device WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let existing: Option<DeviceRow> = sqlx::query_as(&select_sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?;

    let (row, created) = match existing {
        None => {
            sqlx::query("SELECT pg_advisory_xact_lock(hashtext('sync_device:' || $1::text))")
                .bind(tenant)
                .execute(&mut *tx)
                .await?;
            let insert_sql = format!(
                r#"
                INSERT INTO public.sync_device (
                    tenant_id, id, user_id, number, platform, name, app_version,
                    push_token, pending, last_seen_at, created_at
                )
                VALUES (
                    $1::varchar, $2, $3,
                    (SELECT COALESCE(MAX(number), 0) + 1 FROM public.sync_device WHERE tenant_id = $1::varchar),
                    $4, $5, $6, NULLIF($7, ''), $8, $9, $9
                )
                RETURNING {DEVICE_COLUMNS}
                "#
            );
            let inserted: DeviceRow = sqlx::query_as(&insert_sql)
                .bind(tenant)
                .bind(id)
                .bind(caller.user_id)
                .bind(&input.platform)
                .bind(&input.name)
                .bind(&input.app_version)
                .bind(&input.push_token)
                .bind(pending)
                .bind(now)
                .fetch_one(&mut *tx)
                .await?;
            (inserted, true)
        }
        Some(d) => {
            if d.revoked_at.is_some() {
                return Err(err_revoked());
            }
            if d.user_id != caller.user_id {
                return Err(err_other_users());
            }
            let update_sql = format!(
                r#"
                UPDATE public.sync_device
                SET platform = $3, name = $4, app_version = $5,
                    push_token = CASE WHEN $6::boolean THEN NULLIF($7, '') ELSE push_token END,
                    pending = $8, last_seen_at = $9
                WHERE tenant_id = $1 AND id = $2
                RETURNING {DEVICE_COLUMNS}
                "#
            );
            let updated: DeviceRow = sqlx::query_as(&update_sql)
                .bind(tenant)
                .bind(id)
                .bind(&input.platform)
                .bind(&input.name)
                .bind(&input.app_version)
                .bind(input.push_token.is_some())
                .bind(&input.push_token)
                .bind(pending)
                .bind(now)
                .fetch_one(&mut *tx)
                .await?;
            (updated, false)
        }
    };

    tx.commit().await?;
    let view = SyncDeviceView::from(row);
    if created {
        let mut resp = (StatusCode::CREATED, Json(view)).into_response();
        if let Ok(val) = HeaderValue::from_str(&format!("/v1/sync/devices/{id}")) {
            resp.headers_mut().insert(header::LOCATION, val);
        }
        Ok(resp)
    } else {
        Ok((StatusCode::OK, Json(view)).into_response())
    }
}

#[utoipa::path(
    get,
    path = "/v1/sync/devices",
    tag = "Sync",
    params(ListDevicesQuery),
    responses((status = 200, body = Vec<SyncDeviceView>)),
    security(("Bearer" = []))
)]
pub async fn list_devices(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<ListDevicesQuery>,
) -> AppResult<Json<Vec<SyncDeviceView>>> {
    let tenant = caller.allow("products.read")?;
    let target_user = match query.user_id {
        Some(uid) if uid != caller.user_id => {
            if !caller.can(USERS_READ) {
                return Err(AppError::forbidden(
                    "forbidden",
                    "Sem permissão para listar aparelhos de outros usuários.",
                ));
            }
            uid
        }
        _ => caller.user_id,
    };

    let sql = if query.include_revoked == Some(true) {
        format!(
            "SELECT {DEVICE_COLUMNS} FROM public.sync_device WHERE tenant_id = $1 AND user_id = $2 ORDER BY number"
        )
    } else {
        format!(
            "SELECT {DEVICE_COLUMNS} FROM public.sync_device WHERE tenant_id = $1 AND user_id = $2 AND revoked_at IS NULL ORDER BY number"
        )
    };
    let rows: Vec<DeviceRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(target_user)
        .fetch_all(&state.db)
        .await?;

    Ok(Json(rows.into_iter().map(SyncDeviceView::from).collect()))
}

#[utoipa::path(
    get,
    path = "/v1/sync/devices/{id}",
    tag = "Sync",
    params(("id" = Uuid, Path, description = "ID do aparelho")),
    responses((status = 200, body = SyncDeviceView)),
    security(("Bearer" = []))
)]
pub async fn get_device(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SyncDeviceView>> {
    let tenant = caller.allow("products.read")?;
    let sql = format!(
        "SELECT {DEVICE_COLUMNS} FROM public.sync_device WHERE tenant_id = $1 AND id = $2"
    );
    let row: DeviceRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;

    if row.user_id != caller.user_id && !caller.can(USERS_READ) {
        return Err(AppError::not_found());
    }
    Ok(Json(SyncDeviceView::from(row)))
}

#[utoipa::path(
    delete,
    path = "/v1/sync/devices/{id}",
    tag = "Sync",
    params(("id" = Uuid, Path, description = "ID do aparelho")),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_device(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("products.read")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let row: Option<(Uuid, Option<DateTime<Utc>>)> = sqlx::query_as(
        "SELECT user_id, revoked_at FROM public.sync_device WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((user_id, revoked_at)) = row else {
        return Err(AppError::not_found());
    };
    if user_id != caller.user_id && !caller.can(USERS_UPDATE) {
        return Err(AppError::not_found());
    }
    if revoked_at.is_none() {
        sqlx::query(
            "UPDATE public.sync_device SET revoked_at = $3, push_token = NULL WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(id)
        .bind(now)
        .execute(&mut *tx)
        .await?;
    }
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}
