use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, QueryBuilder};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::PlatformCaller,
    crypto::password_policy_errors,
    error::{AppError, AppResult, ValidationErrors},
    ids::now_utc,
    mail::Mailer,
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::billing::service::{
    INVOICE_COLUMNS, InvoiceRow, InvoiceView, SubscriptionView, load_subscription,
};

use super::session::{
    ACCOUNT_COLUMNS, PlatformAccountRow, PlatformAccountView, create_platform_account,
    normalize_email,
};

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route(
            "/v1/platform/accounts",
            get(list_accounts).post(create_account),
        )
        .route("/v1/platform/accounts/{id}", put(update_account))
        .route("/v1/platform/accounts/{id}/block", post(block_account))
        .route("/v1/platform/accounts/{id}/unblock", post(unblock_account))
        .route(
            "/v1/platform/accounts/{id}/reset-mfa",
            post(reset_account_mfa),
        )
        .route("/v1/platform/companies", get(list_companies))
        .route("/v1/platform/companies/{id}", get(get_company))
        .route("/v1/platform/companies/{id}/block", post(block_company))
        .route("/v1/platform/companies/{id}/unblock", post(unblock_company))
        .route("/v1/platform/users", get(list_users))
        .route("/v1/platform/users/{id}", get(get_user))
        .route("/v1/platform/users/{id}/block", post(block_user))
        .route("/v1/platform/users/{id}/unblock", post(unblock_user))
        .route("/v1/platform/users/{id}/signout", post(signout_user))
        .route("/v1/platform/users/{id}/reset-mfa", post(reset_user_mfa))
        .route("/v1/platform/audit", get(list_audit))
}

// ---------------------------------------------------------------------------
// DTOs
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReasonInput {
    pub reason: String,
}

