use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Duration, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, Postgres, QueryBuilder};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, today_brt},
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::finance::service::{
    CREDIT, DEBIT, NewTransaction, TRANSACTION_COLUMNS, TransactionRow, TransactionView, fmt_dec2,
    lock_accounts, lock_transaction, post_transaction, require_account, reverse_transaction,
    scale2,
};

const ENTITY_COST_CENTER: &str = "CostCenter";
const ENTITY_ACCOUNT: &str = "FinancialAccount";
const ENTITY_CATEGORY: &str = "FinancialCategory";
const ENTITY_TRANSFER: &str = "FinancialTransfer";

const ACCOUNT_KINDS: &[&str] = &[
    "cash",
    "checking",
    "savings",
    "digital_wallet",
    "card_receivables",
    "investment",
];

const DRE_GROUPS: &[&str] = &[
    "gross_revenue",
    "deductions",
    "cogs",
    "operating_expenses",
    "financial_income",
    "financial_expenses",
    "other",
];

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Cost centers
        .route(
            "/v1/cost-centers",
            get(list_cost_centers).post(create_cost_center),
        )
        .route("/v1/cost-centers/trash", get(trash_cost_centers))
        .route(
            "/v1/cost-centers/{id}",
            get(get_cost_center)
                .put(update_cost_center)
                .delete(delete_cost_center),
        )
        .route("/v1/cost-centers/{id}/restore", post(restore_cost_center))
        .route("/v1/cost-centers/{id}/revisions", get(revisions_cost_center))
        // Financial accounts
        .route(
            "/v1/financial-accounts",
            get(list_accounts).post(create_account),
        )
        .route("/v1/financial-accounts/trash", get(trash_accounts))
        .route(
            "/v1/financial-accounts/{id}",
            get(get_account).put(update_account).delete(delete_account),
        )
        .route("/v1/financial-accounts/{id}/statement", get(account_statement))
        .route("/v1/financial-accounts/{id}/restore", post(restore_account))
        .route("/v1/financial-accounts/{id}/revisions", get(revisions_account))
        // Financial categories
        .route(
            "/v1/financial-categories",
            get(list_categories).post(create_category),
        )
        .route("/v1/financial-categories/tree", get(category_tree))
        .route("/v1/financial-categories/trash", get(trash_categories))
        .route(
            "/v1/financial-categories/{id}",
            get(get_category)
                .put(update_category)
                .delete(delete_category),
        )
        .route(
            "/v1/financial-categories/{id}/restore",
            post(restore_category),
        )
        .route(
            "/v1/financial-categories/{id}/revisions",
            get(revisions_category),
        )
        // Financial transfers
        .route(
            "/v1/financial-transfers",
            get(list_transfers).post(create_transfer),
        )
        .route("/v1/financial-transfers/trash", get(trash_transfers))
        .route(
            "/v1/financial-transfers/{id}",
            get(get_transfer)
                .put(update_transfer)
                .delete(delete_transfer),
        )
        .route(
            "/v1/financial-transfers/{id}/revisions",
            get(revisions_transfer),
        )
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn created_response<T: Serialize>(location: String, body: T) -> Response {
    let mut resp = (StatusCode::CREATED, Json(body)).into_response();
    if let Ok(val) = HeaderValue::from_str(&location) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    resp
}

fn is_valid_hex_color(s: &str) -> bool {
    let Some(hex) = s.strip_prefix('#') else {
        return false;
    };
    (hex.len() == 3 || hex.len() == 6) && hex.bytes().all(|b| b.is_ascii_hexdigit())
}

fn is_valid_bank_code(s: &str) -> bool {
    s.len() == 3 && s.bytes().all(|b| b.is_ascii_digit())
}

