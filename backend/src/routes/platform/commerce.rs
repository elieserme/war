use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Datelike, NaiveDate, TimeZone, Utc};
use rand::Rng;
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, PgPool};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::PlatformCaller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_cnpj, is_valid_cpf, new_id, now_utc, only_digits, sao_paulo},
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::{
    billing::{
        mercadopago::{MercadoPagoClient, billing_unavailable},
        service::{
            INVOICE_COLUMNS, InvoiceRow, InvoiceView, PLAN_COLUMNS, PlanRow, PlanView,
            SubscriptionView, load_invoice, load_plan, load_refunds, load_subscription, mark_paid,
            normalize_referral, record_refund, reprice_open_invoices, settle_subscription,
            void_open_invoices,
        },
    },
    finance::service::scale2,
    reports::csv_line,
};

use super::admin::{PlatformCompanyView, load_company_detail};
use super::session::{ACCOUNT_COLUMNS, PlatformAccountRow, PlatformAccountView, normalize_email};

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        // Plans
        .route("/v1/platform/plans", get(list_plans).post(create_plan))
        .route("/v1/platform/plans/{id}", put(update_plan))
        // Company subscriptions & credits
        .route(
            "/v1/platform/companies/{id}/subscription/plan",
            post(set_company_plan),
        )
        .route(
            "/v1/platform/companies/{id}/subscription/trial",
            post(extend_company_trial),
        )
        .route(
            "/v1/platform/companies/{id}/subscription/discount",
            put(set_company_discount),
        )
        .route("/v1/platform/companies/{id}/credits", post(grant_credit))
        .route(
            "/v1/platform/companies/{id}/partner",
            put(set_company_partner),
        )
        // Invoices
        .route("/v1/platform/invoices", get(list_platform_invoices))
        .route("/v1/platform/invoices/{id}", get(get_platform_invoice))
        .route(
            "/v1/platform/invoices/{id}/refund",
            post(refund_platform_invoice),
        )
        .route(
            "/v1/platform/invoices/{id}/mark-paid",
            post(mark_paid_platform_invoice),
        )
        .route(
            "/v1/platform/invoices/{id}/due-date",
            post(change_invoice_due_date),
        )
        // Partners (operator)
        .route(
            "/v1/platform/partners",
            get(list_partners).post(create_partner),
        )
        .route(
            "/v1/platform/partners/{id}",
            get(get_partner).put(update_partner),
        )
        .route(
            "/v1/platform/partners/{id}/companies",
            get(operator_partner_companies),
        )
        .route(
            "/v1/platform/partners/{id}/commissions",
            get(operator_partner_commissions),
        )
        .route(
            "/v1/platform/partners/{id}/payouts",
            get(operator_partner_payouts).post(create_partner_payout),
        )
        // Partner Portal
        .route("/v1/platform/partner", get(partner_me))
        .route("/v1/platform/partner/companies", get(my_partner_companies))
        .route(
            "/v1/platform/partner/commissions",
            get(my_partner_commissions),
        )
        .route("/v1/platform/partner/payouts", get(my_partner_payouts))
        // Dashboard & Platform Reports
        .route("/v1/platform/dashboard", get(platform_dashboard))
        .route("/v1/platform/reports/{name}", get(platform_report))
}

// ---------------------------------------------------------------------------
// Plans
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformPlanInput {
    pub code: String,
    pub name: String,
    pub description: Option<String>,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub price: Decimal,
    pub max_users: Option<i32>,
    pub max_stores: Option<i32>,
    pub max_fiscal_documents: Option<i32>,
    #[serde(default = "default_true")]
    pub active: bool,
    #[serde(default = "default_true")]
    pub public: bool,
    #[serde(default)]
    pub is_default: bool,
    #[serde(default)]
    pub sort_order: i32,
}

fn default_true() -> bool {
    true
}

fn validate_plan_input(r: &mut PlatformPlanInput) -> AppResult<()> {
    let mut errs = ValidationErrors::default();
    r.code = r.code.trim().to_string();
    r.name = r.name.trim().to_string();
    if r.code.is_empty()
        || r.code.len() > 50
        || !r
            .code
            .bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-' || b == b'_')
    {
        errs.add("code", "só letras minúsculas, números, - e _");
    }
    if r.name.is_empty() || r.name.chars().count() > 100 {
        errs.add("name", "Informe o nome do plano (até 100 caracteres).");
    }
    if let Some(ref d) = r.description {
        if d.chars().count() > 500 {
            errs.add("description", "A descrição pode ter no máximo 500 caracteres.");
        }
    }
    if r.price < Decimal::ZERO || r.price != r.price.round_dp(2) {
        errs.add("price", "Informe um preço >= 0 com no máximo 2 casas decimais.");
    }
    if r.max_users.is_some_and(|v| v < 1) {
        errs.add("maxUsers", "deve ser maior que ou igual à 1, ou nulo (sem limite)");
    }
    if r.max_stores.is_some_and(|v| v < 1) {
        errs.add("maxStores", "deve ser maior que ou igual à 1, ou nulo (sem limite)");
    }
    if r.max_fiscal_documents.is_some_and(|v| v < 1) {
        errs.add(
            "maxFiscalDocuments",
            "deve ser maior que ou igual à 1, ou nulo (sem limite)",
        );
    }
    if r.is_default && !(r.active && r.public) {
        errs.add("isDefault", "o plano padrão é ativo e público");
    }
    errs.check()
}

#[utoipa::path(
    get,
    path = "/v1/platform/plans",
    tag = "platform",
    responses((status = 200, body = Vec<PlanView>)),
    security(("platformAuth" = []))
)]
pub async fn list_plans(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<Vec<PlanView>>> {
    caller.require_operator()?;
    #[derive(FromRow)]
    struct PlanWithCount {
        #[sqlx(flatten)]
        plan: PlanRow,
        companies: i64,
    }
    let sql = format!(
        "SELECT {PLAN_COLUMNS}, (SELECT COUNT(*) FROM public.subscription s WHERE s.plan_id = p.id AND s.status <> 'canceled') AS companies FROM public.plan p ORDER BY p.active DESC, p.sort_order, p.price"
    );
    let rows: Vec<PlanWithCount> = sqlx::query_as(&sql).fetch_all(&state.db).await?;
    let views = rows
        .into_iter()
        .map(|r| {
            let mut v = PlanView::from(&r.plan);
            v.companies = Some(r.companies);
            v
        })
        .collect();
    Ok(Json(views))
}

#[utoipa::path(
    post,
    path = "/v1/platform/plans",
    tag = "platform",
    request_body = PlatformPlanInput,
    responses((status = 201, body = PlanView)),
    security(("platformAuth" = []))
)]
pub async fn create_plan(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Json(mut input): Json<PlatformPlanInput>,
) -> AppResult<Response> {
    caller.require_operator()?;
    validate_plan_input(&mut input)?;
    let now = now_utc();
    let id = new_id();
    let mut tx = state.db.begin().await?;

    let taken: bool =
        sqlx::query_scalar("SELECT EXISTS(SELECT 1 FROM public.plan WHERE code = $1)")
            .bind(&input.code)
            .fetch_one(&mut *tx)
            .await?;
    if taken {
        return Err(AppError::conflict(
            "duplicate",
            "Já existe um plano com este código.",
        ));
    }
    if input.is_default {
        sqlx::query("UPDATE public.plan SET is_default = false, updated_at = $1 WHERE is_default")
            .bind(now)
            .execute(&mut *tx)
            .await?;
    }
    sqlx::query(
        r#"
        INSERT INTO public.plan (
            id, code, name, description, price, max_users, max_stores, active, public,
            is_default, sort_order, created_at, max_fiscal_documents
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
        "#,
    )
    .bind(id)
    .bind(&input.code)
    .bind(&input.name)
    .bind(&input.description)
    .bind(scale2(input.price))
    .bind(input.max_users)
    .bind(input.max_stores)
    .bind(input.active)
    .bind(input.public)
    .bind(input.is_default)
    .bind(input.sort_order)
    .bind(now)
    .bind(input.max_fiscal_documents)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "plan.created",
        "plan",
        &id.to_string(),
        &json!({ "code": &input.code }),
    )
    .await?;
    let plan = load_plan(&mut tx, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(PlanView::from(&plan))).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/platform/plans/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/platform/plans/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = PlatformPlanInput,
    responses((status = 200, body = PlanView)),
    security(("platformAuth" = []))
)]
pub async fn update_plan(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(mut input): Json<PlatformPlanInput>,
) -> AppResult<Json<PlanView>> {
    caller.require_operator()?;
    validate_plan_input(&mut input)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let was_default: Option<bool> =
        sqlx::query_scalar("SELECT is_default FROM public.plan WHERE id = $1 FOR UPDATE")
            .bind(id)
            .fetch_optional(&mut *tx)
            .await?;
    let Some(was_default) = was_default else {
        return Err(AppError::not_found());
    };
    let taken: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.plan WHERE code = $1 AND id <> $2)",
    )
    .bind(&input.code)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if taken {
        return Err(AppError::conflict(
            "duplicate",
            "Já existe um plano com este código.",
        ));
    }
    if was_default && !input.is_default {
        return Err(AppError::invalid(
            "isDefault",
            "marque outro plano como padrão antes",
        ));
    }
    if input.is_default {
        sqlx::query(
            "UPDATE public.plan SET is_default = false, updated_at = $1 WHERE is_default AND id <> $2",
        )
        .bind(now)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    }

    sqlx::query(
        r#"
        UPDATE public.plan
        SET code = $2, name = $3, description = $4, price = $5, max_users = $6, max_stores = $7,
            active = $8, public = $9, is_default = $10, sort_order = $11, updated_at = $12,
            max_fiscal_documents = $13
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(&input.code)
    .bind(&input.name)
    .bind(&input.description)
    .bind(scale2(input.price))
    .bind(input.max_users)
    .bind(input.max_stores)
    .bind(input.active)
    .bind(input.public)
    .bind(input.is_default)
    .bind(input.sort_order)
    .bind(now)
    .bind(input.max_fiscal_documents)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "plan.updated",
        "plan",
        &id.to_string(),
        &json!({ "code": &input.code, "price": format!("{:.2}", scale2(input.price)) }),
    )
    .await?;
    let plan = load_plan(&mut tx, id)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;
    Ok(Json(PlanView::from(&plan)))
}