fn validate_reason(raw: &str) -> AppResult<String> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return Err(AppError::invalid("reason", "Informe o motivo."));
    }
    if trimmed.chars().count() > 500 {
        return Err(AppError::invalid(
            "reason",
            "O motivo pode ter no máximo 500 caracteres.",
        ));
    }
    Ok(trimmed.to_string())
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CreatePlatformAccountInput {
    pub email: String,
    pub name: String,
    pub password: String,
    pub role: Option<String>,
    pub partner_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UpdatePlatformAccountInput {
    pub name: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyPartnerRef {
    pub id: Uuid,
    pub name: Option<String>,
    pub since: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformCompanyView {
    pub id: String,
    pub cnpj: String,
    pub trade_name: String,
    pub legal_name: String,
    pub status: String,
    pub email: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub last_access_at: Option<DateTime<Utc>>,
    pub blocked_at: Option<DateTime<Utc>>,
    pub blocked_reason: Option<String>,
    pub members: i64,
    pub owners: Option<String>,
    pub plan: Option<String>,
    pub subscription_status: Option<String>,
    pub trial_ends_at: Option<DateTime<Utc>>,
    pub partner: Option<CompanyPartnerRef>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub stores: Option<i64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    #[schema(value_type = Option<SubscriptionView>)]
    pub subscription: Option<Option<SubscriptionView>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub invoices: Option<Vec<InvoiceView>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub users: Option<Vec<CompanyMemberSummaryView>>,
}

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyMemberSummaryView {
    pub user_id: Uuid,
    pub name: String,
    pub email: String,
    pub status: String,
    pub roles: Vec<String>,
    pub blocked_at: Option<DateTime<Utc>>,
    pub last_login_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformCompaniesQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub status: Option<String>,
    pub subscription: Option<String>,
    pub partner_id: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformUserView {
    pub id: Uuid,
    pub name: String,
    pub email: String,
    pub created_at: Option<DateTime<Utc>>,
    pub last_login_at: Option<DateTime<Utc>>,
    pub blocked_at: Option<DateTime<Utc>>,
    pub blocked_reason: Option<String>,
    pub mfa_enabled: bool,
    pub companies: i64,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub sessions: Option<i64>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub memberships: Option<Vec<UserCompanySummaryView>>,
}

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UserCompanySummaryView {
    pub company_id: String,
    pub trade_name: String,
    pub company_status: String,
    pub status: String,
    pub roles: Vec<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformUsersQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub blocked: Option<bool>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformAuditView {
    pub id: Uuid,
    pub account_id: Option<Uuid>,
    pub account_name: Option<String>,
    pub account_email: Option<String>,
    pub action: String,
    pub target_type: Option<String>,
    pub target_id: Option<String>,
    pub data: Value,
    pub ip: Option<String>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformAuditQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub account_id: Option<Uuid>,
    pub target_type: Option<String>,
    pub target_id: Option<String>,
}

// ---------------------------------------------------------------------------
// Accounts
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/platform/accounts",
    tag = "platform",
    responses((status = 200, body = Vec<PlatformAccountView>)),
    security(("platformAuth" = []))
)]
pub async fn list_accounts(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<Vec<PlatformAccountView>>> {
    caller.require_operator()?;
    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account ORDER BY status, name");
    let rows: Vec<PlatformAccountRow> = sqlx::query_as(&sql).fetch_all(&state.db).await?;
    Ok(Json(rows.iter().map(PlatformAccountView::from).collect()))
}

#[utoipa::path(
    post,
    path = "/v1/platform/accounts",
    tag = "platform",
    request_body = CreatePlatformAccountInput,
    responses((status = 201, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn create_account(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Json(input): Json<CreatePlatformAccountInput>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let mut errs = ValidationErrors::default();
    let email = normalize_email(&input.email);
    if email.is_empty() || !email.contains('@') {
        errs.add("email", "Informe um e-mail válido.");
    }
    let name = input.name.trim();
    if name.is_empty() || name.chars().count() > 255 {
        errs.add("name", "Informe o nome.");
    }
    let role = input.role.as_deref().unwrap_or("operator");
    if !matches!(role, "operator" | "partner") {
        errs.add("role", "operator ou partner");
    }
    if role == "partner" && input.partner_id.is_none() {
        errs.add("partnerId", "Informe o parceiro da conta.");
    }
    for msg in password_policy_errors(Some(&input.password), &email) {
        errs.add("password", msg);
    }
    errs.check()?;

    let partner_id = if role == "partner" {
        input.partner_id
    } else {
        None
    };

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    if let Some(pid) = partner_id {
        let found: bool = sqlx::query_scalar(
            "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE id = $1)",
        )
        .bind(pid)
        .fetch_one(&mut *tx)
        .await?;
        if !found {
            return Err(AppError::invalid("partnerId", "Parceiro não encontrado."));
        }
    }

    let id = create_platform_account(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        &state.passwords,
        &email,
        name,
        &input.password,
        role,
        partner_id,
        now,
    )
    .await?;

    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE id = $1");
    let row: PlatformAccountRow = sqlx::query_as(&sql).bind(id).fetch_one(&mut *tx).await?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(PlatformAccountView::from(&row))).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/platform/accounts/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/platform/accounts/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = UpdatePlatformAccountInput,
    responses((status = 200, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn update_account(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<UpdatePlatformAccountInput>,
) -> AppResult<Json<PlatformAccountView>> {
    caller.require_operator()?;
    let name = input.name.trim();
    if name.is_empty() || name.chars().count() > 255 {
        return Err(AppError::invalid("name", "Informe o nome."));
    }
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "UPDATE public.platform_account SET name = $2, updated_at = $3 WHERE id = $1 RETURNING {ACCOUNT_COLUMNS}"
    );
    let row: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(id)
        .bind(name)
        .bind(now)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "account.updated",
        "account",
        &id.to_string(),
        &json!({}),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(PlatformAccountView::from(&row)))
}

#[utoipa::path(
    post,
    path = "/v1/platform/accounts/{id}/block",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn block_account(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformAccountView>> {
    caller.require_operator()?;
    if id == caller.account_id {
        return Err(AppError::conflict(
            "self",
            "Você não pode bloquear a própria conta.",
        ));
    }
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql_lock = format!(
        "SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE id = $1 FOR UPDATE"
    );
    let acc: PlatformAccountRow = sqlx::query_as(&sql_lock)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;

    if acc.role == "operator" && acc.status == "active" {
        let others: i64 = sqlx::query_scalar(
            "SELECT COUNT(*) FROM public.platform_account WHERE role = 'operator' AND status = 'active' AND id <> $1",
        )
        .bind(id)
        .fetch_one(&mut *tx)
        .await?;
        if others == 0 {
            return Err(AppError::conflict(
                "last_operator",
                "A plataforma precisa de ao menos um operador ativo.",
            ));
        }
    }

    let sql_upd = format!(
        "UPDATE public.platform_account SET status = 'blocked', updated_at = $2 WHERE id = $1 RETURNING {ACCOUNT_COLUMNS}"
    );
    let row: PlatformAccountRow = sqlx::query_as(&sql_upd)
        .bind(id)
        .bind(now)
        .fetch_one(&mut *tx)
        .await?;
    sqlx::query(
        "UPDATE public.platform_session SET revoked_at = $2 WHERE account_id = $1 AND revoked_at IS NULL",
    )
    .bind(id)
    .bind(now)
    .execute(&mut *tx)
    .await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "account.blocked",
        "account",
        &id.to_string(),
        &json!({}),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(PlatformAccountView::from(&row)))
}

#[utoipa::path(
    post,
    path = "/v1/platform/accounts/{id}/unblock",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn unblock_account(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformAccountView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "UPDATE public.platform_account SET status = 'active', failed_login_count = 0, locked_until = NULL, updated_at = $2 WHERE id = $1 RETURNING {ACCOUNT_COLUMNS}"
    );
    let row: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(id)
        .bind(now)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "account.unblocked",
        "account",
        &id.to_string(),
        &json!({}),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(PlatformAccountView::from(&row)))
}

#[utoipa::path(
    post,
    path = "/v1/platform/accounts/{id}/reset-mfa",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn reset_account_mfa(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformAccountView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "UPDATE public.platform_account SET totp_secret = NULL, totp_enabled_at = NULL, totp_last_step = 0, updated_at = $2 WHERE id = $1 RETURNING {ACCOUNT_COLUMNS}"
    );
    let row: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(id)
        .bind(now)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;
    sqlx::query(
        "UPDATE public.platform_session SET revoked_at = $2 WHERE account_id = $1 AND revoked_at IS NULL",
    )
    .bind(id)
    .bind(now)
    .execute(&mut *tx)
    .await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "mfa.reset",
        "account",
        &id.to_string(),
        &json!({}),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(PlatformAccountView::from(&row)))
}

// ---------------------------------------------------------------------------
// Companies
// ---------------------------------------------------------------------------

#[derive(FromRow)]
struct CompanySummaryRow {
    id: String,
    trade_name: String,
    legal_name: String,
    status: String,
    email: Option<String>,
    created_at: Option<DateTime<Utc>>,
    last_access_at: Option<DateTime<Utc>>,
    blocked_at: Option<DateTime<Utc>>,
    blocked_reason: Option<String>,
    members: i64,
    owners: Option<String>,
    plan: Option<String>,
    subscription_status: Option<String>,
    trial_ends_at: Option<DateTime<Utc>>,
    partner_id: Option<Uuid>,
    partner_name: Option<String>,
    partner_since: Option<DateTime<Utc>>,
}

const COMPANY_SELECT: &str = r#"
    SELECT c.id, c.trade_name, c.legal_name, c.status, c.email, c.created_at, c.last_access_at,
           c.blocked_at, c.blocked_reason,
           (SELECT COUNT(*) FROM public.user_company uc WHERE uc.company_id = c.id AND uc.status = 'active') AS members,
           (SELECT string_agg(u.email, ', ' ORDER BY u.email) FROM public.user_company uc
            JOIN public.custom_user u ON u.id = uc.user_id
            WHERE uc.company_id = c.id AND uc.status = 'active' AND 'owner' = ANY(uc.roles)) AS owners,
           p.name AS plan, s.status AS subscription_status, s.trial_ends_at,
           pp.id AS partner_id, pp.name AS partner_name, s.partner_since
    FROM public.company c
    LEFT JOIN public.subscription s ON s.company_id = c.id
    LEFT JOIN public.plan p ON p.id = s.plan_id
    LEFT JOIN public.platform_partner pp ON pp.id = s.partner_id
"#;

impl From<CompanySummaryRow> for PlatformCompanyView {
    fn from(r: CompanySummaryRow) -> Self {
        let partner = r.partner_id.map(|id| CompanyPartnerRef {
            id,
            name: r.partner_name,
            since: r.partner_since,
        });
        Self {
            cnpj: r.id.clone(),
            id: r.id,
            trade_name: r.trade_name,
            legal_name: r.legal_name,
            status: r.status,
            email: r.email,
            created_at: r.created_at,
            last_access_at: r.last_access_at,
            blocked_at: r.blocked_at,
            blocked_reason: r.blocked_reason,
            members: r.members,
            owners: r.owners,
            plan: r.plan,
            subscription_status: r.subscription_status,
            trial_ends_at: r.trial_ends_at,
            partner,
            stores: None,
            subscription: None,
            invoices: None,
            users: None,
        }
    }
}

pub async fn load_company_detail(state: &AppState, id: &str) -> AppResult<PlatformCompanyView> {
    let sql = format!("{COMPANY_SELECT} WHERE c.id = $1");
    let row: CompanySummaryRow = sqlx::query_as(&sql)
        .bind(id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    let mut view = PlatformCompanyView::from(row);

    let stores: i64 = sqlx::query_scalar("SELECT COUNT(*) FROM public.store WHERE tenant_id = $1")
        .bind(id)
        .fetch_one(&state.db)
        .await?;
    view.stores = Some(stores);

    let mut conn = state.db.acquire().await?;
    let sub = load_subscription(&mut conn, id, false).await?;
    view.subscription = Some(sub.map(|s| s.to_view()));

    let inv_sql = format!(
        "SELECT {INVOICE_COLUMNS} FROM public.invoice i WHERE i.company_id = $1 AND i.status <> 'void' ORDER BY i.period_start DESC, i.number DESC LIMIT 12"
    );
    let inv_rows: Vec<InvoiceRow> = sqlx::query_as(&inv_sql)
        .bind(id)
        .fetch_all(&state.db)
        .await?;
    view.invoices = Some(inv_rows.iter().map(InvoiceView::from).collect());

    let members: Vec<CompanyMemberSummaryView> = sqlx::query_as(
        r#"
        SELECT u.id AS user_id, u.name, u.email, uc.status, uc.roles, u.blocked_at, u.last_login_at
        FROM public.user_company uc
        JOIN public.custom_user u ON u.id = uc.user_id
        WHERE uc.company_id = $1
        ORDER BY 'owner' <> ALL(uc.roles), u.name
        "#,
    )
    .bind(id)
    .fetch_all(&state.db)
    .await?;
    view.users = Some(members);
    Ok(view)
}

#[utoipa::path(
    get,
    path = "/v1/platform/companies",
    tag = "platform",
    params(PlatformCompaniesQuery),
    responses((status = 200, body = Vec<PlatformCompanyView>)),
    security(("platformAuth" = []))
)]
pub async fn list_companies(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformCompaniesQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;

    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);
    let status = query.status.unwrap_or_default();
    let sub_status = query.subscription.unwrap_or_default();
    let partner = query.partner_id.unwrap_or_default();

    let where_clause = r#"
        WHERE ($1 = '' OR c.trade_name ILIKE $2 OR c.legal_name ILIKE $2 OR c.id ILIKE $2 OR c.email ILIKE $2)
          AND ($3 = '' OR c.status = $3)
          AND ($4 = '' OR s.status = $4)
          AND ($5 = '' OR s.partner_id::text = $5)
    "#;

    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.company c LEFT JOIN public.subscription s ON s.company_id = c.id {where_clause}"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .bind(&sub_status)
    .bind(&partner)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<CompanySummaryRow> = sqlx::query_as(&format!(
        "{COMPANY_SELECT} {where_clause} ORDER BY c.created_at DESC NULLS LAST, c.id LIMIT $6 OFFSET $7"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .bind(&sub_status)
    .bind(&partner)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<PlatformCompanyView> = rows.into_iter().map(PlatformCompanyView::from).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/platform/companies").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/platform/companies/{id}",
    tag = "platform",
    params(("id" = String, Path)),
    responses((status = 200, body = PlatformCompanyView)),
    security(("platformAuth" = []))
)]
pub async fn get_company(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<String>,
) -> AppResult<Json<PlatformCompanyView>> {
    caller.require_operator()?;
    Ok(Json(load_company_detail(&state, &id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/companies/{id}/block",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = ReasonInput,
    responses((status = 200, body = PlatformCompanyView)),
    security(("platformAuth" = []))
)]
pub async fn block_company(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<String>,
    Json(input): Json<ReasonInput>,
) -> AppResult<Json<PlatformCompanyView>> {
    caller.require_operator()?;
    let reason = validate_reason(&input.reason)?;
    set_company_block(&state, &caller, &id, Some(&reason)).await
}

#[utoipa::path(
    post,
    path = "/v1/platform/companies/{id}/unblock",
    tag = "platform",
    params(("id" = String, Path)),
    responses((status = 200, body = PlatformCompanyView)),
    security(("platformAuth" = []))
)]
pub async fn unblock_company(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<String>,
) -> AppResult<Json<PlatformCompanyView>> {
    caller.require_operator()?;
    set_company_block(&state, &caller, &id, None).await
}

async fn set_company_block(
    state: &AppState,
    caller: &PlatformCaller,
    id: &str,
    reason: Option<&str>,
) -> AppResult<Json<PlatformCompanyView>> {
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let status: String =
        sqlx::query_scalar("SELECT status FROM public.company WHERE id = $1 FOR UPDATE")
            .bind(id)
            .fetch_optional(&mut *tx)
            .await?
            .ok_or_else(AppError::not_found)?;
    if status == "cancelled" {
        return Err(AppError::conflict(
            "company_cancelled",
            "A empresa foi cancelada.",
        ));
    }
    if let Some(r) = reason {
        sqlx::query(
            "UPDATE public.company SET status = 'suspended', blocked_at = $1, blocked_reason = $2 WHERE id = $3",
        )
        .bind(now)
        .bind(r)
        .bind(id)
        .execute(&mut *tx)
        .await?;
        sqlx::query(
            "UPDATE public.refresh_token SET revoked_at = $1 WHERE company_id = $2 AND revoked_at IS NULL",
        )
        .bind(now)
        .bind(id)
        .execute(&mut *tx)
        .await?;
        record_platform_audit(
            &mut tx,
            Some(caller.account_id),
            caller.ip.as_deref(),
            now,
            "company.blocked",
            "company",
            id,
            &json!({ "reason": r }),
        )
        .await?;
    } else {
        sqlx::query(
            "UPDATE public.company SET status = 'active', blocked_at = NULL, blocked_reason = NULL WHERE id = $1",
        )
        .bind(id)
        .execute(&mut *tx)
        .await?;
        record_platform_audit(
            &mut tx,
            Some(caller.account_id),
            caller.ip.as_deref(),
            now,
            "company.unblocked",
            "company",
            id,
            &json!({}),
        )
        .await?;
    }
    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, id).await;
    Ok(Json(load_company_detail(state, id).await?))
}

