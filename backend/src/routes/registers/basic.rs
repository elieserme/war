use std::collections::HashMap;
use std::sync::{Arc, OnceLock};

use axum::{
    Json, Router,
    extract::{Multipart, Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Utc};
use regex::Regex;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    billing_limits::check_store_limit,
    error::{AppError, AppResult, ValidationErrors},
    ids::{
        is_valid_cnpj, is_valid_email, is_valid_state, is_valid_zip_code, new_id, normalize_cnpj,
        normalize_email, now_utc, only_digits,
    },
    pagination::{PageQuery, PageResponse, search_pattern},
    storage::read_multipart_file,
};

pub const STORE_ENTITY: &str = "Store";
pub const UNIT_ENTITY: &str = "Unit";
pub const BRAND_ENTITY: &str = "Brand";
pub const COLOR_ENTITY: &str = "Color";
pub const WAREHOUSE_ENTITY: &str = "Warehouse";

fn rgb_regex() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$").unwrap())
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Stores
        .route("/v1/stores", get(list_stores).post(create_store))
        .route("/v1/stores/trash", get(trash_stores))
        .route(
            "/v1/stores/{id}",
            get(get_store).put(update_store).delete(delete_store),
        )
        .route("/v1/stores/{id}/restore", post(restore_store))
        .route("/v1/stores/{id}/revisions", get(store_revisions))
        .route(
            "/v1/stores/{id}/image",
            put(put_store_image).delete(delete_store_image),
        )
        // Units
        .route("/v1/units", get(list_units).post(create_unit))
        .route("/v1/units/trash", get(trash_units))
        .route(
            "/v1/units/{id}",
            get(get_unit).put(update_unit).delete(delete_unit),
        )
        .route("/v1/units/{id}/restore", post(restore_unit))
        .route("/v1/units/{id}/revisions", get(unit_revisions))
        // Brands
        .route("/v1/brands", get(list_brands).post(create_brand))
        .route("/v1/brands/trash", get(trash_brands))
        .route(
            "/v1/brands/{id}",
            get(get_brand).put(update_brand).delete(delete_brand),
        )
        .route("/v1/brands/{id}/restore", post(restore_brand))
        .route("/v1/brands/{id}/revisions", get(brand_revisions))
        // Colors
        .route("/v1/colors", get(list_colors).post(create_color))
        .route("/v1/colors/trash", get(trash_colors))
        .route(
            "/v1/colors/{id}",
            get(get_color).put(update_color).delete(delete_color),
        )
        .route("/v1/colors/{id}/restore", post(restore_color))
        .route("/v1/colors/{id}/revisions", get(color_revisions))
        // Warehouses
        .route("/v1/warehouses", get(list_warehouses).post(create_warehouse))
        .route("/v1/warehouses/trash", get(trash_warehouses))
        .route(
            "/v1/warehouses/{id}",
            get(get_warehouse)
                .put(update_warehouse)
                .delete(delete_warehouse),
        )
        .route("/v1/warehouses/{id}/restore", post(restore_warehouse))
        .route("/v1/warehouses/{id}/revisions", get(warehouse_revisions))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn created_response<T: Serialize>(body: T, location: &str) -> Response {
    let mut res = (StatusCode::CREATED, Json(body)).into_response();
    if let Ok(loc) = HeaderValue::from_str(location) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    res
}