// ---------------------------------------------------------------------------
// Company Subscriptions & Credits
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SetCompanyPlanInput {
    pub plan_id: Uuid,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ExtendTrialInput {
    pub trial_ends_at: DateTime<Utc>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SetDiscountInput {
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub discount_percent: Option<Decimal>,
    pub discount_until: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct GrantCreditInput {
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub amount: Decimal,
    pub reason: String,
}

#[utoipa::path(
    post,
    path = "/v1/platform/companies/{id}/subscription/plan",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = SetCompanyPlanInput,
    responses((status = 200, body = SubscriptionView)),
    security(("platformAuth" = []))
)]
pub async fn set_company_plan(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(company_id): Path<String>,
    Json(input): Json<SetCompanyPlanInput>,
) -> AppResult<Json<SubscriptionView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sub = load_subscription(&mut tx, &company_id, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    let target_code: Option<String> =
        sqlx::query_scalar("SELECT code FROM public.plan WHERE id = $1 AND active")
            .bind(input.plan_id)
            .fetch_optional(&mut *tx)
            .await?;
    let Some(target_code) = target_code else {
        return Err(AppError::invalid_reference("planId"));
    };
    sqlx::query(
        "UPDATE public.subscription SET plan_id = $1, next_plan_id = NULL, updated_at = $2 WHERE company_id = $3",
    )
    .bind(input.plan_id)
    .bind(now)
    .bind(&company_id)
    .execute(&mut *tx)
    .await?;

    let mut reloaded = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    reprice_open_invoices(&mut tx, &reloaded, now, &state.settings.web_url).await?;
    settle_subscription(&mut tx, &mut reloaded, state.settings.billing_grace_days, now).await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "subscription.plan_changed",
        "company",
        &company_id,
        &json!({ "from": sub.plan.code, "to": target_code }),
    )
    .await?;
    let final_sub = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, &company_id).await;
    Ok(Json(final_sub.to_view()))
}

#[utoipa::path(
    post,
    path = "/v1/platform/companies/{id}/subscription/trial",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = ExtendTrialInput,
    responses((status = 200, body = SubscriptionView)),
    security(("platformAuth" = []))
)]
pub async fn extend_company_trial(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(company_id): Path<String>,
    Json(input): Json<ExtendTrialInput>,
) -> AppResult<Json<SubscriptionView>> {
    caller.require_operator()?;
    let now = now_utc();
    if input.trial_ends_at <= now {
        return Err(AppError::invalid("trialEndsAt", "deve ser uma data futura"));
    }
    let mut tx = state.db.begin().await?;
    let sub = load_subscription(&mut tx, &company_id, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    if sub.period_end.is_some() {
        return Err(AppError::conflict(
            "already_paid",
            "Esta empresa já saiu do período de teste.",
        ));
    }
    sqlx::query(
        "UPDATE public.subscription SET trial_ends_at = $1, status = 'trialing', updated_at = $2 WHERE company_id = $3",
    )
    .bind(input.trial_ends_at)
    .bind(now)
    .bind(&company_id)
    .execute(&mut *tx)
    .await?;
    void_open_invoices(&mut tx, &company_id, now).await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "subscription.trial_extended",
        "company",
        &company_id,
        &json!({ "trialEndsAt": input.trial_ends_at }),
    )
    .await?;
    let final_sub = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, &company_id).await;
    Ok(Json(final_sub.to_view()))
}

#[utoipa::path(
    put,
    path = "/v1/platform/companies/{id}/subscription/discount",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = SetDiscountInput,
    responses((status = 200, body = SubscriptionView)),
    security(("platformAuth" = []))
)]
pub async fn set_company_discount(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(company_id): Path<String>,
    Json(input): Json<SetDiscountInput>,
) -> AppResult<Json<SubscriptionView>> {
    caller.require_operator()?;
    if let Some(pct) = input.discount_percent {
        if pct <= Decimal::ZERO || pct > Decimal::from(100) || pct != pct.round_dp(2) {
            return Err(AppError::invalid(
                "discountPercent",
                "Informe de 0,01 a 100 (máximo 2 casas decimais).",
            ));
        }
    }
    let until = if input.discount_percent.is_some() {
        input.discount_until
    } else {
        None
    };
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let _sub = load_subscription(&mut tx, &company_id, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    sqlx::query(
        "UPDATE public.subscription SET discount_percent = $1, discount_until = $2, updated_at = $3 WHERE company_id = $4",
    )
    .bind(input.discount_percent.map(scale2))
    .bind(until)
    .bind(now)
    .bind(&company_id)
    .execute(&mut *tx)
    .await?;

    let mut reloaded = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    reprice_open_invoices(&mut tx, &reloaded, now, &state.settings.web_url).await?;
    settle_subscription(&mut tx, &mut reloaded, state.settings.billing_grace_days, now).await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "subscription.discount_changed",
        "company",
        &company_id,
        &json!({ "discountPercent": input.discount_percent.map(|v| format!("{:.2}", scale2(v))), "discountUntil": until }),
    )
    .await?;
    let final_sub = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, &company_id).await;
    Ok(Json(final_sub.to_view()))
}