// ---------------------------------------------------------------------------
// Users
// ---------------------------------------------------------------------------

#[derive(FromRow)]
struct UserSummaryRow {
    id: Uuid,
    name: String,
    email: String,
    created_at: Option<DateTime<Utc>>,
    last_login_at: Option<DateTime<Utc>>,
    blocked_at: Option<DateTime<Utc>>,
    blocked_reason: Option<String>,
    mfa_enabled: bool,
    companies: i64,
}

const USER_SELECT: &str = r#"
    SELECT u.id, u.name, u.email, u.created_at, u.last_login_at, u.blocked_at, u.blocked_reason,
           (u.totp_enabled_at IS NOT NULL) AS mfa_enabled,
           (SELECT COUNT(*) FROM public.user_company uc WHERE uc.user_id = u.id) AS companies
    FROM public.custom_user u
"#;

impl From<UserSummaryRow> for PlatformUserView {
    fn from(r: UserSummaryRow) -> Self {
        Self {
            id: r.id,
            name: r.name,
            email: r.email,
            created_at: r.created_at,
            last_login_at: r.last_login_at,
            blocked_at: r.blocked_at,
            blocked_reason: r.blocked_reason,
            mfa_enabled: r.mfa_enabled,
            companies: r.companies,
            sessions: None,
            memberships: None,
        }
    }
}