async fn load_deleted_snapshot(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    entity: &str,
    id: Uuid,
) -> AppResult<Value> {
    let last: Option<(i16, Value)> = sqlx::query_as(
        r#"
        SELECT rev_type, data
        FROM public.audit_record
        WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3
        ORDER BY revision_id DESC
        LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(entity)
    .bind(id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some((rev_type, data)) = last else {
        return Err(AppError::not_found());
    };
    if rev_type != REV_DEL {
        return Err(AppError::conflict(
            "conflict",
            "Este registro não está na lixeira.",
        ));
    }
    Ok(data)
}

// ============================================================================
// STORES
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct StoreRow {
    id: Uuid,
    name: String,
    cnpj: Option<String>,
    opening_hours: Option<String>,
    state_registration: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    zip_code: Option<String>,
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    city_ibge_code: Option<String>,
    state: Option<String>,
    image_path: Option<String>,
    is_headquarters: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StoreView {
    pub id: Uuid,
    pub name: String,
    pub cnpj: Option<String>,
    pub opening_hours: Option<String>,
    pub state_registration: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
    pub is_headquarters: bool,
    pub image_url: Option<String>,
    pub image_thumb_url: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl StoreRow {
    fn to_view(&self, state: &AppState) -> StoreView {
        StoreView {
            id: self.id,
            name: self.name.clone(),
            cnpj: self.cnpj.clone(),
            opening_hours: self.opening_hours.clone(),
            state_registration: self.state_registration.clone(),
            email: self.email.clone(),
            phone: self.phone.clone(),
            zip_code: self.zip_code.clone(),
            street: self.street.clone(),
            number: self.number.clone(),
            complement: self.complement.clone(),
            district: self.district.clone(),
            city: self.city.clone(),
            city_ibge_code: self.city_ibge_code.clone(),
            state: self.state.clone(),
            is_headquarters: self.is_headquarters,
            image_url: state.images.url(self.image_path.as_deref()),
            image_thumb_url: state.images.thumbnail_url(self.image_path.as_deref()),
            created_at: self.created_at,
            updated_at: self.updated_at,
        }
    }

    fn snapshot(&self) -> Value {
        json!({
            "id": self.id,
            "name": self.name,
            "cnpj": self.cnpj,
            "openingHours": self.opening_hours,
            "stateRegistration": self.state_registration,
            "email": self.email,
            "phone": self.phone,
            "zipCode": self.zip_code,
            "street": self.street,
            "number": self.number,
            "complement": self.complement,
            "district": self.district,
            "city": self.city,
            "cityIbgeCode": self.city_ibge_code,
            "state": self.state,
            "imagePath": self.image_path,
            "isHeadquarters": self.is_headquarters,
            "createdAt": self.created_at,
            "updatedAt": self.updated_at,
        })
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StoreRequest {
    pub name: Option<String>,
    pub cnpj: Option<String>,
    pub opening_hours: Option<String>,
    pub state_registration: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
    pub is_headquarters: Option<bool>,
}

struct ValidStore {
    name: String,
    cnpj: Option<String>,
    opening_hours: Option<String>,
    state_registration: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    zip_code: Option<String>,
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    city_ibge_code: Option<String>,
    state: Option<String>,
    is_headquarters: bool,
}

fn validate_store(req: &StoreRequest, existing: Option<&StoreRow>) -> AppResult<ValidStore> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref()).map(|s| s.to_uppercase());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let cnpj = trim_opt(req.cnpj.as_deref()).map(|s| normalize_cnpj(&s));
    if let Some(c) = &cnpj {
        if !is_valid_cnpj(c) {
            errs.add("cnpj", "CNPJ inválido.");
        }
    }
    let email = trim_opt(req.email.as_deref()).map(|e| normalize_email(&e));
    if let Some(e) = &email {
        if !is_valid_email(e) {
            errs.add("email", "e-mail inválido");
        }
        if e.chars().count() > 255 {
            errs.add("email", "deve ter no máximo 255 caracteres");
        }
    }
    let zip_code = trim_opt(req.zip_code.as_deref()).and_then(|z| only_digits(&z));
    if let Some(z) = &zip_code {
        if !is_valid_zip_code(z) {
            errs.add("zipCode", "CEP deve ter 8 dígitos.");
        }
    }
    let city_ibge = trim_opt(req.city_ibge_code.as_deref());
    if let Some(ibge) = &city_ibge {
        if ibge.len() != 7 || !ibge.bytes().all(|b| b.is_ascii_digit()) {
            errs.add("cityIbgeCode", "deve ter 7 dígitos");
        }
    }
    let uf = trim_opt(req.state.as_deref()).map(|s| s.to_ascii_uppercase());
    if let Some(st) = &uf {
        if !is_valid_state(st) {
            errs.add("state", "UF inválida.");
        }
    }
    for (field, val, max) in [
        ("openingHours", req.opening_hours.as_deref(), 500),
        ("stateRegistration", req.state_registration.as_deref(), 30),
        ("phone", req.phone.as_deref(), 20),
        ("street", req.street.as_deref(), 255),
        ("number", req.number.as_deref(), 20),
        ("complement", req.complement.as_deref(), 255),
        ("district", req.district.as_deref(), 255),
        ("city", req.city.as_deref(), 255),
    ] {
        if let Some(v) = val {
            if v.chars().count() > max {
                errs.add(field, format!("deve ter no máximo {max} caracteres"));
            }
        }
    }
    errs.check()?;

    let is_headquarters = match (req.is_headquarters, existing) {
        (Some(v), _) => v,
        (None, Some(ex)) => ex.is_headquarters,
        (None, None) => false,
    };

    Ok(ValidStore {
        name: name.unwrap(),
        cnpj,
        opening_hours: trim_opt(req.opening_hours.as_deref()),
        state_registration: trim_opt(req.state_registration.as_deref()),
        email,
        phone: trim_opt(req.phone.as_deref()),
        zip_code,
        street: trim_opt(req.street.as_deref()),
        number: trim_opt(req.number.as_deref()),
        complement: trim_opt(req.complement.as_deref()),
        district: trim_opt(req.district.as_deref()),
        city: trim_opt(req.city.as_deref()),
        city_ibge_code: city_ibge,
        state: uf,
        is_headquarters,
    })
}

async fn next_warehouse_code(tx: &mut Transaction<'_, Postgres>, tenant: &str) -> AppResult<String> {
    let used: Vec<String> =
        sqlx::query_scalar("SELECT code FROM public.warehouse WHERE tenant_id = $1")
            .bind(tenant)
            .fetch_all(&mut **tx)
            .await?;
    for n in 1..10_000 {
        let code = format!("D{n:02}");
        if !used.iter().any(|u| u == &code) {
            return Ok(code);
        }
    }
    Ok(format!("D{}", new_id().as_simple()))
}

async fn ensure_store_default_warehouse(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    store_id: Uuid,
) -> AppResult<()> {
    let has_any: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.warehouse WHERE tenant_id = $1 AND store_id = $2)",
    )
    .bind(tenant)
    .bind(store_id)
    .fetch_one(&mut **tx)
    .await?;
    if has_any {
        return Ok(());
    }
    let code = next_warehouse_code(tx, tenant).await?;
    let wid = new_id();
    let row: WarehouseRow = sqlx::query_as(
        r#"
        INSERT INTO public.warehouse (tenant_id, id, store_id, code, name, is_default, allow_sale, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, 'Principal', true, true, true, $5, $6, $5, $6)
        RETURNING id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(wid)
    .bind(store_id)
    .bind(&code)
    .bind(now)
    .bind(actor)
    .fetch_one(&mut **tx)
    .await?;

    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        WAREHOUSE_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    Ok(())
}

#[utoipa::path(
    get,
    path = "/v1/stores",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Lojas da empresa", body = [StoreView]))
)]
pub async fn list_stores(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<StoreView>> {
    let tenant = caller.allow("stores.read")?;
    let (page, size) = query.paging()?;
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.store
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3)
               OR public.search_text(COALESCE(cnpj, '')) LIKE public.search_text($3)
               OR public.search_text(COALESCE(city, '')) LIKE public.search_text($3))
        "#,
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<StoreRow> = sqlx::query_as(
        r#"
        SELECT id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
               number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
               created_at, updated_at
        FROM public.store
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3)
               OR public.search_text(COALESCE(cnpj, '')) LIKE public.search_text($3)
               OR public.search_text(COALESCE(city, '')) LIKE public.search_text($3))
        ORDER BY name, id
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
        items: rows.iter().map(|r| r.to_view(&state)).collect(),
        page,
        size,
        total,
        base_path: "/v1/stores".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/stores/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 200, description = "Loja encontrada", body = StoreView))
)]
pub async fn get_store(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<StoreView>> {
    let tenant = caller.allow("stores.read")?;
    let row: StoreRow = sqlx::query_as(
        r#"
        SELECT id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
               number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
               created_at, updated_at
        FROM public.store
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row.to_view(&state)))
}