#[utoipa::path(
    post,
    path = "/v1/platform/companies/{id}/credits",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = GrantCreditInput,
    responses((status = 200, body = SubscriptionView)),
    security(("platformAuth" = []))
)]
pub async fn grant_credit(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(company_id): Path<String>,
    Json(input): Json<GrantCreditInput>,
) -> AppResult<Json<SubscriptionView>> {
    caller.require_operator()?;
    let mut errs = ValidationErrors::default();
    if input.amount <= Decimal::ZERO || input.amount != input.amount.round_dp(2) {
        errs.add("amount", "Informe um valor maior que 0 (máximo 2 casas).");
    }
    let reason = input.reason.trim();
    if reason.is_empty() || reason.chars().count() > 500 {
        errs.add("reason", "Informe o motivo (até 500 caracteres).");
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let _sub = load_subscription(&mut tx, &company_id, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    sqlx::query(
        r#"
        INSERT INTO public.company_credit (id, company_id, amount, reason, account_id, created_at)
        VALUES ($1, $2, $3, $4, $5, $6)
        "#,
    )
    .bind(new_id())
    .bind(&company_id)
    .bind(scale2(input.amount))
    .bind(reason)
    .bind(caller.account_id)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    let mut reloaded = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    reprice_open_invoices(&mut tx, &reloaded, now, &state.settings.web_url).await?;
    settle_subscription(&mut tx, &mut reloaded, state.settings.billing_grace_days, now).await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "credit.granted",
        "company",
        &company_id,
        &json!({ "amount": format!("{:.2}", scale2(input.amount)), "reason": reason }),
    )
    .await?;
    let final_sub = load_subscription(&mut tx, &company_id, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;
    state.access_cache.invalidate_tenant(&state.db, &company_id).await;
    Ok(Json(final_sub.to_view()))
}

// ---------------------------------------------------------------------------
// Platform Invoices
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformInvoicesQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub status: Option<String>,
    pub company_id: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RefundInvoiceInput {
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub amount: Option<Decimal>,
    pub reason: String,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MarkPaidInput {
    pub note: String,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ChangeDueDateInput {
    pub due_at: DateTime<Utc>,
}

async fn load_invoice_with_refunds(pool: &PgPool, id: Uuid) -> AppResult<InvoiceView> {
    let mut conn = pool.acquire().await?;
    let inv = load_invoice(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    let refunds = load_refunds(&mut conn, id).await?;
    let mut view = InvoiceView::from(&inv);
    view.refunds = Some(refunds);
    Ok(view)
}

#[utoipa::path(
    get,
    path = "/v1/platform/invoices",
    tag = "platform",
    params(PlatformInvoicesQuery),
    responses((status = 200, body = Vec<InvoiceView>)),
    security(("platformAuth" = []))
)]
pub async fn list_platform_invoices(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformInvoicesQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);
    let status = query.status.unwrap_or_default();
    let company = query.company_id.unwrap_or_default();

    let where_clause = r#"
        WHERE ($1 = '' OR i.company_name ILIKE $2 OR i.company_id = UPPER($1) OR i.number::text = $1)
          AND ($3 = '' OR i.status = $3 OR ($3 = 'overdue' AND i.status = 'open' AND i.due_at < now()))
          AND ($4 = '' OR i.company_id = $4)
    "#;
    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.invoice i {where_clause}"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .bind(&company)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<InvoiceRow> = sqlx::query_as(&format!(
        "SELECT {INVOICE_COLUMNS} FROM public.invoice i {where_clause} ORDER BY i.created_at DESC, i.number DESC LIMIT $5 OFFSET $6"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .bind(&company)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<InvoiceView> = rows.iter().map(InvoiceView::from).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/platform/invoices").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/platform/invoices/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = InvoiceView)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_invoice(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InvoiceView>> {
    caller.require_operator()?;
    Ok(Json(load_invoice_with_refunds(&state.db, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/invoices/{id}/refund",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = RefundInvoiceInput,
    responses((status = 200, body = InvoiceView)),
    security(("platformAuth" = []))
)]
pub async fn refund_platform_invoice(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<RefundInvoiceInput>,
) -> AppResult<Json<InvoiceView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut conn = state.db.acquire().await?;
    let initial = load_invoice(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    let mut tx = state.db.begin().await?;
    let _sub = load_subscription(&mut tx, &initial.company_id, true).await?;
    let mut inv = load_invoice(&mut tx, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;

    let rest = inv.refundable();
    if inv.status != "paid" || rest <= Decimal::ZERO {
        return Err(AppError::conflict(
            "invoice_not_paid",
            format!("A fatura {} não tem valor pago a reembolsar.", inv.number),
        ));
    }
    let amount = input.amount.unwrap_or(rest);
    let mut errs = ValidationErrors::default();
    if amount <= Decimal::ZERO || amount != amount.round_dp(2) || amount > rest {
        errs.add(
            "amount",
            format!("Informe um valor entre 0,01 e {:.2}.", rest),
        );
    }
    let reason = input.reason.trim();
    if reason.is_empty() || reason.chars().count() > 500 {
        errs.add("reason", "Informe o motivo (até 500 caracteres).");
    }
    errs.check()?;

    let mut mp_refund_id: Option<String> = None;
    if let (Some(pid), Some(method)) = (inv.mp_payment_id.as_deref(), inv.payment_method.as_deref()) {
        if method != "manual" && method != "credit" {
            let mp = MercadoPagoClient::from_settings(&state.settings)
                .ok_or_else(billing_unavailable)?;
            let part = if amount == inv.paid() {
                None
            } else {
                Some(amount)
            };
            let key = format!("refund-{}-{:.2}-{:.2}", inv.id, inv.refunded, amount);
            let r = mp.refund_payment(pid, part, &key).await?;
            mp_refund_id = Some(r.id_string());
        }
    }

    record_refund(
        &mut tx,
        &mut inv,
        amount,
        reason,
        mp_refund_id.as_deref(),
        Some(caller.account_id),
        now,
    )
    .await?;
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "invoice.refunded",
        "invoice",
        &id.to_string(),
        &json!({
            "number": inv.number,
            "company": inv.company_id,
            "amount": format!("{:.2}", scale2(amount)),
            "reason": reason
        }),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(load_invoice_with_refunds(&state.db, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/invoices/{id}/mark-paid",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = MarkPaidInput,
    responses((status = 200, body = InvoiceView)),
    security(("platformAuth" = []))
)]
pub async fn mark_paid_platform_invoice(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<MarkPaidInput>,
) -> AppResult<Json<InvoiceView>> {
    caller.require_operator()?;
    let note = input.note.trim();
    if note.is_empty() || note.chars().count() > 500 {
        return Err(AppError::invalid("note", "Informe a observação (até 500 caracteres)."));
    }
    let now = now_utc();
    let mut conn = state.db.acquire().await?;
    let initial = load_invoice(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    let mut tx = state.db.begin().await?;
    let mut sub = load_subscription(&mut tx, &initial.company_id, true).await?;
    let mut inv = load_invoice(&mut tx, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    if inv.status != "open" {
        return Err(AppError::conflict(
            "invoice_not_open",
            format!("A fatura {} não está em aberto.", inv.number),
        ));
    }
    let total = inv.total;
    mark_paid(
        &mut tx,
        &mut inv,
        "manual",
        total,
        None,
        Some(note),
        now,
        &state.settings.web_url,
    )
    .await?;
    if let Some(ref mut s) = sub {
        settle_subscription(&mut tx, s, state.settings.billing_grace_days, now).await?;
    }
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "invoice.marked_paid",
        "invoice",
        &id.to_string(),
        &json!({ "number": inv.number, "company": inv.company_id, "note": note, "total": format!("{:.2}", scale2(total)) }),
    )
    .await?;
    tx.commit().await?;
    state
        .access_cache
        .invalidate_tenant(&state.db, &initial.company_id)
        .await;
    Ok(Json(load_invoice_with_refunds(&state.db, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/invoices/{id}/due-date",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = ChangeDueDateInput,
    responses((status = 200, body = InvoiceView)),
    security(("platformAuth" = []))
)]
pub async fn change_invoice_due_date(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<ChangeDueDateInput>,
) -> AppResult<Json<InvoiceView>> {
    caller.require_operator()?;
    let now = now_utc();
    if input.due_at <= now {
        return Err(AppError::invalid("dueAt", "deve ser uma data futura"));
    }
    let mut conn = state.db.acquire().await?;
    let initial = load_invoice(&mut conn, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    let mut tx = state.db.begin().await?;
    let mut sub = load_subscription(&mut tx, &initial.company_id, true).await?;
    let inv = load_invoice(&mut tx, id, None)
        .await?
        .ok_or_else(AppError::not_found)?;
    if inv.status != "open" {
        return Err(AppError::conflict(
            "invoice_not_open",
            format!("A fatura {} não está em aberto.", inv.number),
        ));
    }
    sqlx::query(
        r#"
        UPDATE public.invoice
        SET due_at = $2, due_soon_sent_at = NULL, overdue_sent_at = NULL, read_only_sent_at = NULL, updated_at = $3
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(input.due_at)
    .bind(now)
    .execute(&mut *tx)
    .await?;
    if let Some(ref mut s) = sub {
        settle_subscription(&mut tx, s, state.settings.billing_grace_days, now).await?;
    }
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "invoice.due_changed",
        "invoice",
        &id.to_string(),
        &json!({ "number": inv.number, "company": inv.company_id, "from": inv.due_at, "to": input.due_at }),
    )
    .await?;
    tx.commit().await?;
    state
        .access_cache
        .invalidate_tenant(&state.db, &initial.company_id)
        .await;
    Ok(Json(load_invoice_with_refunds(&state.db, id).await?))
}

// ---------------------------------------------------------------------------
// Partners & Partner Portal
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, FromRow)]
struct PartnerRow {
    id: Uuid,
    kind: String,
    name: String,
    document: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    referral_code: String,
    commission_percent: Decimal,
    commission_months: Option<i32>,
    pix_key: Option<String>,
    status: String,
    notes: Option<String>,
    created_at: DateTime<Utc>,
    companies: i64,
    balance: Decimal,
    earned: Decimal,
}

const PARTNER_SELECT: &str = r#"
    SELECT p.id, p.kind, p.name, p.document, p.email, p.phone, p.referral_code,
           p.commission_percent, p.commission_months, p.pix_key, p.status, p.notes, p.created_at,
           (SELECT COUNT(*) FROM public.subscription s WHERE s.partner_id = p.id) AS companies,
           COALESCE((SELECT SUM(amount) FROM public.partner_commission c WHERE c.partner_id = p.id AND c.payout_id IS NULL), 0) AS balance,
           COALESCE((SELECT SUM(amount) FROM public.partner_commission c WHERE c.partner_id = p.id), 0) AS earned
    FROM public.platform_partner p
"#;

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformPartnerView {
    pub id: Uuid,
    pub kind: String,
    pub name: String,
    pub document: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub referral_code: String,
    pub commission_percent: String,
    pub commission_months: Option<i32>,
    pub pix_key: Option<String>,
    pub status: String,
    pub notes: Option<String>,
    pub created_at: DateTime<Utc>,
    pub companies: i64,
    pub balance: String,
    pub earned: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub accounts: Option<Vec<PlatformAccountView>>,
}

impl From<PartnerRow> for PlatformPartnerView {
    fn from(p: PartnerRow) -> Self {
        Self {
            id: p.id,
            kind: p.kind,
            name: p.name,
            document: p.document,
            email: p.email,
            phone: p.phone,
            referral_code: p.referral_code,
            commission_percent: format!("{:.2}", scale2(p.commission_percent)),
            commission_months: p.commission_months,
            pix_key: p.pix_key,
            status: p.status,
            notes: p.notes,
            created_at: p.created_at,
            companies: p.companies,
            balance: format!("{:.2}", scale2(p.balance)),
            earned: format!("{:.2}", scale2(p.earned)),
            accounts: None,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformPartnerInput {
    pub kind: Option<String>,
    pub name: String,
    pub document: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub referral_code: Option<String>,
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub commission_percent: Option<Decimal>,
    pub commission_months: Option<i32>,
    pub pix_key: Option<String>,
    pub status: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PlatformPartnersQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub status: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SetCompanyPartnerInput {
    pub partner_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CreatePayoutInput {
    pub paid_at: NaiveDate,
    pub method: String,
    pub reference: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerCommissionView {
    pub id: Uuid,
    pub company_id: String,
    pub company_name: String,
    pub invoice_id: Uuid,
    pub base: String,
    pub percent: String,
    pub amount: String,
    pub payout_id: Option<Uuid>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerPayoutView {
    pub id: Uuid,
    pub amount: String,
    pub paid_at: NaiveDate,
    pub method: String,
    pub reference: Option<String>,
    pub by: Option<String>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PartnerCompanyItemView {
    pub company_id: String,
    pub trade_name: String,
    pub plan: Option<String>,
    pub status: String,
    pub partner_since: Option<DateTime<Utc>>,
}

struct CleanPartner {
    kind: String,
    name: String,
    document: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    referral_code: Option<String>,
    commission_percent: Decimal,
    commission_months: Option<i32>,
    pix_key: Option<String>,
    status: String,
    notes: Option<String>,
}

fn validate_partner_input(input: PlatformPartnerInput) -> AppResult<CleanPartner> {
    let mut errs = ValidationErrors::default();
    let kind = input.kind.unwrap_or_else(|| "other".to_string());
    let status = input.status.unwrap_or_else(|| "active".to_string());
    if !matches!(kind.as_str(), "consultant" | "accountant" | "other") {
        errs.add("kind", "Use consultant, accountant ou other.");
    }
    if !matches!(status.as_str(), "active" | "inactive") {
        errs.add("status", "Use active ou inactive.");
    }
    let name = input.name.trim().to_string();
    if name.is_empty() || name.chars().count() > 255 {
        errs.add("name", "Informe o nome do parceiro.");
    }
    let document = input
        .document
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(|s| {
            s.chars()
                .filter(|c| c.is_ascii_alphanumeric())
                .map(|c| c.to_ascii_uppercase())
                .collect::<String>()
        });
    if let Some(ref d) = document {
        let valid = (d.len() == 11 && is_valid_cpf(d)) || (d.len() == 14 && is_valid_cnpj(d));
        if !valid {
            errs.add("document", "CPF ou CNPJ inválido.");
        }
    }
    let email = input
        .email
        .as_deref()
        .map(normalize_email)
        .filter(|s| !s.is_empty());
    if let Some(ref em) = email {
        if !em.contains('@') || em.chars().count() > 255 {
            errs.add("email", "E-mail inválido.");
        }
    }
    let phone = input.phone.as_deref().and_then(only_digits);
    if let Some(ref ph) = phone {
        if !(10..=13).contains(&ph.len()) {
            errs.add("phone", "Telefone com DDD.");
        }
    }
    let referral_code = input
        .referral_code
        .as_deref()
        .map(normalize_referral)
        .filter(|s| !s.is_empty());
    if let Some(ref rc) = referral_code {
        let ok = (3..=30).contains(&rc.len())
            && rc
                .bytes()
                .all(|b| b.is_ascii_uppercase() || b.is_ascii_digit() || b == b'-');
        if !ok {
            errs.add("referralCode", "De 3 a 30 letras, números ou hífens.");
        }
    }
    let pct = input.commission_percent.unwrap_or(Decimal::ZERO);
    if pct < Decimal::ZERO || pct > Decimal::from(100) || pct != pct.round_dp(2) {
        errs.add("commissionPercent", "De 0 a 100 (máximo 2 casas decimais).");
    }
    if let Some(m) = input.commission_months {
        if !(1..=120).contains(&m) {
            errs.add("commissionMonths", "De 1 a 120 meses, ou vazio (sempre).");
        }
    }
    errs.check()?;
    Ok(CleanPartner {
        kind,
        name,
        document,
        email,
        phone,
        referral_code,
        commission_percent: scale2(pct),
        commission_months: input.commission_months,
        pix_key: input.pix_key.as_deref().map(str::trim).filter(|s| !s.is_empty()).map(ToOwned::to_owned),
        status,
        notes: input.notes.as_deref().map(str::trim).filter(|s| !s.is_empty()).map(ToOwned::to_owned),
    })
}

async fn generate_referral_code(
    tx: &mut sqlx::Transaction<'_, sqlx::Postgres>,
    name: &str,
) -> AppResult<String> {
    let first_word = name.split_whitespace().next().unwrap_or("PARCEIRO");
    let word: String = first_word
        .chars()
        .filter(|c| c.is_ascii_alphanumeric())
        .map(|c| c.to_ascii_uppercase())
        .take(12)
        .collect();
    let prefix = if word.is_empty() {
        "PARCEIRO".to_string()
    } else {
        word
    };
    for _ in 0..20 {
        let n: u32 = rand::thread_rng().gen_range(0..10_000);
        let code = format!("{prefix}-{n:04}");
        let taken: bool = sqlx::query_scalar(
            "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE referral_code = $1)",
        )
        .bind(&code)
        .fetch_one(&mut **tx)
        .await?;
        if !taken {
            return Ok(code);
        }
    }
    Err(AppError::conflict(
        "referral_code_taken",
        "Não foi possível gerar um código livre: informe um.",
    ))
}

#[utoipa::path(
    get,
    path = "/v1/platform/partners",
    tag = "platform",
    params(PlatformPartnersQuery),
    responses((status = 200, body = Vec<PlatformPartnerView>)),
    security(("platformAuth" = []))
)]
pub async fn list_partners(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformPartnersQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let q_clean = query.q.as_deref().map(str::trim).unwrap_or("").to_string();
    let pat = search_pattern(&q_clean);
    let status = query.status.unwrap_or_default();

    let where_clause = "WHERE ($1 = '' OR p.name ILIKE $2 OR p.referral_code ILIKE $2 OR p.email ILIKE $2 OR p.document ILIKE $2) AND ($3 = '' OR p.status = $3)";
    let total: i64 = sqlx::query_scalar(&format!(
        "SELECT COUNT(*) FROM public.platform_partner p {where_clause}"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<PartnerRow> = sqlx::query_as(&format!(
        "{PARTNER_SELECT} {where_clause} ORDER BY p.name, p.id LIMIT $4 OFFSET $5"
    ))
    .bind(&q_clean)
    .bind(&pat)
    .bind(&status)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let items: Vec<PlatformPartnerView> = rows.into_iter().map(PlatformPartnerView::from).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/platform/partners").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/platform/partners/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformPartnerView)),
    security(("platformAuth" = []))
)]
pub async fn get_partner(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformPartnerView>> {
    caller.require_operator()?;
    let row: PartnerRow = sqlx::query_as(&format!("{PARTNER_SELECT} WHERE p.id = $1"))
        .bind(id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    let mut view = PlatformPartnerView::from(row);
    let accs: Vec<PlatformAccountRow> = sqlx::query_as(&format!(
        "SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE partner_id = $1 ORDER BY name"
    ))
    .bind(id)
    .fetch_all(&state.db)
    .await?;
    view.accounts = Some(accs.iter().map(PlatformAccountView::from).collect());
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/platform/partners",
    tag = "platform",
    request_body = PlatformPartnerInput,
    responses((status = 201, body = PlatformPartnerView)),
    security(("platformAuth" = []))
)]
pub async fn create_partner(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Json(input): Json<PlatformPartnerInput>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let clean = validate_partner_input(input)?;
    let now = now_utc();
    let id = new_id();
    let mut tx = state.db.begin().await?;

    let code = match clean.referral_code {
        Some(c) => {
            let taken: bool = sqlx::query_scalar(
                "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE referral_code = $1)",
            )
            .bind(&c)
            .fetch_one(&mut *tx)
            .await?;
            if taken {
                return Err(AppError::conflict(
                    "referral_code_taken",
                    "Código de indicação já usado por outro parceiro.",
                ));
            }
            c
        }
        None => generate_referral_code(&mut tx, &clean.name).await?,
    };

    sqlx::query(
        r#"
        INSERT INTO public.platform_partner (
            id, kind, name, document, email, phone, referral_code,
            commission_percent, commission_months, pix_key, status, notes, created_at, created_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
        "#,
    )
    .bind(id)
    .bind(&clean.kind)
    .bind(&clean.name)
    .bind(&clean.document)
    .bind(&clean.email)
    .bind(&clean.phone)
    .bind(&code)
    .bind(clean.commission_percent)
    .bind(clean.commission_months)
    .bind(&clean.pix_key)
    .bind(&clean.status)
    .bind(&clean.notes)
    .bind(now)
    .bind(caller.account_id)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "partner.created",
        "partner",
        &id.to_string(),
        &json!({ "name": &clean.name, "referralCode": &code }),
    )
    .await?;
    let row: PartnerRow = sqlx::query_as(&format!("{PARTNER_SELECT} WHERE p.id = $1"))
        .bind(id)
        .fetch_one(&mut *tx)
        .await?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(PlatformPartnerView::from(row))).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/platform/partners/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/platform/partners/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = PlatformPartnerInput,
    responses((status = 200, body = PlatformPartnerView)),
    security(("platformAuth" = []))
)]
pub async fn update_partner(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Json(input): Json<PlatformPartnerInput>,
) -> AppResult<Json<PlatformPartnerView>> {
    caller.require_operator()?;
    let clean = validate_partner_input(input)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let existing_code: Option<String> = sqlx::query_scalar(
        "SELECT referral_code FROM public.platform_partner WHERE id = $1 FOR UPDATE",
    )
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(existing_code) = existing_code else {
        return Err(AppError::not_found());
    };
    let code = clean.referral_code.unwrap_or(existing_code);
    let taken: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE referral_code = $1 AND id <> $2)",
    )
    .bind(&code)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if taken {
        return Err(AppError::conflict(
            "referral_code_taken",
            "Código de indicação já usado por outro parceiro.",
        ));
    }

    sqlx::query(
        r#"
        UPDATE public.platform_partner
        SET kind = $2, name = $3, document = $4, email = $5, phone = $6, referral_code = $7,
            commission_percent = $8, commission_months = $9, pix_key = $10, status = $11,
            notes = $12, updated_at = $13
        WHERE id = $1
        "#,
    )
    .bind(id)
    .bind(&clean.kind)
    .bind(&clean.name)
    .bind(&clean.document)
    .bind(&clean.email)
    .bind(&clean.phone)
    .bind(&code)
    .bind(clean.commission_percent)
    .bind(clean.commission_months)
    .bind(&clean.pix_key)
    .bind(&clean.status)
    .bind(&clean.notes)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "partner.updated",
        "partner",
        &id.to_string(),
        &json!({ "name": &clean.name, "referralCode": &code }),
    )
    .await?;
    let row: PartnerRow = sqlx::query_as(&format!("{PARTNER_SELECT} WHERE p.id = $1"))
        .bind(id)
        .fetch_one(&mut *tx)
        .await?;
    tx.commit().await?;
    Ok(Json(PlatformPartnerView::from(row)))
}

#[utoipa::path(
    put,
    path = "/v1/platform/companies/{id}/partner",
    tag = "platform",
    params(("id" = String, Path)),
    request_body = SetCompanyPartnerInput,
    responses((status = 200, body = PlatformCompanyView)),
    security(("platformAuth" = []))
)]
pub async fn set_company_partner(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(company_id): Path<String>,
    Json(input): Json<SetCompanyPartnerInput>,
) -> AppResult<Json<PlatformCompanyView>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let _sub = load_subscription(&mut tx, &company_id, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    if let Some(pid) = input.partner_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE id = $1)",
        )
        .bind(pid)
        .fetch_one(&mut *tx)
        .await?;
        if !ok {
            return Err(AppError::invalid_reference("partnerId"));
        }
        sqlx::query(
            "UPDATE public.subscription SET partner_id = $1, partner_since = $2, updated_at = $2 WHERE company_id = $3",
        )
        .bind(pid)
        .bind(now)
        .bind(&company_id)
        .execute(&mut *tx)
        .await?;
    } else {
        sqlx::query(
            "UPDATE public.subscription SET partner_id = NULL, partner_since = NULL, updated_at = $1 WHERE company_id = $2",
        )
        .bind(now)
        .bind(&company_id)
        .execute(&mut *tx)
        .await?;
    }
    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "company.partner_changed",
        "company",
        &company_id,
        &json!({ "partnerId": input.partner_id }),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(load_company_detail(&state, &company_id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/platform/partners/{id}/payouts",
    tag = "platform",
    params(("id" = Uuid, Path)),
    request_body = CreatePayoutInput,
    responses((status = 201, body = PartnerPayoutView)),
    security(("platformAuth" = []))
)]
pub async fn create_partner_payout(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(partner_id): Path<Uuid>,
    Json(input): Json<CreatePayoutInput>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let method = input.method.trim();
    if method.is_empty() || method.len() > 30 {
        return Err(AppError::invalid("method", "Informe a forma de pagamento."));
    }
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let found: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.platform_partner WHERE id = $1 FOR UPDATE)",
    )
    .bind(partner_id)
    .fetch_one(&mut *tx)
    .await?;
    if !found {
        return Err(AppError::not_found());
    }
    let balance: Decimal = sqlx::query_scalar(
        "SELECT COALESCE(SUM(amount), 0) FROM public.partner_commission WHERE partner_id = $1 AND payout_id IS NULL",
    )
    .bind(partner_id)
    .fetch_one(&mut *tx)
    .await?;
    if balance <= Decimal::ZERO {
        return Err(AppError::conflict(
            "no_balance",
            "O parceiro não tem saldo positivo de comissões a receber.",
        ));
    }
    let payout_id = new_id();
    let reference = input
        .reference
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned);
    sqlx::query(
        r#"
        INSERT INTO public.partner_payout (id, partner_id, amount, paid_at, method, reference, account_id, created_at)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        "#,
    )
    .bind(payout_id)
    .bind(partner_id)
    .bind(scale2(balance))
    .bind(input.paid_at)
    .bind(method)
    .bind(&reference)
    .bind(caller.account_id)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    sqlx::query(
        "UPDATE public.partner_commission SET payout_id = $2 WHERE partner_id = $1 AND payout_id IS NULL",
    )
    .bind(partner_id)
    .bind(payout_id)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "partner.payout_created",
        "partner",
        &partner_id.to_string(),
        &json!({ "payoutId": payout_id, "amount": format!("{:.2}", scale2(balance)), "method": method }),
    )
    .await?;
    let by: Option<String> =
        sqlx::query_scalar("SELECT name FROM public.platform_account WHERE id = $1")
            .bind(caller.account_id)
            .fetch_optional(&mut *tx)
            .await?;
    tx.commit().await?;

    let view = PartnerPayoutView {
        id: payout_id,
        amount: format!("{:.2}", scale2(balance)),
        paid_at: input.paid_at,
        method: method.to_string(),
        reference,
        by,
        created_at: now,
    };
    Ok((StatusCode::CREATED, Json(view)).into_response())
}

async fn partner_companies_impl(pool: &PgPool, partner_id: Uuid) -> AppResult<Vec<PartnerCompanyItemView>> {
    let rows: Vec<(String, String, Option<String>, String, Option<DateTime<Utc>>)> = sqlx::query_as(
        r#"
        SELECT s.company_id, c.trade_name, p.name, s.status, s.partner_since
        FROM public.subscription s
        JOIN public.company c ON c.id = s.company_id
        LEFT JOIN public.plan p ON p.id = s.plan_id
        WHERE s.partner_id = $1
        ORDER BY s.partner_since DESC NULLS LAST, c.trade_name
        "#,
    )
    .bind(partner_id)
    .fetch_all(pool)
    .await?;
    Ok(rows
        .into_iter()
        .map(
            |(company_id, trade_name, plan, status, partner_since)| PartnerCompanyItemView {
                company_id,
                trade_name,
                plan,
                status,
                partner_since,
            },
        )
        .collect())
}

async fn partner_commissions_impl(
    pool: &PgPool,
    partner_id: Uuid,
    page: i64,
    size: i64,
    base: &str,
) -> AppResult<Response> {
    let total: i64 = sqlx::query_scalar(
        "SELECT COUNT(*) FROM public.partner_commission WHERE partner_id = $1",
    )
    .bind(partner_id)
    .fetch_one(pool)
    .await?;
    let rows: Vec<(Uuid, String, String, Uuid, Decimal, Decimal, Decimal, Option<Uuid>, DateTime<Utc>)> =
        sqlx::query_as(
            r#"
            SELECT id, company_id, company_name, invoice_id, base, percent, amount, payout_id, created_at
            FROM public.partner_commission
            WHERE partner_id = $1
            ORDER BY created_at DESC, id DESC
            LIMIT $2 OFFSET $3
            "#,
        )
        .bind(partner_id)
        .bind(size)
        .bind(page * size)
        .fetch_all(pool)
        .await?;
    let items: Vec<PartnerCommissionView> = rows
        .into_iter()
        .map(
            |(id, company_id, company_name, invoice_id, base, percent, amount, payout_id, created_at)| {
                PartnerCommissionView {
                    id,
                    company_id,
                    company_name,
                    invoice_id,
                    base: format!("{:.2}", scale2(base)),
                    percent: format!("{:.2}", scale2(percent)),
                    amount: format!("{:.2}", scale2(amount)),
                    payout_id,
                    created_at,
                }
            },
        )
        .collect();
    Ok(PageResponse::new(items, page, size, total, base).into_response())
}

async fn partner_payouts_impl(pool: &PgPool, partner_id: Uuid) -> AppResult<Vec<PartnerPayoutView>> {
    let rows: Vec<(Uuid, Decimal, NaiveDate, String, Option<String>, Option<String>, DateTime<Utc>)> =
        sqlx::query_as(
            r#"
            SELECT o.id, o.amount, o.paid_at, o.method, o.reference, a.name, o.created_at
            FROM public.partner_payout o
            LEFT JOIN public.platform_account a ON a.id = o.account_id
            WHERE o.partner_id = $1
            ORDER BY o.paid_at DESC, o.created_at DESC
            "#,
        )
        .bind(partner_id)
        .fetch_all(pool)
        .await?;
    Ok(rows
        .into_iter()
        .map(|(id, amount, paid_at, method, reference, by, created_at)| PartnerPayoutView {
            id,
            amount: format!("{:.2}", scale2(amount)),
            paid_at,
            method,
            reference,
            by,
            created_at,
        })
        .collect())
}

fn require_partner_portal(caller: &PlatformCaller) -> AppResult<Uuid> {
    if caller.role != "partner" {
        return Err(AppError::forbidden(
            "forbidden",
            "Só para parceiros da plataforma.",
        ));
    }
    caller.partner_id.ok_or_else(|| {
        AppError::forbidden("forbidden", "Só para parceiros da plataforma.")
    })
}

#[utoipa::path(
    get,
    path = "/v1/platform/partners/{id}/companies",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = Vec<PartnerCompanyItemView>)),
    security(("platformAuth" = []))
)]
pub async fn operator_partner_companies(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<PartnerCompanyItemView>>> {
    caller.require_operator()?;
    Ok(Json(partner_companies_impl(&state.db, id).await?))
}

#[utoipa::path(
    get,
    path = "/v1/platform/partners/{id}/commissions",
    tag = "platform",
    params(("id" = Uuid, Path), PageQuery),
    responses((status = 200, body = Vec<PartnerCommissionView>)),
    security(("platformAuth" = []))
)]
pub async fn operator_partner_commissions(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = query.resolve()?;
    partner_commissions_impl(
        &state.db,
        id,
        page,
        size,
        &format!("/v1/platform/partners/{id}/commissions"),
    )
    .await
}