async fn load_user_detail(state: &AppState, id: Uuid) -> AppResult<PlatformUserView> {
    let row: UserSummaryRow = sqlx::query_as(&format!("{USER_SELECT} WHERE u.id = $1"))
        .bind(id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    let mut view = PlatformUserView::from(row);

    let sessions: i64 = sqlx::query_scalar(
        "SELECT COUNT(DISTINCT family_id) FROM public.refresh_token WHERE user_id = $1 AND revoked_at IS NULL AND expires_at > now()",
    )
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    view.sessions = Some(sessions);

    let memberships: Vec<UserCompanySummaryView> = sqlx::query_as(
        r#"
        SELECT c.id AS company_id, c.trade_name, c.status AS company_status, uc.status, uc.roles
        FROM public.user_company uc
        JOIN public.company c ON c.id = uc.company_id
        WHERE uc.user_id = $1
        ORDER BY c.trade_name
        "#,
    )
    .bind(id)
    .fetch_all(&state.db)
    .await?;
    view.memberships = Some(memberships);
    Ok(view)
}

#[utoipa::path(
    get,
    path = "/v1/platform/users",
    tag = "platform",
    params(PlatformUsersQuery),
    responses((status = 200, body = Vec<PlatformUserView>)),
    security(("platformAuth" = []))
)]
pub async fn list_users(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformUsersQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);
    let blocked = query.blocked.unwrap_or(false);

    let where_clause = "WHERE ($1 = '' OR u.name ILIKE $2 OR u.email ILIKE $2) AND (NOT $3 OR u.blocked_at IS NOT NULL)";
    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.custom_user u {where_clause}"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(blocked)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<UserSummaryRow> = sqlx::query_as(&format!(
        "{USER_SELECT} {where_clause} ORDER BY u.created_at DESC NULLS LAST, u.id LIMIT $4 OFFSET $5"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(blocked)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<PlatformUserView> = rows.into_iter().map(PlatformUserView::from).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/platform/users").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/platform/users/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformUserView)),
    security(("platformAuth" = []))
)]
pub async fn get_user(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformUserView>> {
    caller.require_operator()?;
    Ok(Json(load_user_detail(&state, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/users/{id}/block",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = ReasonInput,
    responses((status = 200, body = PlatformUserView)),
    security(("platformAuth" = []))
)]
pub async fn block_user(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<ReasonInput>,
) -> AppResult<Json<PlatformUserView>> {
    caller.require_operator()?;
    let reason = validate_reason(&input.reason)?;
    mutate_user(&state, &caller, id, "user.blocked", Some(&reason)).await
}

#[utoipa::path(
    post,
    path = "/v1/platform/users/{id}/unblock",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformUserView)),
    security(("platformAuth" = []))
)]
pub async fn unblock_user(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformUserView>> {
    caller.require_operator()?;
    mutate_user(&state, &caller, id, "user.unblocked", None).await
}

#[utoipa::path(
    post,
    path = "/v1/platform/users/{id}/signout",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformUserView)),
    security(("platformAuth" = []))
)]
pub async fn signout_user(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformUserView>> {
    caller.require_operator()?;
    mutate_user(&state, &caller, id, "user.signed_out", None).await
}

async fn mutate_user(
    state: &AppState,
    caller: &PlatformCaller,
    id: Uuid,
    action: &str,
    reason: Option<&str>,
) -> AppResult<Json<PlatformUserView>> {
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let found: bool =
        sqlx::query_scalar("SELECT EXISTS(SELECT 1 FROM public.custom_user WHERE id = $1)")
            .bind(id)
            .fetch_one(&mut *tx)
            .await?;
    if !found {
        return Err(AppError::not_found());
    }
    let mut data = json!({});
    match action {
        "user.blocked" => {
            data = json!({ "reason": reason.unwrap_or_default() });
            sqlx::query(
                "UPDATE public.custom_user SET blocked_at = $1, blocked_reason = $2 WHERE id = $3",
            )
            .bind(now)
            .bind(reason)
            .bind(id)
            .execute(&mut *tx)
            .await?;
        }
        "user.unblocked" => {
            sqlx::query(
                "UPDATE public.custom_user SET blocked_at = NULL, blocked_reason = NULL WHERE id = $1",
            )
            .bind(id)
            .execute(&mut *tx)
            .await?;
        }
        _ => {}
    }
    if action != "user.unblocked" {
        sqlx::query(
            "UPDATE public.refresh_token SET revoked_at = $1 WHERE user_id = $2 AND revoked_at IS NULL",
        )
        .bind(now)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    }
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        action,
        "user",
        &id.to_string(),
        &data,
    )
    .await?;
    tx.commit().await?;
    state.access_cache.invalidate_all(&state.db).await;
    Ok(Json(load_user_detail(state, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/users/{id}/reset-mfa",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = ReasonInput,
    responses((status = 200, body = PlatformUserView)),
    security(("platformAuth" = []))
)]
pub async fn reset_user_mfa(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<ReasonInput>,
) -> AppResult<Json<PlatformUserView>> {
    caller.require_operator()?;
    let reason = validate_reason(&input.reason)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let row: Option<(String, String, bool)> = sqlx::query_as(
        "SELECT name, email, (totp_enabled_at IS NOT NULL) FROM public.custom_user WHERE id = $1 FOR UPDATE",
    )
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((name, email, mfa_on)) = row else {
        return Err(AppError::not_found());
    };
    if !mfa_on {
        return Err(AppError::conflict(
            "mfa_disabled",
            "O segundo fator deste usuário não está ativo.",
        ));
    }

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET totp_secret = NULL, totp_enabled_at = NULL, totp_last_step = 0, recovery_codes = '{}',
            updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(now)
    .execute(&mut *tx)
    .await?;
    sqlx::query(
        "UPDATE public.refresh_token SET revoked_at = $2 WHERE user_id = $1 AND revoked_at IS NULL",
    )
    .bind(id)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    Mailer::enqueue(
        &mut *tx,
        None,
        &email,
        "mfa_disabled",
        &json!({
            "name": name,
            "by": "o suporte da plataforma",
            "link": format!("{}/account/security", state.settings.web_url.trim_end_matches('/')),
        }),
    )
    .await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "user.mfa_reset",
        "user",
        &id.to_string(),
        &json!({ "reason": reason }),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(load_user_detail(&state, id).await?))
}

// ---------------------------------------------------------------------------
// Audit Log
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/platform/audit",
    tag = "platform",
    params(PlatformAuditQuery),
    responses((status = 200, body = Vec<PlatformAuditView>)),
    security(("platformAuth" = []))
)]
pub async fn list_audit(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformAuditQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.platform_audit l WHERE 1=1");
    if let Some(aid) = query.account_id {
        count_qb.push(" AND l.account_id = ");
        count_qb.push_bind(aid);
    }
    if let Some(ref tt) = query.target_type {
        if !tt.is_empty() {
            count_qb.push(" AND l.target_type = ");
            count_qb.push_bind(tt.clone());
        }
    }
    if let Some(ref tid) = query.target_id {
        if !tid.is_empty() {
            count_qb.push(" AND l.target_id = ");
            count_qb.push_bind(tid.clone());
        }
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    #[derive(FromRow)]
    struct AuditRow {
        id: Uuid,
        account_id: Option<Uuid>,
        account_name: Option<String>,
        account_email: Option<String>,
        action: String,
        target_type: Option<String>,
        target_id: Option<String>,
        data: Value,
        ip: Option<String>,
        created_at: DateTime<Utc>,
    }

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT l.id, l.account_id, a.name AS account_name, a.email AS account_email,
               l.action, l.target_type, l.target_id, l.data, l.ip, l.created_at
        FROM public.platform_audit l
        LEFT JOIN public.platform_account a ON a.id = l.account_id
        WHERE 1=1"#,
    );
    if let Some(aid) = query.account_id {
        qb.push(" AND l.account_id = ");
        qb.push_bind(aid);
    }
    if let Some(ref tt) = query.target_type {
        if !tt.is_empty() {
            qb.push(" AND l.target_type = ");
            qb.push_bind(tt.clone());
        }
    }
    if let Some(ref tid) = query.target_id {
        if !tid.is_empty() {
            qb.push(" AND l.target_id = ");
            qb.push_bind(tid.clone());
        }
    }
    qb.push(" ORDER BY l.created_at DESC, l.id DESC LIMIT ");
    qb.push_bind(size);
    qb.push(" OFFSET ");
    qb.push_bind(page * size);

    let rows: Vec<AuditRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<PlatformAuditView> = rows
        .into_iter()
        .map(|r| PlatformAuditView {
            id: r.id,
            account_id: r.account_id,
            account_name: r.account_name,
            account_email: r.account_email,
            action: r.action,
            target_type: r.target_type,
            target_id: r.target_id,
            data: r.data,
            ip: r.ip,
            created_at: r.created_at,
        })
        .collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/platform/audit").into_response())
}