#[utoipa::path(
    post,
    path = "/v1/stores",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = StoreRequest,
    responses((status = 201, description = "Loja criada", body = StoreView))
)]
pub async fn create_store(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<StoreRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("stores.create")?;
    caller.require_writable()?;
    let v = validate_store(&req, None)?;

    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    if v.is_headquarters {
        sqlx::query(
            "UPDATE public.store SET is_headquarters = false WHERE tenant_id = $1 AND is_headquarters AND id <> $2",
        )
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    }

    let row: StoreRow = sqlx::query_as(
        r#"
        INSERT INTO public.store (
            tenant_id, id, name, cnpj, opening_hours, state_registration, email, phone, zip_code,
            street, number, complement, district, city, city_ibge_code, state, is_headquarters,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$18,$19)
        RETURNING id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
                  number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
                  created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&v.name)
    .bind(&v.cnpj)
    .bind(&v.opening_hours)
    .bind(&v.state_registration)
    .bind(&v.email)
    .bind(&v.phone)
    .bind(&v.zip_code)
    .bind(&v.street)
    .bind(&v.number)
    .bind(&v.complement)
    .bind(&v.district)
    .bind(&v.city)
    .bind(&v.city_ibge_code)
    .bind(&v.state)
    .bind(v.is_headquarters)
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
        STORE_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;

    check_store_limit(&mut tx, tenant).await?;
    ensure_store_default_warehouse(&mut tx, &mut rev_id, tenant, caller.user_id, now, row.id).await?;
    tx.commit().await?;

    Ok(created_response(row.to_view(&state), &format!("/v1/stores/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/stores/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    request_body = StoreRequest,
    responses((status = 200, description = "Loja atualizada", body = StoreView))
)]
pub async fn update_store(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<StoreRequest>,
) -> AppResult<Json<StoreView>> {
    let tenant = caller.allow("stores.update")?;
    caller.require_writable()?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let existing: StoreRow = sqlx::query_as(
        r#"
        SELECT id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
               number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
               created_at, updated_at
        FROM public.store
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let v = validate_store(&req, Some(&existing))?;
    if v.is_headquarters {
        sqlx::query(
            "UPDATE public.store SET is_headquarters = false WHERE tenant_id = $1 AND is_headquarters AND id <> $2",
        )
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    }

    let updated: StoreRow = sqlx::query_as(
        r#"
        UPDATE public.store
        SET name = $3, cnpj = $4, opening_hours = $5, state_registration = $6, email = $7,
            phone = $8, zip_code = $9, street = $10, number = $11, complement = $12,
            district = $13, city = $14, city_ibge_code = $15, state = $16, is_headquarters = $17,
            updated_at = $18, updated_by = $19
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
                  number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
                  created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&v.name)
    .bind(&v.cnpj)
    .bind(&v.opening_hours)
    .bind(&v.state_registration)
    .bind(&v.email)
    .bind(&v.phone)
    .bind(&v.zip_code)
    .bind(&v.street)
    .bind(&v.number)
    .bind(&v.complement)
    .bind(&v.district)
    .bind(&v.city)
    .bind(&v.city_ibge_code)
    .bind(&v.state)
    .bind(v.is_headquarters)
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
        STORE_ENTITY,
        updated.id,
        REV_MOD,
        &updated.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(updated.to_view(&state)))
}

#[utoipa::path(
    delete,
    path = "/v1/stores/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 204, description = "Loja excluída"))
)]
pub async fn delete_store(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("stores.delete")?;
    caller.require_writable()?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let existing: StoreRow = sqlx::query_as(
        r#"
        SELECT id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
               number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
               created_at, updated_at
        FROM public.store
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let warehouses: Vec<WarehouseRow> = sqlx::query_as(
        r#"
        SELECT id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        FROM public.warehouse
        WHERE tenant_id = $1 AND store_id = $2
        ORDER BY id
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *tx)
    .await?;

    let mut rev_id = None;
    for w in &warehouses {
        let stocked: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.stock_balance WHERE tenant_id = $1 AND warehouse_id = $2 AND quantity <> 0)",
        )
        .bind(tenant)
        .bind(w.id)
        .fetch_one(&mut *tx)
        .await?;
        if stocked {
            return Err(AppError::conflict(
                "warehouse_not_empty",
                "O depósito ainda tem saldo de estoque.",
            ));
        }
        sqlx::query("DELETE FROM public.warehouse WHERE tenant_id = $1 AND id = $2")
            .bind(tenant)
            .bind(w.id)
            .execute(&mut *tx)
            .await?;
        record_audit(
            &mut tx,
            &mut rev_id,
            tenant,
            Some(caller.user_id),
            now,
            WAREHOUSE_ENTITY,
            w.id,
            REV_DEL,
            &w.snapshot(),
        )
        .await?;
    }

    sqlx::query("DELETE FROM public.store WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        STORE_ENTITY,
        existing.id,
        REV_DEL,
        &existing.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/stores/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Lojas na lixeira", body = [RevisionView]))
)]
pub async fn trash_stores(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("stores.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, STORE_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/stores/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/stores/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 200, description = "Loja restaurada", body = StoreView))
)]
pub async fn restore_store(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<StoreView>> {
    let tenant = caller.allow("stores.trash")?;
    caller.require_writable()?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, STORE_ENTITY, id).await?;
    let s = |k: &str| data.get(k).and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let is_hq = data.get("isHeadquarters").and_then(|v| v.as_bool()).unwrap_or(false);
    if is_hq {
        sqlx::query("UPDATE public.store SET is_headquarters = false WHERE tenant_id = $1 AND is_headquarters")
            .bind(tenant)
            .execute(&mut *tx)
            .await?;
    }

    let restored: StoreRow = sqlx::query_as(
        r#"
        INSERT INTO public.store (
            tenant_id, id, name, cnpj, opening_hours, state_registration, email, phone, zip_code,
            street, number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$19,$20)
        RETURNING id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
                  number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
                  created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(s("name").unwrap_or_default())
    .bind(s("cnpj"))
    .bind(s("openingHours"))
    .bind(s("stateRegistration"))
    .bind(s("email"))
    .bind(s("phone"))
    .bind(s("zipCode"))
    .bind(s("street"))
    .bind(s("number"))
    .bind(s("complement"))
    .bind(s("district"))
    .bind(s("city"))
    .bind(s("cityIbgeCode"))
    .bind(s("state"))
    .bind(s("imagePath"))
    .bind(is_hq)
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
        STORE_ENTITY,
        restored.id,
        REV_ADD,
        &restored.snapshot(),
    )
    .await?;
    check_store_limit(&mut tx, tenant).await?;
    ensure_store_default_warehouse(&mut tx, &mut rev_id, tenant, caller.user_id, now, restored.id).await?;
    tx.commit().await?;
    Ok(Json(restored.to_view(&state)))
}