#[utoipa::path(
    get,
    path = "/v1/platform/partners/{id}/payouts",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = Vec<PartnerPayoutView>)),
    security(("platformAuth" = []))
)]
pub async fn operator_partner_payouts(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<PartnerPayoutView>>> {
    caller.require_operator()?;
    Ok(Json(partner_payouts_impl(&state.db, id).await?))
}

#[utoipa::path(
    get,
    path = "/v1/platform/partner",
    tag = "platform",
    responses((status = 200, body = PlatformPartnerView)),
    security(("platformAuth" = []))
)]
pub async fn partner_me(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<PlatformPartnerView>> {
    let pid = require_partner_portal(&caller)?;
    let row: PartnerRow = sqlx::query_as(&format!("{PARTNER_SELECT} WHERE p.id = $1"))
        .bind(pid)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(PlatformPartnerView::from(row)))
}

#[utoipa::path(
    get,
    path = "/v1/platform/partner/companies",
    tag = "platform",
    responses((status = 200, body = Vec<PartnerCompanyItemView>)),
    security(("platformAuth" = []))
)]
pub async fn my_partner_companies(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<Vec<PartnerCompanyItemView>>> {
    let pid = require_partner_portal(&caller)?;
    Ok(Json(partner_companies_impl(&state.db, pid).await?))
}

#[utoipa::path(
    get,
    path = "/v1/platform/partner/commissions",
    tag = "platform",
    params(PageQuery),
    responses((status = 200, body = Vec<PartnerCommissionView>)),
    security(("platformAuth" = []))
)]
pub async fn my_partner_commissions(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    let pid = require_partner_portal(&caller)?;
    let (page, size) = query.resolve()?;
    partner_commissions_impl(&state.db, pid, page, size, "/v1/platform/partner/commissions").await
}