// ============================================================================
// COST CENTERS
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CostCenterView {
    pub id: Uuid,
    pub code: Option<String>,
    pub name: String,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CostCenterInput {
    pub code: Option<String>,
    pub name: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct CostCenterQuery {
    pub q: Option<String>,
    pub active: Option<bool>,
    pub code: Option<String>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

fn validate_cost_center(input: &CostCenterInput) -> AppResult<(Option<String>, String, bool)> {
    let mut errs = ValidationErrors::new();
    let code = trim_opt(input.code.as_deref());
    if let Some(ref c) = code {
        if c.chars().count() > 50 {
            errs.add("code", "tamanho deve ser no máximo 50");
        }
    }
    let name = trim_opt(input.name.as_deref()).unwrap_or_default();
    if name.is_empty() {
        errs.add("name", "não deve estar em branco");
    } else if name.chars().count() > 255 {
        errs.add("name", "tamanho deve ser no máximo 255");
    }
    errs.check()?;
    Ok((code, name, input.active.unwrap_or(true)))
}

#[utoipa::path(
    get,
    path = "/v1/cost-centers",
    tag = "CostCenter",
    params(CostCenterQuery),
    responses((status = 200, body = [CostCenterView])),
    security(("Bearer" = []))
)]
pub async fn list_cost_centers(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<CostCenterQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("cost_centers.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.cost_center WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(active) = q.active {
        count_qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref code) = trim_opt(q.code.as_deref()) {
        count_qb.push(" AND code = ").push_bind(code.clone());
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        count_qb
            .push(" AND (unaccent(coalesce(code,'')) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(name) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        "SELECT id, code, name, active, created_at, updated_at FROM public.cost_center WHERE tenant_id = ",
    );
    qb.push_bind(tenant);
    if let Some(active) = q.active {
        qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref code) = trim_opt(q.code.as_deref()) {
        qb.push(" AND code = ").push_bind(code.clone());
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        qb.push(" AND (unaccent(coalesce(code,'')) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(name) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    qb.push(" ORDER BY name, id LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let items: Vec<CostCenterView> = qb.build_query_as().fetch_all(&state.db).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/cost-centers").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/cost-centers/{id}",
    tag = "CostCenter",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = CostCenterView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CostCenterView>> {
    let tenant = caller.allow("cost_centers.read")?;
    let row: Option<CostCenterView> = sqlx::query_as(
        "SELECT id, code, name, active, created_at, updated_at FROM public.cost_center WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?))
}

#[utoipa::path(
    post,
    path = "/v1/cost-centers",
    tag = "CostCenter",
    request_body = CostCenterInput,
    responses((status = 201, body = CostCenterView)),
    security(("Bearer" = []))
)]
pub async fn create_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<CostCenterInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("cost_centers.create")?;
    let (code, name, active) = validate_cost_center(&input)?;
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    sqlx::query(
        r#"
        INSERT INTO public.cost_center (tenant_id, id, code, name, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = CostCenterView {
        id,
        code,
        name,
        active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_COST_CENTER,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    Ok(created_response(format!("/v1/cost-centers/{id}"), view))
}

#[utoipa::path(
    put,
    path = "/v1/cost-centers/{id}",
    tag = "CostCenter",
    params(("id" = Uuid, Path)),
    request_body = CostCenterInput,
    responses((status = 200, body = CostCenterView)),
    security(("Bearer" = []))
)]
pub async fn update_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CostCenterInput>,
) -> AppResult<Json<CostCenterView>> {
    let tenant = caller.allow("cost_centers.update")?;
    let (code, name, active) = validate_cost_center(&input)?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let existing: Option<CostCenterView> = sqlx::query_as(
        "SELECT id, code, name, active, created_at, updated_at FROM public.cost_center WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(existing) = existing else {
        return Err(AppError::not_found());
    };

    sqlx::query(
        r#"
        UPDATE public.cost_center
        SET code = $3, name = $4, active = $5, updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = CostCenterView {
        id,
        code,
        name,
        active,
        created_at: existing.created_at,
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_COST_CENTER,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/cost-centers/{id}",
    tag = "CostCenter",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("cost_centers.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: Option<CostCenterView> = sqlx::query_as(
        "SELECT id, code, name, active, created_at, updated_at FROM public.cost_center WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(existing) = existing else {
        return Err(AppError::not_found());
    };
    sqlx::query("DELETE FROM public.cost_center WHERE tenant_id = $1 AND id = $2")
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
        ENTITY_COST_CENTER,
        id,
        REV_DEL,
        &serde_json::to_value(&existing).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/cost-centers/trash",
    tag = "CostCenter",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_cost_centers(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("cost_centers.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_COST_CENTER, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/cost-centers/trash").into_response())
}

#[utoipa::path(
    post,
    path = "/v1/cost-centers/{id}/restore",
    tag = "CostCenter",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = CostCenterView)),
    security(("Bearer" = []))
)]
pub async fn restore_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CostCenterView>> {
    let tenant = caller.allow("cost_centers.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
        ORDER BY r.revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(ENTITY_COST_CENTER)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(data) = data else {
        return Err(AppError::not_found());
    };
    let code = data
        .get("code")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let name = data
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);
    sqlx::query(
        r#"
        INSERT INTO public.cost_center (tenant_id, id, code, name, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&code)
    .bind(&name)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;
    let view = CostCenterView {
        id,
        code,
        name,
        active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_COST_CENTER,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/cost-centers/{id}/revisions",
    tag = "CostCenter",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_cost_center(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("cost_centers.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_COST_CENTER, id).await?;
    Ok(Json(list))
}

// ============================================================================
// FINANCIAL ACCOUNTS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct AccountRow {
    id: Uuid,
    name: String,
    kind: String,
    store_id: Option<Uuid>,
    bank_code: Option<String>,
    bank_name: Option<String>,
    agency: Option<String>,
    account_number: Option<String>,
    pix_key: Option<String>,
    opening_balance: Decimal,
    opening_date: NaiveDate,
    current_balance: Decimal,
    color: Option<String>,
    active: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialAccountView {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub store_id: Option<Uuid>,
    pub bank_code: Option<String>,
    pub bank_name: Option<String>,
    pub agency: Option<String>,
    pub account_number: Option<String>,
    pub pix_key: Option<String>,
    pub opening_balance: String,
    pub opening_date: NaiveDate,
    pub current_balance: String,
    pub color: Option<String>,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl From<AccountRow> for FinancialAccountView {
    fn from(r: AccountRow) -> Self {
        Self {
            id: r.id,
            name: r.name,
            kind: r.kind,
            store_id: r.store_id,
            bank_code: r.bank_code,
            bank_name: r.bank_name,
            agency: r.agency,
            account_number: r.account_number,
            pix_key: r.pix_key,
            opening_balance: fmt_dec2(r.opening_balance),
            opening_date: r.opening_date,
            current_balance: fmt_dec2(r.current_balance),
            color: r.color,
            active: r.active,
            created_at: r.created_at,
            updated_at: r.updated_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialAccountInput {
    pub name: Option<String>,
    pub kind: Option<String>,
    pub store_id: Option<Uuid>,
    pub bank_code: Option<String>,
    pub bank_name: Option<String>,
    pub agency: Option<String>,
    pub account_number: Option<String>,
    pub pix_key: Option<String>,
    pub opening_balance: Option<Decimal>,
    pub opening_date: Option<NaiveDate>,
    pub color: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct AccountQuery {
    pub q: Option<String>,
    pub kind: Option<String>,
    pub store_id: Option<Uuid>,
    pub active: Option<bool>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct StatementQuery {
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AccountStatementView {
    pub account_id: Uuid,
    pub name: String,
    pub date_from: NaiveDate,
    pub date_to: NaiveDate,
    pub opening_balance: String,
    pub credits: String,
    pub debits: String,
    pub closing_balance: String,
    pub transactions: Vec<TransactionView>,
}

struct ValidatedAccount {
    name: String,
    kind: String,
    store_id: Option<Uuid>,
    bank_code: Option<String>,
    bank_name: Option<String>,
    agency: Option<String>,
    account_number: Option<String>,
    pix_key: Option<String>,
    opening_balance: Decimal,
    opening_date: NaiveDate,
    color: Option<String>,
    active: bool,
}

fn validate_account_input(input: &FinancialAccountInput) -> AppResult<ValidatedAccount> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(input.name.as_deref()).unwrap_or_default();
    if name.is_empty() {
        errs.add("name", "não deve estar em branco");
    } else if name.chars().count() > 255 {
        errs.add("name", "tamanho deve ser no máximo 255");
    }
    let kind = trim_opt(input.kind.as_deref()).unwrap_or_default();
    if kind.is_empty() {
        errs.add("kind", "não deve ser nulo");
    } else if !ACCOUNT_KINDS.contains(&kind.as_str()) {
        errs.add("kind", "valor inválido");
    }
    let bank_code = trim_opt(input.bank_code.as_deref());
    if let Some(ref bc) = bank_code {
        if !is_valid_bank_code(bc) {
            errs.add("bankCode", "deve conter 3 dígitos");
        }
    }
    let bank_name = trim_opt(input.bank_name.as_deref());
    if let Some(ref v) = bank_name {
        if v.chars().count() > 255 {
            errs.add("bankName", "tamanho deve ser no máximo 255");
        }
    }
    let agency = trim_opt(input.agency.as_deref());
    if let Some(ref v) = agency {
        if v.chars().count() > 20 {
            errs.add("agency", "tamanho deve ser no máximo 20");
        }
    }
    let account_number = trim_opt(input.account_number.as_deref());
    if let Some(ref v) = account_number {
        if v.chars().count() > 30 {
            errs.add("accountNumber", "tamanho deve ser no máximo 30");
        }
    }
    let pix_key = trim_opt(input.pix_key.as_deref());
    if let Some(ref v) = pix_key {
        if v.chars().count() > 255 {
            errs.add("pixKey", "tamanho deve ser no máximo 255");
        }
    }
    let color = trim_opt(input.color.as_deref());
    if let Some(ref c) = color {
        if !is_valid_hex_color(c) {
            errs.add("color", "cor inválida");
        }
    }
    errs.check()?;

    Ok(ValidatedAccount {
        name,
        kind,
        store_id: input.store_id,
        bank_code,
        bank_name,
        agency,
        account_number,
        pix_key,
        opening_balance: scale2(input.opening_balance.unwrap_or(Decimal::ZERO)),
        opening_date: input.opening_date.unwrap_or_else(today_brt),
        color,
        active: input.active.unwrap_or(true),
    })
}

const ACCOUNT_COLS: &str = "id, name, kind, store_id, bank_code, bank_name, agency, account_number, \
    pix_key, opening_balance, opening_date, current_balance, color, active, created_at, updated_at";

#[utoipa::path(
    get,
    path = "/v1/financial-accounts",
    tag = "FinancialAccount",
    params(AccountQuery),
    responses((status = 200, body = [FinancialAccountView])),
    security(("Bearer" = []))
)]
pub async fn list_accounts(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<AccountQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_accounts.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.financial_account WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
        count_qb.push(" AND kind = ").push_bind(kind.clone());
    }
    if let Some(store_id) = q.store_id {
        count_qb.push(" AND store_id = ").push_bind(store_id);
    }
    if let Some(active) = q.active {
        count_qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        count_qb
            .push(" AND (unaccent(name) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(coalesce(bank_name,'')) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {ACCOUNT_COLS} FROM public.financial_account WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
        qb.push(" AND kind = ").push_bind(kind.clone());
    }
    if let Some(store_id) = q.store_id {
        qb.push(" AND store_id = ").push_bind(store_id);
    }
    if let Some(active) = q.active {
        qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        qb.push(" AND (unaccent(name) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(coalesce(bank_name,'')) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    qb.push(" ORDER BY name, id LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let rows: Vec<AccountRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<FinancialAccountView> = rows.into_iter().map(Into::into).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-accounts").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-accounts/{id}",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FinancialAccountView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FinancialAccountView>> {
    let tenant = caller.allow("financial_accounts.read")?;
    let sql =
        format!("SELECT {ACCOUNT_COLS} FROM public.financial_account WHERE tenant_id = $1 AND id = $2");
    let row: Option<AccountRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?.into()))
}

#[utoipa::path(
    post,
    path = "/v1/financial-accounts",
    tag = "FinancialAccount",
    request_body = FinancialAccountInput,
    responses((status = 201, body = FinancialAccountView)),
    security(("Bearer" = []))
)]
pub async fn create_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<FinancialAccountInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_accounts.create")?;
    let v = validate_account_input(&input)?;
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    if let Some(store_id) = v.store_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.store WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(store_id)
        .fetch_one(&mut *tx)
        .await?;
        if !ok {
            return Err(AppError::invalid("storeId", "Loja não encontrada."));
        }
    }

    sqlx::query(
        r#"
        INSERT INTO public.financial_account (
            tenant_id, id, name, kind, store_id, bank_code, bank_name, agency, account_number,
            pix_key, opening_balance, opening_date, current_balance, color, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, $8, $9,
            $10, $11, $12, $11, $13, $14,
            $15, $16, $15, $16
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&v.name)
    .bind(&v.kind)
    .bind(v.store_id)
    .bind(&v.bank_code)
    .bind(&v.bank_name)
    .bind(&v.agency)
    .bind(&v.account_number)
    .bind(&v.pix_key)
    .bind(v.opening_balance)
    .bind(v.opening_date)
    .bind(&v.color)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialAccountView {
        id,
        name: v.name,
        kind: v.kind,
        store_id: v.store_id,
        bank_code: v.bank_code,
        bank_name: v.bank_name,
        agency: v.agency,
        account_number: v.account_number,
        pix_key: v.pix_key,
        opening_balance: fmt_dec2(v.opening_balance),
        opening_date: v.opening_date,
        current_balance: fmt_dec2(v.opening_balance),
        color: v.color,
        active: v.active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ACCOUNT,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    Ok(created_response(format!("/v1/financial-accounts/{id}"), view))
}

#[utoipa::path(
    put,
    path = "/v1/financial-accounts/{id}",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path)),
    request_body = FinancialAccountInput,
    responses((status = 200, body = FinancialAccountView)),
    security(("Bearer" = []))
)]
pub async fn update_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<FinancialAccountInput>,
) -> AppResult<Json<FinancialAccountView>> {
    let tenant = caller.allow("financial_accounts.update")?;
    let v = validate_account_input(&input)?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {ACCOUNT_COLS} FROM public.financial_account WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let Some(existing) = sqlx::query_as::<_, AccountRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
    else {
        return Err(AppError::not_found());
    };

    if let Some(store_id) = v.store_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.store WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(store_id)
        .fetch_one(&mut *tx)
        .await?;
        if !ok {
            return Err(AppError::invalid("storeId", "Loja não encontrada."));
        }
    }

    if v.opening_balance != existing.opening_balance {
        let used: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.financial_transaction WHERE tenant_id = $1 AND account_id = $2)",
        )
        .bind(tenant)
        .bind(id)
        .fetch_one(&mut *tx)
        .await?;
        if used {
            return Err(AppError::invalid(
                "openingBalance",
                "A conta já tem lançamentos: o saldo inicial não pode mais mudar.",
            ));
        }
    }

    let current_balance =
        scale2(existing.current_balance + v.opening_balance - existing.opening_balance);

    sqlx::query(
        r#"
        UPDATE public.financial_account
        SET name = $3, kind = $4, store_id = $5, bank_code = $6, bank_name = $7,
            agency = $8, account_number = $9, pix_key = $10, opening_balance = $11,
            opening_date = $12, current_balance = $13, color = $14, active = $15,
            updated_at = $16, updated_by = $17
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&v.name)
    .bind(&v.kind)
    .bind(v.store_id)
    .bind(&v.bank_code)
    .bind(&v.bank_name)
    .bind(&v.agency)
    .bind(&v.account_number)
    .bind(&v.pix_key)
    .bind(v.opening_balance)
    .bind(v.opening_date)
    .bind(current_balance)
    .bind(&v.color)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialAccountView {
        id,
        name: v.name,
        kind: v.kind,
        store_id: v.store_id,
        bank_code: v.bank_code,
        bank_name: v.bank_name,
        agency: v.agency,
        account_number: v.account_number,
        pix_key: v.pix_key,
        opening_balance: fmt_dec2(v.opening_balance),
        opening_date: v.opening_date,
        current_balance: fmt_dec2(current_balance),
        color: v.color,
        active: v.active,
        created_at: existing.created_at,
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ACCOUNT,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/financial-accounts/{id}",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("financial_accounts.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {ACCOUNT_COLS} FROM public.financial_account WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let Some(existing) = sqlx::query_as::<_, AccountRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
    else {
        return Err(AppError::not_found());
    };
    sqlx::query("DELETE FROM public.financial_account WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    let view: FinancialAccountView = existing.into();
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ACCOUNT,
        id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/financial-accounts/{id}/statement",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path), StatementQuery),
    responses((status = 200, body = AccountStatementView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn account_statement(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Query(q): Query<StatementQuery>,
) -> AppResult<Json<AccountStatementView>> {
    let tenant = caller.allow("financial_transactions.read")?;
    let to = q.date_to.unwrap_or_else(today_brt);
    let from = q.date_from.unwrap_or_else(|| to - Duration::days(29));

    let account: Option<(String, Decimal)> = sqlx::query_as(
        "SELECT name, opening_balance FROM public.financial_account WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    let Some((name, account_opening)) = account else {
        return Err(AppError::not_found());
    };
    if from > to {
        return Err(AppError::invalid(
            "dateFrom",
            "A data inicial deve ser até a final.",
        ));
    }

    let before: Option<Decimal> = sqlx::query_scalar(
        r#"
        SELECT SUM(CASE WHEN direction = 'credit' THEN amount ELSE -amount END)
        FROM public.financial_transaction
        WHERE tenant_id = $1 AND account_id = $2 AND transaction_date < $3
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(from)
    .fetch_one(&state.db)
    .await?;

    let sql = format!(
        "SELECT {TRANSACTION_COLUMNS} FROM public.financial_transaction \
         WHERE tenant_id = $1 AND account_id = $2 AND transaction_date >= $3 AND transaction_date <= $4 \
         ORDER BY transaction_date, id"
    );
    let list: Vec<TransactionRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(from)
        .bind(to)
        .fetch_all(&state.db)
        .await?;

    let mut credits = Decimal::ZERO;
    let mut debits = Decimal::ZERO;
    let mut transactions = Vec::with_capacity(list.len());
    for row in list {
        if row.direction == CREDIT {
            credits += row.amount;
        } else {
            debits += row.amount;
        }
        transactions.push(TransactionView::from(row));
    }

    let opening = scale2(account_opening + before.unwrap_or(Decimal::ZERO));
    let closing = scale2(opening + credits - debits);

    Ok(Json(AccountStatementView {
        account_id: id,
        name,
        date_from: from,
        date_to: to,
        opening_balance: fmt_dec2(opening),
        credits: fmt_dec2(credits),
        debits: fmt_dec2(debits),
        closing_balance: fmt_dec2(closing),
        transactions,
    }))
}

#[utoipa::path(
    get,
    path = "/v1/financial-accounts/trash",
    tag = "FinancialAccount",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_accounts(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_accounts.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_ACCOUNT, page, size).await?;
    Ok(
        PageResponse::new(items, page, size, total, "/v1/financial-accounts/trash")
            .into_response(),
    )
}

#[utoipa::path(
    post,
    path = "/v1/financial-accounts/{id}/restore",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FinancialAccountView)),
    security(("Bearer" = []))
)]
pub async fn restore_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FinancialAccountView>> {
    let tenant = caller.allow("financial_accounts.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
        ORDER BY r.revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(ENTITY_ACCOUNT)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(data) = data else {
        return Err(AppError::not_found());
    };
    let name = data
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    let kind = data
        .get("kind")
        .and_then(|v| v.as_str())
        .unwrap_or("checking")
        .to_string();
    let store_id = data
        .get("storeId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok());
    let bank_code = data
        .get("bankCode")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let bank_name = data
        .get("bankName")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let agency = data
        .get("agency")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let account_number = data
        .get("accountNumber")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let pix_key = data
        .get("pixKey")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let opening_balance = data
        .get("openingBalance")
        .and_then(|v| v.as_str())
        .and_then(|s| s.parse::<Decimal>().ok())
        .unwrap_or(Decimal::ZERO);
    let opening_date = data
        .get("openingDate")
        .and_then(|v| v.as_str())
        .and_then(|s| NaiveDate::parse_from_str(s, "%Y-%m-%d").ok())
        .unwrap_or_else(today_brt);
    let color = data
        .get("color")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    sqlx::query(
        r#"
        INSERT INTO public.financial_account (
            tenant_id, id, name, kind, store_id, bank_code, bank_name, agency, account_number,
            pix_key, opening_balance, opening_date, current_balance, color, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, $8, $9,
            $10, $11, $12, $11, $13, $14,
            $15, $16, $15, $16
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&kind)
    .bind(store_id)
    .bind(&bank_code)
    .bind(&bank_name)
    .bind(&agency)
    .bind(&account_number)
    .bind(&pix_key)
    .bind(opening_balance)
    .bind(opening_date)
    .bind(&color)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialAccountView {
        id,
        name,
        kind,
        store_id,
        bank_code,
        bank_name,
        agency,
        account_number,
        pix_key,
        opening_balance: fmt_dec2(opening_balance),
        opening_date,
        current_balance: fmt_dec2(opening_balance),
        color,
        active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ACCOUNT,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/financial-accounts/{id}/revisions",
    tag = "FinancialAccount",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_account(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("financial_accounts.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_ACCOUNT, id).await?;
    Ok(Json(list))
}

// ============================================================================
// FINANCIAL CATEGORIES
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialCategoryView {
    pub id: Uuid,
    pub parent_id: Option<Uuid>,
    pub code: Option<String>,
    pub name: String,
    pub kind: String,
    pub dre_group: Option<String>,
    pub is_system: bool,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialCategoryTreeNode {
    #[serde(flatten)]
    pub category: FinancialCategoryView,
    #[schema(no_recursion)]
    pub children: Vec<FinancialCategoryTreeNode>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialCategoryInput {
    pub parent_id: Option<Uuid>,
    pub code: Option<String>,
    pub name: Option<String>,
    pub kind: Option<String>,
    pub dre_group: Option<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct CategoryQuery {
    pub q: Option<String>,
    pub kind: Option<String>,
    pub dre_group: Option<String>,
    pub active: Option<bool>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

struct ValidatedCategory {
    parent_id: Option<Uuid>,
    code: Option<String>,
    name: String,
    kind: String,
    dre_group: Option<String>,
    active: bool,
}

fn validate_category_input(input: &FinancialCategoryInput) -> AppResult<ValidatedCategory> {
    let mut errs = ValidationErrors::new();
    let code = trim_opt(input.code.as_deref());
    if let Some(ref c) = code {
        if c.chars().count() > 50 {
            errs.add("code", "tamanho deve ser no máximo 50");
        }
    }
    let name = trim_opt(input.name.as_deref()).unwrap_or_default();
    if name.is_empty() {
        errs.add("name", "não deve estar em branco");
    } else if name.chars().count() > 255 {
        errs.add("name", "tamanho deve ser no máximo 255");
    }
    let kind = trim_opt(input.kind.as_deref()).unwrap_or_default();
    if kind.is_empty() {
        errs.add("kind", "não deve ser nulo");
    } else if kind != "income" && kind != "expense" {
        errs.add("kind", "valor inválido");
    }
    let dre_group = trim_opt(input.dre_group.as_deref());
    if let Some(ref g) = dre_group {
        if !DRE_GROUPS.contains(&g.as_str()) {
            errs.add("dreGroup", "valor inválido");
        }
    }
    errs.check()?;

    Ok(ValidatedCategory {
        parent_id: input.parent_id,
        code,
        name,
        kind,
        dre_group,
        active: input.active.unwrap_or(true),
    })
}

async fn validate_category_parent(
    tx: &mut sqlx::Transaction<'_, Postgres>,
    tenant: &str,
    self_id: Option<Uuid>,
    parent_id: Option<Uuid>,
    kind: &str,
) -> AppResult<()> {
    let Some(pid) = parent_id else {
        return Ok(());
    };
    let parent_kind: Option<String> = sqlx::query_scalar(
        "SELECT kind FROM public.financial_category WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(pid)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(parent_kind) = parent_kind else {
        return Err(AppError::invalid(
            "parentId",
            "Categoria pai não encontrada.",
        ));
    };
    if parent_kind != kind {
        return Err(AppError::invalid(
            "parentId",
            "A categoria pai deve ser do mesmo tipo.",
        ));
    }
    if let Some(me) = self_id {
        let mut current = Some(pid);
        while let Some(cid) = current {
            if cid == me {
                return Err(AppError::invalid(
                    "parentId",
                    "A categoria não pode ficar abaixo dela mesma.",
                ));
            }
            let next: Option<Option<Uuid>> = sqlx::query_scalar(
                "SELECT parent_id FROM public.financial_category WHERE tenant_id = $1 AND id = $2",
            )
            .bind(tenant)
            .bind(cid)
            .fetch_optional(&mut **tx)
            .await?;
            current = next.flatten();
        }
    }
    Ok(())
}

const CAT_COLS: &str =
    "id, parent_id, code, name, kind, dre_group, is_system, active, created_at, updated_at";

#[utoipa::path(
    get,
    path = "/v1/financial-categories",
    tag = "FinancialCategory",
    params(CategoryQuery),
    responses((status = 200, body = [FinancialCategoryView])),
    security(("Bearer" = []))
)]
pub async fn list_categories(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<CategoryQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_categories.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.financial_category WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
        count_qb.push(" AND kind = ").push_bind(kind.clone());
    }
    if let Some(ref dre) = trim_opt(q.dre_group.as_deref()) {
        count_qb.push(" AND dre_group = ").push_bind(dre.clone());
    }
    if let Some(active) = q.active {
        count_qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        count_qb
            .push(" AND (unaccent(coalesce(code,'')) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(name) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {CAT_COLS} FROM public.financial_category WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
        qb.push(" AND kind = ").push_bind(kind.clone());
    }
    if let Some(ref dre) = trim_opt(q.dre_group.as_deref()) {
        qb.push(" AND dre_group = ").push_bind(dre.clone());
    }
    if let Some(active) = q.active {
        qb.push(" AND active = ").push_bind(active);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        qb.push(" AND (unaccent(coalesce(code,'')) ILIKE unaccent(")
            .push_bind(pat.clone())
            .push(") ESCAPE '\\' OR unaccent(name) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\')");
    }
    qb.push(" ORDER BY code IS NULL, code, name, id LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let items: Vec<FinancialCategoryView> = qb.build_query_as().fetch_all(&state.db).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-categories").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-categories/tree",
    tag = "FinancialCategory",
    responses((status = 200, body = [FinancialCategoryTreeNode])),
    security(("Bearer" = []))
)]
pub async fn category_tree(
    State(state): State<Arc<AppState>>,
    caller: Caller,
) -> AppResult<Json<Vec<FinancialCategoryTreeNode>>> {
    let tenant = caller.allow("financial_categories.read")?;
    let sql = format!(
        "SELECT {CAT_COLS} FROM public.financial_category WHERE tenant_id = $1 ORDER BY code IS NULL, code, name, id"
    );
    let rows: Vec<FinancialCategoryView> = sqlx::query_as(&sql)
        .bind(tenant)
        .fetch_all(&state.db)
        .await?;

    let mut by_parent: HashMap<Option<Uuid>, Vec<FinancialCategoryView>> = HashMap::new();
    let ids: std::collections::HashSet<Uuid> = rows.iter().map(|r| r.id).collect();
    for r in rows {
        let parent = r.parent_id.filter(|pid| ids.contains(pid));
        by_parent.entry(parent).or_default().push(r);
    }

    fn build(
        parent: Option<Uuid>,
        map: &mut HashMap<Option<Uuid>, Vec<FinancialCategoryView>>,
    ) -> Vec<FinancialCategoryTreeNode> {
        let list = map.remove(&parent).unwrap_or_default();
        list.into_iter()
            .map(|cat| {
                let id = cat.id;
                let children = build(Some(id), map);
                FinancialCategoryTreeNode {
                    category: cat,
                    children,
                }
            })
            .collect()
    }

    Ok(Json(build(None, &mut by_parent)))
}

#[utoipa::path(
    get,
    path = "/v1/financial-categories/{id}",
    tag = "FinancialCategory",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FinancialCategoryView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FinancialCategoryView>> {
    let tenant = caller.allow("financial_categories.read")?;
    let sql = format!(
        "SELECT {CAT_COLS} FROM public.financial_category WHERE tenant_id = $1 AND id = $2"
    );
    let row: Option<FinancialCategoryView> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?))
}

#[utoipa::path(
    post,
    path = "/v1/financial-categories",
    tag = "FinancialCategory",
    request_body = FinancialCategoryInput,
    responses((status = 201, body = FinancialCategoryView)),
    security(("Bearer" = []))
)]
pub async fn create_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<FinancialCategoryInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_categories.create")?;
    let v = validate_category_input(&input)?;
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    validate_category_parent(&mut tx, tenant, None, v.parent_id, &v.kind).await?;

    sqlx::query(
        r#"
        INSERT INTO public.financial_category (
            tenant_id, id, parent_id, code, name, kind, dre_group, is_system, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, false, $8, $9, $10, $9, $10)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(v.parent_id)
    .bind(&v.code)
    .bind(&v.name)
    .bind(&v.kind)
    .bind(&v.dre_group)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialCategoryView {
        id,
        parent_id: v.parent_id,
        code: v.code,
        name: v.name,
        kind: v.kind,
        dre_group: v.dre_group,
        is_system: false,
        active: v.active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_CATEGORY,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    Ok(created_response(
        format!("/v1/financial-categories/{id}"),
        view,
    ))
}

#[utoipa::path(
    put,
    path = "/v1/financial-categories/{id}",
    tag = "FinancialCategory",
    params(("id" = Uuid, Path)),
    request_body = FinancialCategoryInput,
    responses((status = 200, body = FinancialCategoryView)),
    security(("Bearer" = []))
)]
pub async fn update_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<FinancialCategoryInput>,
) -> AppResult<Json<FinancialCategoryView>> {
    let tenant = caller.allow("financial_categories.update")?;
    let v = validate_category_input(&input)?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {CAT_COLS} FROM public.financial_category WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let Some(existing) = sqlx::query_as::<_, FinancialCategoryView>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
    else {
        return Err(AppError::not_found());
    };

    validate_category_parent(&mut tx, tenant, Some(id), v.parent_id, &v.kind).await?;

    sqlx::query(
        r#"
        UPDATE public.financial_category
        SET parent_id = $3, code = $4, name = $5, kind = $6, dre_group = $7, active = $8,
            updated_at = $9, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(v.parent_id)
    .bind(&v.code)
    .bind(&v.name)
    .bind(&v.kind)
    .bind(&v.dre_group)
    .bind(v.active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialCategoryView {
        id,
        parent_id: v.parent_id,
        code: v.code,
        name: v.name,
        kind: v.kind,
        dre_group: v.dre_group,
        is_system: existing.is_system,
        active: v.active,
        created_at: existing.created_at,
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_CATEGORY,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/financial-categories/{id}",
    tag = "FinancialCategory",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("financial_categories.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {CAT_COLS} FROM public.financial_category WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let Some(existing) = sqlx::query_as::<_, FinancialCategoryView>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
    else {
        return Err(AppError::not_found());
    };
    if existing.is_system {
        return Err(AppError::conflict(
            "system_record",
            "As categorias padrão não podem ser excluídas.",
        ));
    }
    sqlx::query("DELETE FROM public.financial_category WHERE tenant_id = $1 AND id = $2")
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
        ENTITY_CATEGORY,
        id,
        REV_DEL,
        &serde_json::to_value(&existing).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/financial-categories/trash",
    tag = "FinancialCategory",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_categories(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_categories.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_CATEGORY, page, size).await?;
    Ok(
        PageResponse::new(items, page, size, total, "/v1/financial-categories/trash")
            .into_response(),
    )
}

#[utoipa::path(
    post,
    path = "/v1/financial-categories/{id}/restore",
    tag = "FinancialCategory",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FinancialCategoryView)),
    security(("Bearer" = []))
)]
pub async fn restore_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FinancialCategoryView>> {
    let tenant = caller.allow("financial_categories.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
        ORDER BY r.revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(ENTITY_CATEGORY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(data) = data else {
        return Err(AppError::not_found());
    };
    let parent_id = data
        .get("parentId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok());
    let code = data
        .get("code")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let name = data
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    let kind = data
        .get("kind")
        .and_then(|v| v.as_str())
        .unwrap_or("expense")
        .to_string();
    let dre_group = data
        .get("dreGroup")
        .and_then(|v| v.as_str())
        .map(ToOwned::to_owned);
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    sqlx::query(
        r#"
        INSERT INTO public.financial_category (
            tenant_id, id, parent_id, code, name, kind, dre_group, is_system, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, false, $8, $9, $10, $9, $10)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(parent_id)
    .bind(&code)
    .bind(&name)
    .bind(&kind)
    .bind(&dre_group)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = FinancialCategoryView {
        id,
        parent_id,
        code,
        name,
        kind,
        dre_group,
        is_system: false,
        active,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_CATEGORY,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/financial-categories/{id}/revisions",
    tag = "FinancialCategory",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_category(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("financial_categories.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_CATEGORY, id).await?;
    Ok(Json(list))
}

// ============================================================================
// FINANCIAL TRANSFERS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct TransferRow {
    id: Uuid,
    from_account_id: Uuid,
    to_account_id: Uuid,
    amount: Decimal,
    transfer_date: NaiveDate,
    description: Option<String>,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialTransferView {
    pub id: Uuid,
    pub from_account_id: Uuid,
    pub to_account_id: Uuid,
    pub amount: String,
    pub transfer_date: NaiveDate,
    pub description: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl From<TransferRow> for FinancialTransferView {
    fn from(r: TransferRow) -> Self {
        Self {
            id: r.id,
            from_account_id: r.from_account_id,
            to_account_id: r.to_account_id,
            amount: fmt_dec2(r.amount),
            transfer_date: r.transfer_date,
            description: r.description,
            created_at: r.created_at,
            updated_at: r.updated_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FinancialTransferInput {
    pub from_account_id: Option<Uuid>,
    pub to_account_id: Option<Uuid>,
    pub amount: Option<Decimal>,
    pub transfer_date: Option<NaiveDate>,
    pub description: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct TransferQuery {
    pub q: Option<String>,
    pub from_account_id: Option<Uuid>,
    pub to_account_id: Option<Uuid>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

const TRANSFER_COLS: &str =
    "id, from_account_id, to_account_id, amount, transfer_date, description, created_at, updated_at";

#[utoipa::path(
    get,
    path = "/v1/financial-transfers",
    tag = "FinancialTransfer",
    params(TransferQuery),
    responses((status = 200, body = [FinancialTransferView])),
    security(("Bearer" = []))
)]
pub async fn list_transfers(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<TransferQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_transfers.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.financial_transfer WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(from_id) = q.from_account_id {
        count_qb.push(" AND from_account_id = ").push_bind(from_id);
    }
    if let Some(to_id) = q.to_account_id {
        count_qb.push(" AND to_account_id = ").push_bind(to_id);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        count_qb
            .push(" AND unaccent(coalesce(description,'')) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\'");
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {TRANSFER_COLS} FROM public.financial_transfer WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    if let Some(from_id) = q.from_account_id {
        qb.push(" AND from_account_id = ").push_bind(from_id);
    }
    if let Some(to_id) = q.to_account_id {
        qb.push(" AND to_account_id = ").push_bind(to_id);
    }
    if let Some(ref text) = trim_opt(q.q.as_deref()) {
        let pat = search_pattern(text);
        qb.push(" AND unaccent(coalesce(description,'')) ILIKE unaccent(")
            .push_bind(pat)
            .push(") ESCAPE '\\'");
    }
    qb.push(" ORDER BY transfer_date DESC, id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let rows: Vec<TransferRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<FinancialTransferView> = rows.into_iter().map(Into::into).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-transfers").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-transfers/{id}",
    tag = "FinancialTransfer",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FinancialTransferView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_transfer(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FinancialTransferView>> {
    let tenant = caller.allow("financial_transfers.read")?;
    let sql = format!(
        "SELECT {TRANSFER_COLS} FROM public.financial_transfer WHERE tenant_id = $1 AND id = $2"
    );
    let row: Option<TransferRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?.into()))
}

#[utoipa::path(
    post,
    path = "/v1/financial-transfers",
    tag = "FinancialTransfer",
    request_body = FinancialTransferInput,
    responses((status = 201, body = FinancialTransferView)),
    security(("Bearer" = []))
)]
pub async fn create_transfer(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<FinancialTransferInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_transfers.create")?;
    let mut errs = ValidationErrors::new();
    if input.from_account_id.is_none() {
        errs.add("fromAccountId", "não deve ser nulo");
    }
    if input.to_account_id.is_none() {
        errs.add("toAccountId", "não deve ser nulo");
    }
    match input.amount {
        None => errs.add("amount", "não deve ser nulo"),
        Some(a) if a <= Decimal::ZERO => errs.add("amount", "deve ser maior que zero"),
        _ => {}
    }
    let description = trim_opt(input.description.as_deref());
    if let Some(ref d) = description {
        if d.chars().count() > 255 {
            errs.add("description", "tamanho deve ser no máximo 255");
        }
    }
    errs.check()?;

    let transfer_date = input.transfer_date.unwrap_or_else(today_brt);
    if transfer_date > today_brt() {
        return Err(AppError::invalid(
            "transferDate",
            "A data não pode ser futura.",
        ));
    }

    let amount = scale2(input.amount.unwrap());
    let id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let from_id = require_account(&mut tx, tenant, input.from_account_id, "fromAccountId").await?;
    let to_id = require_account(&mut tx, tenant, input.to_account_id, "toAccountId").await?;
    if from_id == to_id {
        return Err(AppError::invalid(
            "toAccountId",
            "O destino deve ser outra conta.",
        ));
    }

    sqlx::query(
        r#"
        INSERT INTO public.financial_transfer (
            tenant_id, id, from_account_id, to_account_id, amount, transfer_date, description,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $8, $9)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(from_id)
    .bind(to_id)
    .bind(amount)
    .bind(transfer_date)
    .bind(&description)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    lock_accounts(&mut tx, tenant, &[from_id, to_id]).await?;
    let tx_desc = description
        .clone()
        .unwrap_or_else(|| "Transferência".to_string());
    for (acc, dir) in [(from_id, DEBIT), (to_id, CREDIT)] {
        let mut nt = NewTransaction::simple(acc, dir, amount, "transfer", tx_desc.clone());
        nt.transaction_date = Some(transfer_date);
        nt.transfer_id = Some(id);
        post_transaction(&mut tx, tenant, caller.user_id, now, nt).await?;
    }

    let view = FinancialTransferView {
        id,
        from_account_id: from_id,
        to_account_id: to_id,
        amount: fmt_dec2(amount),
        transfer_date,
        description,
        created_at: Some(now),
        updated_at: Some(now),
    };
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_TRANSFER,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    Ok(created_response(
        format!("/v1/financial-transfers/{id}"),
        view,
    ))
}

#[utoipa::path(
    put,
    path = "/v1/financial-transfers/{id}",
    tag = "FinancialTransfer",
    params(("id" = Uuid, Path)),
    request_body = FinancialTransferInput,
    responses((status = 409)),
    security(("Bearer" = []))
)]
pub async fn update_transfer(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(_input): Json<FinancialTransferInput>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("financial_transfers.update")?;
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.financial_transfer WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }
    Err(AppError::conflict(
        "immutable",
        "Uma transferência não é alterada: exclua-a e faça outra.",
    ))
}

#[utoipa::path(
    delete,
    path = "/v1/financial-transfers/{id}",
    tag = "FinancialTransfer",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_transfer(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("financial_transfers.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {TRANSFER_COLS} FROM public.financial_transfer WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let Some(existing) = sqlx::query_as::<_, TransferRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
    else {
        return Err(AppError::not_found());
    };

    let tx_ids: Vec<Uuid> = sqlx::query_scalar(
        r#"
        SELECT id FROM public.financial_transaction
        WHERE tenant_id = $1 AND transfer_id = $2 AND kind = 'transfer' AND reversed_at IS NULL
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *tx)
    .await?;

    lock_accounts(
        &mut tx,
        tenant,
        &[existing.from_account_id, existing.to_account_id],
    )
    .await?;

    let mut rev_id = None;
    for tx_id in tx_ids {
        if let Some(orig) = lock_transaction(&mut tx, tenant, tx_id).await? {
            reverse_transaction(&mut tx, &mut rev_id, tenant, caller.user_id, now, &orig, "")
                .await?;
        }
    }

    sqlx::query("DELETE FROM public.financial_transfer WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let view: FinancialTransferView = existing.into();
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_TRANSFER,
        id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/financial-transfers/trash",
    tag = "FinancialTransfer",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_transfers(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_transfers.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_TRANSFER, page, size).await?;
    Ok(
        PageResponse::new(items, page, size, total, "/v1/financial-transfers/trash")
            .into_response(),
    )
}

#[utoipa::path(
    get,
    path = "/v1/financial-transfers/{id}/revisions",
    tag = "FinancialTransfer",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_transfer(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("financial_transfers.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_TRANSFER, id).await?;
    Ok(Json(list))
}