#[utoipa::path(
    get,
    path = "/v1/stores/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 200, description = "Histórico da loja", body = [RevisionView]))
)]
pub async fn store_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("stores.audit")?;
    let revs = list_revisions(&state.db, tenant, STORE_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

#[utoipa::path(
    put,
    path = "/v1/stores/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 200, description = "Imagem atualizada", body = StoreView))
)]
pub async fn put_store_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    multipart: Multipart,
) -> AppResult<Json<StoreView>> {
    let tenant = caller.allow("stores.update")?;
    caller.require_writable()?;
    let (data, _) = read_multipart_file(multipart).await?;
    let prefix = format!("{tenant}/stores/{id}");
    let new_key = state.images.upload_image(&prefix, data).await?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.store WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        state.images.delete(&new_key).await;
        return Err(AppError::not_found());
    };
    let updated: StoreRow = match sqlx::query_as(
        r#"
        UPDATE public.store SET image_path = $3, updated_at = $4, updated_by = $5
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, cnpj, opening_hours, state_registration, email, phone, zip_code, street,
                  number, complement, district, city, city_ibge_code, state, image_path, is_headquarters,
                  created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&new_key)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await
    {
        Ok(r) => r,
        Err(err) => {
            state.images.delete(&new_key).await;
            return Err(err.into());
        }
    };
    if let Err(err) = tx.commit().await {
        state.images.delete(&new_key).await;
        return Err(err.into());
    }
    if let Some(old) = old_path {
        state.images.delete(&old).await;
    }
    Ok(Json(updated.to_view(&state)))
}

#[utoipa::path(
    delete,
    path = "/v1/stores/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da loja")),
    responses((status = 204, description = "Imagem removida"))
)]
pub async fn delete_store_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("stores.update")?;
    caller.require_writable()?;
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.store WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        return Err(AppError::not_found());
    };
    sqlx::query(
        "UPDATE public.store SET image_path = NULL, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now_utc())
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;
    tx.commit().await?;
    if let Some(old) = old_path {
        state.images.delete(&old).await;
    }
    Ok(StatusCode::NO_CONTENT)
}