#[utoipa::path(
    get,
    path = "/v1/platform/partner/payouts",
    tag = "platform",
    responses((status = 200, body = Vec<PartnerPayoutView>)),
    security(("platformAuth" = []))
)]
pub async fn my_partner_payouts(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<Vec<PartnerPayoutView>>> {
    let pid = require_partner_portal(&caller)?;
    Ok(Json(partner_payouts_impl(&state.db, pid).await?))
}

// ---------------------------------------------------------------------------
// Platform Dashboard & Reports
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, IntoParams)]
pub struct PlatformDashboardQuery {
    pub month: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct PlatformReportQuery {
    pub from: Option<String>,
    pub to: Option<String>,
    pub format: Option<String>,
}

fn parse_brt_month(raw: &str) -> Option<DateTime<Utc>> {
    let d = NaiveDate::parse_from_str(&format!("{raw}-01"), "%Y-%m-%d").ok()?;
    let naive = d.and_hms_opt(3, 0, 0)?;
    Some(Utc.from_utc_datetime(&naive))
}

fn next_month_brt(start: DateTime<Utc>) -> DateTime<Utc> {
    let local = start.with_timezone(&sao_paulo());
    let (ny, nm) = if local.month() == 12 {
        (local.year() + 1, 1)
    } else {
        (local.year(), local.month() + 1)
    };
    let naive = NaiveDate::from_ymd_opt(ny, nm, 1)
        .unwrap()
        .and_hms_opt(3, 0, 0)
        .unwrap();
    Utc.from_utc_datetime(&naive)
}

#[utoipa::path(
    get,
    path = "/v1/platform/dashboard",
    tag = "platform",
    params(PlatformDashboardQuery),
    responses((status = 200, body = Value)),
    security(("platformAuth" = []))
)]
pub async fn platform_dashboard(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PlatformDashboardQuery>,
) -> AppResult<Json<Value>> {
    caller.require_operator()?;
    let start = match query.month.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        Some(m) => parse_brt_month(m).ok_or_else(|| AppError::invalid("month", "Use AAAA-MM."))?,
        None => {
            let local = now_utc().with_timezone(&sao_paulo());
            let naive = NaiveDate::from_ymd_opt(local.year(), local.month(), 1)
                .unwrap()
                .and_hms_opt(3, 0, 0)
                .unwrap();
            Utc.from_utc_datetime(&naive)
        }
    };
    let end = next_month_brt(start);
    let month_label = start.with_timezone(&sao_paulo()).format("%Y-%m").to_string();

    let (total, blocked, none, trialing, active, past_due, read_only, canceled): (
        i64,
        i64,
        i64,
        i64,
        i64,
        i64,
        i64,
        i64,
    ) = sqlx::query_as(
        r#"
        SELECT COUNT(*),
               COUNT(*) FILTER (WHERE c.status = 'suspended'),
               COUNT(*) FILTER (WHERE s.company_id IS NULL),
               COUNT(*) FILTER (WHERE s.status = 'trialing'),
               COUNT(*) FILTER (WHERE s.status = 'active'),
               COUNT(*) FILTER (WHERE s.status = 'past_due'),
               COUNT(*) FILTER (WHERE s.status = 'read_only'),
               COUNT(*) FILTER (WHERE s.status = 'canceled')
        FROM public.company c
        LEFT JOIN public.subscription s ON s.company_id = c.id
        "#,
    )
    .fetch_one(&state.db)
    .await?;

    let (mrr, paying_count): (Decimal, i64) = sqlx::query_as(
        r#"
        SELECT COALESCE(SUM(p.price * (1 - COALESCE(CASE WHEN s.discount_until IS NULL OR s.discount_until > now()
               THEN s.discount_percent END, 0) / 100)), 0),
               COUNT(*)
        FROM public.subscription s
        JOIN public.plan p ON p.id = s.plan_id
        WHERE (s.status IN ('active', 'past_due') OR (s.status = 'trialing' AND s.last_paid_at IS NOT NULL))
        "#,
    )
    .fetch_one(&state.db)
    .await?;

    let (received, refunded, commissions): (Decimal, Decimal, Decimal) = sqlx::query_as(
        r#"
        SELECT
            COALESCE((SELECT SUM(paid_amount) FROM public.invoice WHERE paid_at >= $1 AND paid_at < $2), 0),
            COALESCE((SELECT SUM(amount) FROM public.invoice_refund WHERE created_at >= $1 AND created_at < $2), 0),
            COALESCE((SELECT SUM(amount) FROM public.partner_commission WHERE created_at >= $1 AND created_at < $2), 0)
        "#,
    )
    .bind(start)
    .bind(end)
    .fetch_one(&state.db)
    .await?;

    let (signups, ended, converted, cancellations): (i64, i64, i64, i64) = sqlx::query_as(
        r#"
        SELECT
            (SELECT COUNT(*) FROM public.company WHERE created_at >= $1 AND created_at < $2),
            (SELECT COUNT(*) FROM public.subscription WHERE trial_ends_at >= $1 AND trial_ends_at < LEAST($2, now())),
            (SELECT COUNT(*) FROM public.subscription s WHERE s.trial_ends_at >= $1 AND s.trial_ends_at < LEAST($2, now())
             AND EXISTS (SELECT 1 FROM public.invoice i WHERE i.company_id = s.company_id AND i.paid_amount > 0)),
            (SELECT COUNT(*) FROM public.company_deletion WHERE deleted_at >= $1 AND deleted_at < $2)
            + (SELECT COUNT(*) FROM public.subscription WHERE status = 'canceled' AND updated_at >= $1 AND updated_at < $2)
        "#,
    )
    .bind(start)
    .bind(end)
    .fetch_one(&state.db)
    .await?;

    let (overdue_companies, overdue_amount): (i64, Decimal) = sqlx::query_as(
        "SELECT COUNT(DISTINCT company_id), COALESCE(SUM(total), 0) FROM public.invoice WHERE status = 'open' AND due_at < now()",
    )
    .fetch_one(&state.db)
    .await?;

    let rate = if ended > 0 {
        Some(format!(
            "{:.2}",
            scale2(Decimal::from(converted * 100) / Decimal::from(ended))
        ))
    } else {
        None
    };

    Ok(Json(json!({
        "month": month_label,
        "companies": {
            "total": total,
            "blocked": blocked,
            "withoutSubscription": none,
            "trialing": trialing,
            "active": active,
            "pastDue": past_due,
            "readOnly": read_only,
            "canceled": canceled
        },
        "mrr": format!("{:.2}", scale2(mrr)),
        "payingCompanies": paying_count,
        "revenue": {
            "received": format!("{:.2}", scale2(received)),
            "refunded": format!("{:.2}", scale2(refunded)),
            "net": format!("{:.2}", scale2(received - refunded)),
            "commissions": format!("{:.2}", scale2(commissions))
        },
        "signups": signups,
        "trialConversion": {
            "ended": ended,
            "converted": converted,
            "rate": rate
        },
        "cancellations": cancellations,
        "overdue": {
            "companies": overdue_companies,
            "amount": format!("{:.2}", scale2(overdue_amount))
        }
    })))
}