// ============================================================================
// UNITS
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UnitView {
    pub id: Uuid,
    pub code: String,
    pub description: String,
    pub decimals: i16,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct UnitRequest {
    pub code: Option<String>,
    pub description: Option<String>,
    pub decimals: Option<i16>,
}

fn validate_unit(req: &UnitRequest) -> AppResult<(String, String, i16)> {
    let mut errs = ValidationErrors::new();
    let code = trim_opt(req.code.as_deref()).map(|s| s.to_uppercase());
    match &code {
        None => errs.add("code", "obrigatório"),
        Some(v) if v.chars().count() > 10 => errs.add("code", "deve ter no máximo 10 caracteres"),
        _ => {}
    }
    let desc = trim_opt(req.description.as_deref());
    match &desc {
        None => errs.add("description", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("description", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let decimals = req.decimals.unwrap_or(0);
    if !(0..=4).contains(&decimals) {
        errs.add("decimals", "deve estar entre 0 e 4");
    }
    errs.check()?;
    Ok((code.unwrap(), desc.unwrap(), decimals))
}

#[utoipa::path(
    get,
    path = "/v1/units",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Unidades de medida", body = [UnitView]))
)]
pub async fn list_units(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<UnitView>> {
    let tenant = caller.allow("units.read")?;
    let (page, size) = query.paging()?;
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.unit
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(code) LIKE public.search_text($3)
               OR public.search_text(description) LIKE public.search_text($3))
        "#,
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let items: Vec<UnitView> = sqlx::query_as(
        r#"
        SELECT id, code, description, decimals, created_at, updated_at
        FROM public.unit
        WHERE tenant_id = $1
          AND ($2 = '' OR public.search_text(code) LIKE public.search_text($3)
               OR public.search_text(description) LIKE public.search_text($3))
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
        base_path: "/v1/units".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/units/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da unidade")),
    responses((status = 200, description = "Unidade encontrada", body = UnitView))
)]
pub async fn get_unit(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<UnitView>> {
    let tenant = caller.allow("units.read")?;
    let row: UnitView = sqlx::query_as(
        "SELECT id, code, description, decimals, created_at, updated_at FROM public.unit WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    post,
    path = "/v1/units",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = UnitRequest,
    responses((status = 201, description = "Unidade criada", body = UnitView))
)]
pub async fn create_unit(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<UnitRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("units.create")?;
    caller.require_writable()?;
    let (code, desc, decimals) = validate_unit(&req)?;

    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: UnitView = sqlx::query_as(
        r#"
        INSERT INTO public.unit (tenant_id, id, code, description, decimals, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        RETURNING id, code, description, decimals, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&desc)
    .bind(decimals)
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
        UNIT_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(row, &format!("/v1/units/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/units/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da unidade")),
    request_body = UnitRequest,
    responses((status = 200, description = "Unidade atualizada", body = UnitView))
)]
pub async fn update_unit(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<UnitRequest>,
) -> AppResult<Json<UnitView>> {
    let tenant = caller.allow("units.update")?;
    caller.require_writable()?;
    let (code, desc, decimals) = validate_unit(&req)?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: UnitView = sqlx::query_as(
        r#"
        UPDATE public.unit
        SET code = $3, description = $4, decimals = $5, updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, code, description, decimals, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&desc)
    .bind(decimals)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        UNIT_ENTITY,
        row.id,
        REV_MOD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    delete,
    path = "/v1/units/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da unidade")),
    responses((status = 204, description = "Unidade excluída"))
)]
pub async fn delete_unit(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("units.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: UnitView = sqlx::query_as(
        "SELECT id, code, description, decimals, created_at, updated_at FROM public.unit WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    sqlx::query("DELETE FROM public.unit WHERE tenant_id = $1 AND id = $2")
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
        UNIT_ENTITY,
        row.id,
        REV_DEL,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/units/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Unidades na lixeira", body = [RevisionView]))
)]
pub async fn trash_units(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("units.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, UNIT_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/units/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/units/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da unidade")),
    responses((status = 200, description = "Unidade restaurada", body = UnitView))
)]
pub async fn restore_unit(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<UnitView>> {
    let tenant = caller.allow("units.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, UNIT_ENTITY, id).await?;
    let code = data.get("code").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let desc = data.get("description").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let decimals = data.get("decimals").and_then(|v| v.as_i64()).unwrap_or(0) as i16;

    let row: UnitView = sqlx::query_as(
        r#"
        INSERT INTO public.unit (tenant_id, id, code, description, decimals, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        RETURNING id, code, description, decimals, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&desc)
    .bind(decimals)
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
        UNIT_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/units/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da unidade")),
    responses((status = 200, description = "Histórico da unidade", body = [RevisionView]))
)]
pub async fn unit_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("units.audit")?;
    let revs = list_revisions(&state.db, tenant, UNIT_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

// ============================================================================
// BRANDS (with models children)
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BrandModelView {
    pub id: Uuid,
    pub name: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BrandView {
    pub id: Uuid,
    pub name: String,
    pub models: Vec<BrandModelView>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct BrandModelInput {
    pub id: Option<Uuid>,
    pub name: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct BrandRequest {
    pub name: Option<String>,
    pub models: Option<Vec<BrandModelInput>>,
}

#[derive(Debug, FromRow)]
struct BrandRow {
    id: Uuid,
    name: String,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

fn validate_brand(req: &BrandRequest) -> AppResult<(String, Vec<(Option<Uuid>, String)>)> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref()).map(|s| s.to_uppercase());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let mut models = Vec::new();
    if let Some(list) = &req.models {
        for (i, item) in list.iter().enumerate() {
            let mname = trim_opt(item.name.as_deref()).map(|s| s.to_uppercase());
            match &mname {
                None => errs.add(format!("models[{i}].name"), "obrigatório"),
                Some(v) if v.chars().count() > 255 => {
                    errs.add(format!("models[{i}].name"), "deve ter no máximo 255 caracteres");
                }
                Some(v) => models.push((item.id, v.clone())),
            }
        }
    }
    errs.check()?;
    Ok((name.unwrap(), models))
}

async fn load_brand_models(
    conn: &mut sqlx::PgConnection,
    tenant: &str,
    brand_ids: &[Uuid],
) -> AppResult<HashMap<Uuid, Vec<BrandModelView>>> {
    let mut map: HashMap<Uuid, Vec<BrandModelView>> = HashMap::new();
    if brand_ids.is_empty() {
        return Ok(map);
    }
    let rows: Vec<(Uuid, Uuid, String)> = sqlx::query_as(
        r#"
        SELECT brand_id, id, name FROM public.brand_model
        WHERE tenant_id = $1 AND brand_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(brand_ids)
    .fetch_all(conn)
    .await?;
    for (bid, id, name) in rows {
        map.entry(bid).or_default().push(BrandModelView { id, name });
    }
    Ok(map)
}

async fn sync_brand_models(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    brand_id: Uuid,
    actor: Uuid,
    now: DateTime<Utc>,
    models: &[(Option<Uuid>, String)],
) -> AppResult<Vec<BrandModelView>> {
    let existing: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.brand_model WHERE tenant_id = $1 AND brand_id = $2",
    )
    .bind(tenant)
    .bind(brand_id)
    .fetch_all(&mut **tx)
    .await?;

    let mut kept = Vec::new();
    let mut out = Vec::with_capacity(models.len());
    for (maybe_id, mname) in models {
        if let Some(mid) = maybe_id {
            if existing.contains(mid) {
                sqlx::query(
                    "UPDATE public.brand_model SET name = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
                )
                .bind(tenant)
                .bind(*mid)
                .bind(mname)
                .bind(now)
                .bind(actor)
                .execute(&mut **tx)
                .await?;
                kept.push(*mid);
                out.push(BrandModelView {
                    id: *mid,
                    name: mname.clone(),
                });
                continue;
            }
        }
        let mid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.brand_model (tenant_id, id, brand_id, name, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, $6, $5, $6)
            "#,
        )
        .bind(tenant)
        .bind(mid)
        .bind(brand_id)
        .bind(mname)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
        kept.push(mid);
        out.push(BrandModelView {
            id: mid,
            name: mname.clone(),
        });
    }

    for old_id in existing {
        if !kept.contains(&old_id) {
            sqlx::query("DELETE FROM public.brand_model WHERE tenant_id = $1 AND id = $2")
                .bind(tenant)
                .bind(old_id)
                .execute(&mut **tx)
                .await?;
        }
    }
    Ok(out)
}

#[utoipa::path(
    get,
    path = "/v1/brands",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Marcas", body = [BrandView]))
)]
pub async fn list_brands(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<BrandView>> {
    let tenant = caller.allow("brands.read")?;
    let (page, size) = query.paging()?;
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.brand
        WHERE tenant_id = $1 AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3))
        "#,
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<BrandRow> = sqlx::query_as(
        r#"
        SELECT id, name, created_at, updated_at FROM public.brand
        WHERE tenant_id = $1 AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3))
        ORDER BY name, id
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

    let ids: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut conn = state.db.acquire().await?;
    let mut models_map = load_brand_models(&mut conn, tenant, &ids).await?;
    let items = rows
        .into_iter()
        .map(|r| BrandView {
            models: models_map.remove(&r.id).unwrap_or_default(),
            id: r.id,
            name: r.name,
            created_at: r.created_at,
            updated_at: r.updated_at,
        })
        .collect();

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/brands".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/brands/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da marca")),
    responses((status = 200, description = "Marca encontrada", body = BrandView))
)]
pub async fn get_brand(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<BrandView>> {
    let tenant = caller.allow("brands.read")?;
    let row: BrandRow = sqlx::query_as(
        "SELECT id, name, created_at, updated_at FROM public.brand WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    let mut conn = state.db.acquire().await?;
    let mut map = load_brand_models(&mut conn, tenant, &[id]).await?;
    Ok(Json(BrandView {
        id: row.id,
        name: row.name,
        models: map.remove(&id).unwrap_or_default(),
        created_at: row.created_at,
        updated_at: row.updated_at,
    }))
}

#[utoipa::path(
    post,
    path = "/v1/brands",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = BrandRequest,
    responses((status = 201, description = "Marca criada", body = BrandView))
)]
pub async fn create_brand(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<BrandRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("brands.create")?;
    caller.require_writable()?;
    let (name, models_in) = validate_brand(&req)?;

    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: BrandRow = sqlx::query_as(
        r#"
        INSERT INTO public.brand (tenant_id, id, name, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $4, $5)
        RETURNING id, name, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let models = sync_brand_models(&mut tx, tenant, id, caller.user_id, now, &models_in).await?;
    let view = BrandView {
        id: row.id,
        name: row.name,
        models,
        created_at: row.created_at,
        updated_at: row.updated_at,
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        BRAND_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(view, &format!("/v1/brands/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/brands/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da marca")),
    request_body = BrandRequest,
    responses((status = 200, description = "Marca atualizada", body = BrandView))
)]
pub async fn update_brand(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<BrandRequest>,
) -> AppResult<Json<BrandView>> {
    let tenant = caller.allow("brands.update")?;
    caller.require_writable()?;
    let (name, models_in) = validate_brand(&req)?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: BrandRow = sqlx::query_as(
        r#"
        UPDATE public.brand SET name = $3, updated_at = $4, updated_by = $5
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let models = sync_brand_models(&mut tx, tenant, id, caller.user_id, now, &models_in).await?;
    let view = BrandView {
        id: row.id,
        name: row.name,
        models,
        created_at: row.created_at,
        updated_at: row.updated_at,
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        BRAND_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/brands/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da marca")),
    responses((status = 204, description = "Marca excluída"))
)]
pub async fn delete_brand(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("brands.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: BrandRow = sqlx::query_as(
        "SELECT id, name, created_at, updated_at FROM public.brand WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;
    let mut map = load_brand_models(&mut tx, tenant, &[id]).await?;
    let view = BrandView {
        id: row.id,
        name: row.name,
        models: map.remove(&id).unwrap_or_default(),
        created_at: row.created_at,
        updated_at: row.updated_at,
    };
    sqlx::query("DELETE FROM public.brand_model WHERE tenant_id = $1 AND brand_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.brand WHERE tenant_id = $1 AND id = $2")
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
        BRAND_ENTITY,
        view.id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/brands/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Marcas na lixeira", body = [RevisionView]))
)]
pub async fn trash_brands(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("brands.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, BRAND_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/brands/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/brands/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da marca")),
    responses((status = 200, description = "Marca restaurada", body = BrandView))
)]
pub async fn restore_brand(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<BrandView>> {
    let tenant = caller.allow("brands.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, BRAND_ENTITY, id).await?;
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let row: BrandRow = sqlx::query_as(
        r#"
        INSERT INTO public.brand (tenant_id, id, name, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $4, $5)
        RETURNING id, name, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut models = Vec::new();
    if let Some(arr) = data.get("models").and_then(|v| v.as_array()) {
        for m in arr {
            let mid = m
                .get("id")
                .and_then(|v| v.as_str())
                .and_then(|s| Uuid::parse_str(s).ok())
                .unwrap_or_else(new_id);
            let mname = m.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
            sqlx::query(
                r#"
                INSERT INTO public.brand_model (tenant_id, id, brand_id, name, created_at, created_by, updated_at, updated_by)
                VALUES ($1, $2, $3, $4, $5, $6, $5, $6)
                "#,
            )
            .bind(tenant)
            .bind(mid)
            .bind(id)
            .bind(&mname)
            .bind(now)
            .bind(caller.user_id)
            .execute(&mut *tx)
            .await?;
            models.push(BrandModelView { id: mid, name: mname });
        }
    }
    let view = BrandView {
        id: row.id,
        name: row.name,
        models,
        created_at: row.created_at,
        updated_at: row.updated_at,
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        BRAND_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/brands/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da marca")),
    responses((status = 200, description = "Histórico da marca", body = [RevisionView]))
)]
pub async fn brand_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("brands.audit")?;
    let revs = list_revisions(&state.db, tenant, BRAND_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

// ============================================================================
// COLORS
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ColorView {
    pub id: Uuid,
    pub name: String,
    pub rgb: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct ColorRequest {
    pub name: Option<String>,
    pub rgb: Option<String>,
}

fn validate_color(req: &ColorRequest) -> AppResult<(String, Option<String>)> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref()).map(|s| s.to_uppercase());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let rgb = trim_opt(req.rgb.as_deref());
    if let Some(c) = &rgb {
        if !rgb_regex().is_match(c) {
            errs.add("rgb", "formato RGB inválido (#rgb, #rrggbb ou #rrggbbaa)");
        }
    }
    errs.check()?;
    Ok((name.unwrap(), rgb))
}

#[utoipa::path(
    get,
    path = "/v1/colors",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Cores", body = [ColorView]))
)]
pub async fn list_colors(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<ColorView>> {
    let tenant = caller.allow("colors.read")?;
    let (page, size) = query.paging()?;
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        "SELECT COUNT(*) FROM public.color WHERE tenant_id = $1 AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3))",
    )
    .bind(tenant)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let items: Vec<ColorView> = sqlx::query_as(
        r#"
        SELECT id, name, rgb, created_at, updated_at FROM public.color
        WHERE tenant_id = $1 AND ($2 = '' OR public.search_text(name) LIKE public.search_text($3))
        ORDER BY name, id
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
        base_path: "/v1/colors".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/colors/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da cor")),
    responses((status = 200, description = "Cor encontrada", body = ColorView))
)]
pub async fn get_color(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ColorView>> {
    let tenant = caller.allow("colors.read")?;
    let row: ColorView = sqlx::query_as(
        "SELECT id, name, rgb, created_at, updated_at FROM public.color WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    post,
    path = "/v1/colors",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = ColorRequest,
    responses((status = 201, description = "Cor criada", body = ColorView))
)]
pub async fn create_color(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<ColorRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("colors.create")?;
    caller.require_writable()?;
    let (name, rgb) = validate_color(&req)?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: ColorView = sqlx::query_as(
        r#"
        INSERT INTO public.color (tenant_id, id, name, rgb, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $5, $6)
        RETURNING id, name, rgb, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&rgb)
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
        COLOR_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(row, &format!("/v1/colors/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/colors/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da cor")),
    request_body = ColorRequest,
    responses((status = 200, description = "Cor atualizada", body = ColorView))
)]
pub async fn update_color(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<ColorRequest>,
) -> AppResult<Json<ColorView>> {
    let tenant = caller.allow("colors.update")?;
    caller.require_writable()?;
    let (name, rgb) = validate_color(&req)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: ColorView = sqlx::query_as(
        r#"
        UPDATE public.color SET name = $3, rgb = $4, updated_at = $5, updated_by = $6
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, rgb, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&rgb)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        COLOR_ENTITY,
        row.id,
        REV_MOD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    delete,
    path = "/v1/colors/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da cor")),
    responses((status = 204, description = "Cor excluída"))
)]
pub async fn delete_color(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("colors.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: ColorView = sqlx::query_as(
        "SELECT id, name, rgb, created_at, updated_at FROM public.color WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;
    sqlx::query("DELETE FROM public.color WHERE tenant_id = $1 AND id = $2")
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
        COLOR_ENTITY,
        row.id,
        REV_DEL,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/colors/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Cores na lixeira", body = [RevisionView]))
)]
pub async fn trash_colors(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("colors.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, COLOR_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/colors/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/colors/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da cor")),
    responses((status = 200, description = "Cor restaurada", body = ColorView))
)]
pub async fn restore_color(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ColorView>> {
    let tenant = caller.allow("colors.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, COLOR_ENTITY, id).await?;
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let rgb = data.get("rgb").and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let row: ColorView = sqlx::query_as(
        r#"
        INSERT INTO public.color (tenant_id, id, name, rgb, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $5, $6)
        RETURNING id, name, rgb, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&rgb)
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
        COLOR_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/colors/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da cor")),
    responses((status = 200, description = "Histórico da cor", body = [RevisionView]))
)]
pub async fn color_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("colors.audit")?;
    let revs = list_revisions(&state.db, tenant, COLOR_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

// ============================================================================
// WAREHOUSES
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct WarehouseRow {
    pub id: Uuid,
    pub store_id: Uuid,
    pub code: String,
    pub name: String,
    pub is_default: bool,
    pub allow_sale: bool,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl WarehouseRow {
    fn snapshot(&self) -> Value {
        serde_json::to_value(self).unwrap()
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct WarehouseRequest {
    pub store_id: Option<Uuid>,
    pub code: Option<String>,
    pub name: Option<String>,
    pub is_default: Option<bool>,
    pub allow_sale: Option<bool>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct WarehouseQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub store_id: Option<Uuid>,
    pub active: Option<bool>,
}

async fn validate_and_prepare_warehouse(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    req: &WarehouseRequest,
    existing: Option<&WarehouseRow>,
) -> AppResult<(Uuid, String, String, bool, bool, bool)> {
    let mut errs = ValidationErrors::new();
    let store_id = req.store_id;
    if store_id.is_none() {
        errs.add("storeId", "não deve ser nulo");
    }
    let code = trim_opt(req.code.as_deref()).map(|s| s.to_uppercase());
    match &code {
        None => errs.add("code", "obrigatório"),
        Some(v) if v.chars().count() > 20 => errs.add("code", "deve ter no máximo 20 caracteres"),
        _ => {}
    }
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    errs.check()?;

    let store_id = store_id.unwrap();
    let store_exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.store WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(store_id)
    .fetch_one(&mut **tx)
    .await?;
    if !store_exists {
        return Err(AppError::invalid("storeId", "Loja não encontrada."));
    }

    let is_default = req.is_default.unwrap_or(false);
    let allow_sale = req.allow_sale.unwrap_or(true);
    let active = req.active.unwrap_or(true);

    if let Some(ex) = existing {
        if ex.is_default && !is_default {
            return Err(AppError::invalid(
                "isDefault",
                "A loja precisa de um depósito padrão: marque outro como padrão.",
            ));
        }
    }

    if is_default {
        let self_id = existing.map(|e| e.id).unwrap_or_else(Uuid::nil);
        let others: Vec<WarehouseRow> = sqlx::query_as(
            r#"
            UPDATE public.warehouse
            SET is_default = false, updated_at = $4, updated_by = $5
            WHERE tenant_id = $1 AND store_id = $2 AND is_default AND id <> $3
            RETURNING id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
            "#,
        )
        .bind(tenant)
        .bind(store_id)
        .bind(self_id)
        .bind(now)
        .bind(actor)
        .fetch_all(&mut **tx)
        .await?;
        for other in others {
            record_audit(
                tx,
                rev_id,
                tenant,
                Some(actor),
                now,
                WAREHOUSE_ENTITY,
                other.id,
                REV_MOD,
                &other.snapshot(),
            )
            .await?;
        }
    }

    Ok((store_id, code.unwrap(), name.unwrap(), is_default, allow_sale, active))
}

#[utoipa::path(
    get,
    path = "/v1/warehouses",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(WarehouseQuery),
    responses((status = 200, description = "Depósitos", body = [WarehouseRow]))
)]
pub async fn list_warehouses(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<WarehouseQuery>,
) -> AppResult<PageResponse<WarehouseRow>> {
    let tenant = caller.allow("warehouses.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.warehouse
        WHERE tenant_id = $1
          AND ($2::uuid IS NULL OR store_id = $2)
          AND ($3::bool IS NULL OR active = $3)
          AND ($4 = '' OR public.search_text(code) LIKE public.search_text($5)
               OR public.search_text(name) LIKE public.search_text($5))
        "#,
    )
    .bind(tenant)
    .bind(query.store_id)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let items: Vec<WarehouseRow> = sqlx::query_as(
        r#"
        SELECT id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        FROM public.warehouse
        WHERE tenant_id = $1
          AND ($2::uuid IS NULL OR store_id = $2)
          AND ($3::bool IS NULL OR active = $3)
          AND ($4 = '' OR public.search_text(code) LIKE public.search_text($5)
               OR public.search_text(name) LIKE public.search_text($5))
        ORDER BY code, id
        LIMIT $6 OFFSET $7
        "#,
    )
    .bind(tenant)
    .bind(query.store_id)
    .bind(query.active)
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
        base_path: "/v1/warehouses".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/warehouses/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do depósito")),
    responses((status = 200, description = "Depósito encontrado", body = WarehouseRow))
)]
pub async fn get_warehouse(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<WarehouseRow>> {
    let tenant = caller.allow("warehouses.read")?;
    let row: WarehouseRow = sqlx::query_as(
        "SELECT id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at FROM public.warehouse WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    post,
    path = "/v1/warehouses",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = WarehouseRequest,
    responses((status = 201, description = "Depósito criado", body = WarehouseRow))
)]
pub async fn create_warehouse(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<WarehouseRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("warehouses.create")?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev_id = None;
    let (store_id, code, name, is_default, allow_sale, active) =
        validate_and_prepare_warehouse(&mut tx, &mut rev_id, tenant, caller.user_id, now, &req, None)
            .await?;

    let row: WarehouseRow = sqlx::query_as(
        r#"
        INSERT INTO public.warehouse (tenant_id, id, store_id, code, name, is_default, allow_sale, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $9, $10)
        RETURNING id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(store_id)
    .bind(&code)
    .bind(&name)
    .bind(is_default)
    .bind(allow_sale)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        WAREHOUSE_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(row, &format!("/v1/warehouses/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/warehouses/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do depósito")),
    request_body = WarehouseRequest,
    responses((status = 200, description = "Depósito atualizado", body = WarehouseRow))
)]
pub async fn update_warehouse(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<WarehouseRequest>,
) -> AppResult<Json<WarehouseRow>> {
    let tenant = caller.allow("warehouses.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: WarehouseRow = sqlx::query_as(
        "SELECT id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at FROM public.warehouse WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut rev_id = None;
    let (store_id, code, name, is_default, allow_sale, active) = validate_and_prepare_warehouse(
        &mut tx,
        &mut rev_id,
        tenant,
        caller.user_id,
        now,
        &req,
        Some(&existing),
    )
    .await?;

    let row: WarehouseRow = sqlx::query_as(
        r#"
        UPDATE public.warehouse
        SET store_id = $3, code = $4, name = $5, is_default = $6, allow_sale = $7, active = $8, updated_at = $9, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(store_id)
    .bind(&code)
    .bind(&name)
    .bind(is_default)
    .bind(allow_sale)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        WAREHOUSE_ENTITY,
        row.id,
        REV_MOD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    delete,
    path = "/v1/warehouses/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do depósito")),
    responses(
        (status = 204, description = "Depósito excluído"),
        (status = 409, description = "Depósito padrão ou com saldo")
    )
)]
pub async fn delete_warehouse(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("warehouses.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: WarehouseRow = sqlx::query_as(
        "SELECT id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at FROM public.warehouse WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.is_default {
        return Err(AppError::conflict(
            "default_warehouse",
            "O depósito padrão da loja não pode ser excluído.",
        ));
    }
    let stocked: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.stock_balance WHERE tenant_id = $1 AND warehouse_id = $2 AND quantity <> 0)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if stocked {
        return Err(AppError::conflict(
            "warehouse_not_empty",
            "O depósito ainda tem saldo de estoque.",
        ));
    }

    sqlx::query("DELETE FROM public.warehouse WHERE tenant_id = $1 AND id = $2")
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
        WAREHOUSE_ENTITY,
        existing.id,
        REV_DEL,
        &existing.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/warehouses/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Depósitos na lixeira", body = [RevisionView]))
)]
pub async fn trash_warehouses(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("warehouses.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, WAREHOUSE_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/warehouses/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/warehouses/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do depósito")),
    responses((status = 200, description = "Depósito restaurado", body = WarehouseRow))
)]
pub async fn restore_warehouse(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<WarehouseRow>> {
    let tenant = caller.allow("warehouses.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, WAREHOUSE_ENTITY, id).await?;
    let store_id = data
        .get("storeId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok())
        .ok_or_else(|| AppError::invalid("storeId", "Loja não encontrada."))?;
    let code = data.get("code").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let allow_sale = data.get("allowSale").and_then(|v| v.as_bool()).unwrap_or(true);
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    let row: WarehouseRow = sqlx::query_as(
        r#"
        INSERT INTO public.warehouse (tenant_id, id, store_id, code, name, is_default, allow_sale, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, false, $6, $7, $8, $9, $8, $9)
        RETURNING id, store_id, code, name, is_default, allow_sale, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(store_id)
    .bind(&code)
    .bind(&name)
    .bind(allow_sale)
    .bind(active)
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
        WAREHOUSE_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/warehouses/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do depósito")),
    responses((status = 200, description = "Histórico do depósito", body = [RevisionView]))
)]
pub async fn warehouse_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("warehouses.audit")?;
    let revs = list_revisions(&state.db, tenant, WAREHOUSE_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}