#[utoipa::path(
    get,
    path = "/v1/platform/reports/{name}",
    tag = "platform",
    params(("name" = String, Path), PlatformReportQuery),
    responses((status = 200, body = Value)),
    security(("platformAuth" = []))
)]
pub async fn platform_report(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(name): Path<String>,
    Query(query): Query<PlatformReportQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let now_local = now_utc().with_timezone(&sao_paulo());
    let this_month = NaiveDate::from_ymd_opt(now_local.year(), now_local.month(), 1)
        .unwrap()
        .and_hms_opt(3, 0, 0)
        .unwrap();
    let default_to = next_month_brt(Utc.from_utc_datetime(&this_month));
    let default_from = {
        let mut y = now_local.year();
        let mut m = now_local.month() as i32 - 11;
        while m <= 0 {
            m += 12;
            y -= 1;
        }
        Utc.from_utc_datetime(
            &NaiveDate::from_ymd_opt(y, m as u32, 1)
                .unwrap()
                .and_hms_opt(3, 0, 0)
                .unwrap(),
        )
    };

    let from = match query.from.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        Some(f) => parse_brt_month(f).ok_or_else(|| AppError::invalid("from", "Use AAAA-MM."))?,
        None => default_from,
    };
    let to = match query.to.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
        Some(t) => next_month_brt(
            parse_brt_month(t).ok_or_else(|| AppError::invalid("to", "Use AAAA-MM."))?,
        ),
        None => default_to,
    };
    if to <= from {
        return Err(AppError::invalid("to", "O mês final deve ser >= inicial."));
    }

    let (title, columns, rows): (&str, Vec<(&str, &str, &str)>, Vec<Vec<Value>>) = match name.as_str() {
        "revenue" => {
            let list: Vec<(String, Decimal, Decimal, Decimal, Decimal, Decimal, i64)> = sqlx::query_as(
                r#"
                WITH months AS (
                    SELECT generate_series(($1::timestamptz AT TIME ZONE 'America/Sao_Paulo'),
                           ($2::timestamptz AT TIME ZONE 'America/Sao_Paulo') - INTERVAL '1 month', INTERVAL '1 month') AS m
                )
                SELECT to_char(m, 'YYYY-MM'),
                       COALESCE((SELECT SUM(total) FROM public.invoice i WHERE i.status <> 'void' AND date_trunc('month', i.period_start AT TIME ZONE 'America/Sao_Paulo') = m), 0),
                       COALESCE((SELECT SUM(paid_amount) FROM public.invoice i WHERE date_trunc('month', i.paid_at AT TIME ZONE 'America/Sao_Paulo') = m), 0),
                       COALESCE((SELECT SUM(amount) FROM public.invoice_refund r WHERE date_trunc('month', r.created_at AT TIME ZONE 'America/Sao_Paulo') = m), 0),
                       COALESCE((SELECT SUM(paid_amount) FROM public.invoice i WHERE date_trunc('month', i.paid_at AT TIME ZONE 'America/Sao_Paulo') = m), 0)
                           - COALESCE((SELECT SUM(amount) FROM public.invoice_refund r WHERE date_trunc('month', r.created_at AT TIME ZONE 'America/Sao_Paulo') = m), 0),
                       COALESCE((SELECT SUM(amount) FROM public.partner_commission c WHERE date_trunc('month', c.created_at AT TIME ZONE 'America/Sao_Paulo') = m), 0),
                       (SELECT COUNT(DISTINCT company_id) FROM public.invoice i WHERE i.paid_amount > 0 AND date_trunc('month', i.paid_at AT TIME ZONE 'America/Sao_Paulo') = m)
                FROM months ORDER BY m
                "#,
            )
            .bind(from)
            .bind(to)
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(m, inv, rec, refd, net, comm, pay)| {
                    vec![
                        json!(m),
                        json!(format!("{:.2}", scale2(inv))),
                        json!(format!("{:.2}", scale2(rec))),
                        json!(format!("{:.2}", scale2(refd))),
                        json!(format!("{:.2}", scale2(net))),
                        json!(format!("{:.2}", scale2(comm))),
                        json!(pay),
                    ]
                })
                .collect();
            (
                "Receita por mês",
                vec![
                    ("month", "Mês", "month"),
                    ("invoiced", "Faturado", "money"),
                    ("received", "Recebido", "money"),
                    ("refunded", "Reembolsado", "money"),
                    ("net", "Líquido", "money"),
                    ("commissions", "Comissões", "money"),
                    ("payingCompanies", "Empresas pagantes", "integer"),
                ],
                rows,
            )
        }
        "mrr" => {
            let list: Vec<(String, Decimal, i64, Decimal)> = sqlx::query_as(
                r#"
                WITH months AS (
                    SELECT generate_series(($1::timestamptz AT TIME ZONE 'America/Sao_Paulo'),
                           ($2::timestamptz AT TIME ZONE 'America/Sao_Paulo') - INTERVAL '1 month', INTERVAL '1 month') AS m
                ),
                paid AS (
                    SELECT date_trunc('month', i.period_start AT TIME ZONE 'America/Sao_Paulo') AS m,
                           i.company_id, (i.amount - i.discount) AS value
                    FROM public.invoice i WHERE i.status = 'paid'
                )
                SELECT to_char(months.m, 'YYYY-MM'), COALESCE(SUM(paid.value), 0), COUNT(DISTINCT paid.company_id),
                       COALESCE(ROUND(SUM(paid.value) / NULLIF(COUNT(DISTINCT paid.company_id), 0), 2), 0)
                FROM months LEFT JOIN paid ON paid.m = months.m
                GROUP BY months.m ORDER BY months.m
                "#,
            )
            .bind(from)
            .bind(to)
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(m, mrr, cnt, avg)| {
                    vec![
                        json!(m),
                        json!(format!("{:.2}", scale2(mrr))),
                        json!(cnt),
                        json!(format!("{:.2}", scale2(avg))),
                    ]
                })
                .collect();
            (
                "MRR por mês",
                vec![
                    ("month", "Mês", "month"),
                    ("mrr", "MRR", "money"),
                    ("companies", "Empresas", "integer"),
                    ("averageTicket", "Tíquete médio", "money"),
                ],
                rows,
            )
        }
        "plans" => {
            let list: Vec<(String, Decimal, i64, i64, i64, Decimal, Decimal)> = sqlx::query_as(
                r#"
                SELECT p.name, p.price,
                       COUNT(s.company_id) FILTER (WHERE s.status = 'trialing' AND s.last_paid_at IS NULL),
                       COUNT(s.company_id) FILTER (WHERE s.status IN ('active', 'past_due') OR (s.status = 'trialing' AND s.last_paid_at IS NOT NULL)),
                       COUNT(s.company_id) FILTER (WHERE s.status = 'read_only'),
                       COALESCE(SUM(p.price * (1 - COALESCE(CASE WHEN s.discount_until IS NULL OR s.discount_until > now() THEN s.discount_percent END, 0) / 100))
                           FILTER (WHERE s.status IN ('active', 'past_due') OR (s.status = 'trialing' AND s.last_paid_at IS NOT NULL)), 0),
                       COALESCE((SELECT SUM(i.paid_amount) FROM public.invoice i WHERE i.plan_id = p.id AND i.paid_at >= $1 AND i.paid_at < $2), 0)
                FROM public.plan p
                LEFT JOIN public.subscription s ON s.plan_id = p.id
                GROUP BY p.id ORDER BY p.active DESC, p.sort_order, p.price, p.name
                "#,
            )
            .bind(from)
            .bind(to)
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(n, pr, tr, pa, ro, mrr, rec)| {
                    vec![
                        json!(n),
                        json!(format!("{:.2}", scale2(pr))),
                        json!(tr),
                        json!(pa),
                        json!(ro),
                        json!(format!("{:.2}", scale2(mrr))),
                        json!(format!("{:.2}", scale2(rec))),
                    ]
                })
                .collect();
            (
                "Por plano",
                vec![
                    ("plan", "Plano", "text"),
                    ("price", "Preço", "money"),
                    ("trialing", "Em teste", "integer"),
                    ("paying", "Pagantes", "integer"),
                    ("readOnly", "Só leitura", "integer"),
                    ("mrr", "MRR", "money"),
                    ("received", "Recebido no período", "money"),
                ],
                rows,
            )
        }
        "partners" => {
            let list: Vec<(String, String, i64, Decimal, Decimal, Decimal, Decimal)> = sqlx::query_as(
                r#"
                SELECT pp.name, pp.referral_code,
                       (SELECT COUNT(*) FROM public.subscription s WHERE s.partner_id = pp.id),
                       COALESCE((SELECT SUM(base) FROM public.partner_commission c WHERE c.partner_id = pp.id AND c.created_at >= $1 AND c.created_at < $2), 0),
                       COALESCE((SELECT SUM(amount) FROM public.partner_commission c WHERE c.partner_id = pp.id AND c.created_at >= $1 AND c.created_at < $2), 0),
                       COALESCE((SELECT SUM(amount) FROM public.partner_payout o WHERE o.partner_id = pp.id
                           AND o.paid_at >= ($1::timestamptz AT TIME ZONE 'America/Sao_Paulo')::date
                           AND o.paid_at < ($2::timestamptz AT TIME ZONE 'America/Sao_Paulo')::date), 0),
                       COALESCE((SELECT SUM(amount) FROM public.partner_commission c WHERE c.partner_id = pp.id AND c.payout_id IS NULL), 0)
                FROM public.platform_partner pp ORDER BY 5 DESC, pp.name
                "#,
            )
            .bind(from)
            .bind(to)
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(n, rc, cnt, rev, comm, paid, bal)| {
                    vec![
                        json!(n),
                        json!(rc),
                        json!(cnt),
                        json!(format!("{:.2}", scale2(rev))),
                        json!(format!("{:.2}", scale2(comm))),
                        json!(format!("{:.2}", scale2(paid))),
                        json!(format!("{:.2}", scale2(bal))),
                    ]
                })
                .collect();
            (
                "Por parceiro",
                vec![
                    ("partner", "Parceiro", "text"),
                    ("referralCode", "Código", "text"),
                    ("companies", "Empresas", "integer"),
                    ("revenue", "Receita líquida das empresas", "money"),
                    ("commissions", "Comissões", "money"),
                    ("paidOut", "Repassado", "money"),
                    ("balance", "A pagar (hoje)", "money"),
                ],
                rows,
            )
        }
        "overdue" => {
            let list: Vec<(String, String, i64, DateTime<Utc>, i32, Decimal, String)> = sqlx::query_as(
                r#"
                SELECT i.company_name, i.company_id, i.number, i.due_at,
                       ((now() AT TIME ZONE 'America/Sao_Paulo')::date - (i.due_at AT TIME ZONE 'America/Sao_Paulo')::date)::int,
                       i.total, COALESCE(s.status, '')
                FROM public.invoice i
                LEFT JOIN public.subscription s ON s.company_id = i.company_id
                WHERE i.status = 'open' AND i.due_at < now()
                ORDER BY i.due_at, i.number
                "#,
            )
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(cn, cid, num, due, days, tot, st)| {
                    vec![
                        json!(cn),
                        json!(cid),
                        json!(num),
                        json!(due),
                        json!(days),
                        json!(format!("{:.2}", scale2(tot))),
                        json!(st),
                    ]
                })
                .collect();
            (
                "Inadimplência",
                vec![
                    ("company", "Empresa", "text"),
                    ("cnpj", "CNPJ", "text"),
                    ("invoice", "Fatura", "integer"),
                    ("dueAt", "Vencimento", "instant"),
                    ("days", "Dias em atraso", "integer"),
                    ("total", "Valor", "money"),
                    ("subscriptionStatus", "Assinatura", "text"),
                ],
                rows,
            )
        }
        "cancellations" => {
            let list: Vec<(String, String, DateTime<Utc>, String, Option<DateTime<Utc>>)> = sqlx::query_as(
                r#"
                SELECT trade_name, company_id, deleted_at, 'Excluída por inatividade',
                       (SELECT MAX(paid_at) FROM public.invoice i WHERE i.company_id = d.company_id)
                FROM public.company_deletion d WHERE deleted_at >= $1 AND deleted_at < $2
                UNION ALL
                SELECT c.trade_name, s.company_id, s.updated_at, 'Assinatura cancelada', s.last_paid_at
                FROM public.subscription s JOIN public.company c ON c.id = s.company_id
                WHERE s.status = 'canceled' AND s.updated_at >= $1 AND s.updated_at < $2
                ORDER BY 3 DESC
                "#,
            )
            .bind(from)
            .bind(to)
            .fetch_all(&state.db)
            .await?;
            let rows = list
                .into_iter()
                .map(|(tn, cid, at, kind, last)| {
                    vec![json!(tn), json!(cid), json!(at), json!(kind), json!(last)]
                })
                .collect();
            (
                "Cancelamentos",
                vec![
                    ("company", "Empresa", "text"),
                    ("cnpj", "CNPJ", "text"),
                    ("at", "Quando", "instant"),
                    ("kind", "Como", "text"),
                    ("lastPaidAt", "Último pagamento", "instant"),
                ],
                rows,
            )
        }
        _ => return Err(AppError::not_found()),
    };

    if query.format.as_deref() == Some("csv") {
        let mut out = String::from("\u{FEFF}");
        let hdr: Vec<String> = columns.iter().map(|(_, lbl, _)| (*lbl).to_string()).collect();
        csv_line(&mut out, &hdr);
        for row in &rows {
            let cells: Vec<String> = row
                .iter()
                .zip(columns.iter())
                .map(|(v, (_, _, kind))| match v {
                    Value::Null => String::new(),
                    Value::String(s) if *kind == "money" => s.replace('.', ","),
                    Value::String(s) => s.clone(),
                    other => other.to_string(),
                })
                .collect();
            csv_line(&mut out, &cells);
        }
        let mut headers = HeaderMap::new();
        headers.insert(
            header::CONTENT_TYPE,
            HeaderValue::from_static("text/csv; charset=UTF-8"),
        );
        if let Ok(cd) =
            HeaderValue::from_str(&format!("attachment; filename=\"platform-{name}.csv\""))
        {
            headers.insert(header::CONTENT_DISPOSITION, cd);
        }
        headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
        return Ok((StatusCode::OK, headers, out.into_bytes()).into_response());
    }

    let col_json: Vec<Value> = columns
        .iter()
        .map(|(k, l, t)| json!({ "key": k, "label": l, "type": t }))
        .collect();
    let row_objs: Vec<Value> = rows
        .into_iter()
        .map(|vals| {
            let mut map = serde_json::Map::new();
            for ((k, _, _), v) in columns.iter().zip(vals.into_iter()) {
                map.insert((*k).to_string(), v);
            }
            Value::Object(map)
        })
        .collect();

    Ok(Json(json!({
        "report": name,
        "title": title,
        "columns": col_json,
        "rows": row_objs,
        "generatedAt": now_utc()
    }))
    .into_response())
}
