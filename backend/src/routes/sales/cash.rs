use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::{FromRow, PgConnection, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_MOD, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
    pagination::{PageQuery, PageResponse},
};
use crate::routes::finance::service::{
    CREDIT, DEBIT, NewTransaction, TransactionView, fmt_dec2, fmt_dec2_opt, lock_accounts,
    post_transaction, require_account, scale2,
};

pub const ENTITY_CASH_SESSION: &str = "CashSession";
const READ_ALL: &str = "cash_sessions.read_all";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/cash-sessions", get(list_sessions))
        .route("/v1/cash-sessions/current", get(current_session))
        .route("/v1/cash-sessions/open", post(open_session))
        .route("/v1/cash-sessions/{id}", get(get_session))
        .route("/v1/cash-sessions/{id}/withdrawal", post(withdrawal_session))
        .route("/v1/cash-sessions/{id}/supply", post(supply_session))
        .route("/v1/cash-sessions/{id}/summary", get(session_summary))
        .route("/v1/cash-sessions/{id}/close", post(close_session))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

#[derive(Debug, Clone, FromRow)]
pub struct CashSessionRow {
    pub id: Uuid,
    pub store_id: Uuid,
    pub financial_account_id: Uuid,
    pub operator_id: Uuid,
    pub status: String,
    pub opened_at: DateTime<Utc>,
    pub opening_amount: Decimal,
    pub closed_at: Option<DateTime<Utc>>,
    pub closing_amount_declared: Option<Decimal>,
    pub closing_amount_expected: Option<Decimal>,
    pub difference: Option<Decimal>,
    pub closing_summary: Option<Value>,
    pub notes: Option<String>,
    pub late_cash: Decimal,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CashSessionView {
    pub id: Uuid,
    pub store_id: Uuid,
    pub financial_account_id: Uuid,
    pub operator_id: Uuid,
    pub status: String,
    pub opened_at: DateTime<Utc>,
    pub opening_amount: String,
    pub closed_at: Option<DateTime<Utc>>,
    pub closing_amount_declared: Option<String>,
    pub closing_amount_expected: Option<String>,
    pub difference: Option<String>,
    pub closing_summary: Option<Value>,
    pub notes: Option<String>,
    pub late_cash: String,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl From<CashSessionRow> for CashSessionView {
    fn from(r: CashSessionRow) -> Self {
        Self {
            id: r.id,
            store_id: r.store_id,
            financial_account_id: r.financial_account_id,
            operator_id: r.operator_id,
            status: r.status,
            opened_at: r.opened_at,
            opening_amount: fmt_dec2(r.opening_amount),
            closed_at: r.closed_at,
            closing_amount_declared: fmt_dec2_opt(r.closing_amount_declared),
            closing_amount_expected: fmt_dec2_opt(r.closing_amount_expected),
            difference: fmt_dec2_opt(r.difference),
            closing_summary: r.closing_summary,
            notes: r.notes,
            late_cash: fmt_dec2(r.late_cash),
            created_at: r.created_at,
            updated_at: r.updated_at,
        }
    }
}

const SESSION_COLS: &str = "id, store_id, financial_account_id, operator_id, status, opened_at, \
    opening_amount, closed_at, closing_amount_declared, closing_amount_expected, difference, \
    closing_summary, notes, late_cash, created_at, updated_at";

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct CashSessionQuery {
    pub store_id: Option<Uuid>,
    pub status: Option<String>,
    pub operator_id: Option<Uuid>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct CurrentCashSessionQuery {
    pub store_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct OpenCashSessionInput {
    pub store_id: Option<Uuid>,
    pub financial_account_id: Option<Uuid>,
    pub opening_amount: Option<Decimal>,
    pub from_account_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CashMoveInput {
    pub amount: Option<Decimal>,
    pub description: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CloseCashSessionInput {
    pub closing_amount_declared: Option<Decimal>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CashSummaryMethodView {
    pub payment_method_id: Uuid,
    pub name: String,
    pub kind: String,
    pub amount: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PendingDeviceView {
    pub id: Uuid,
    pub number: i32,
    pub name: Option<String>,
    pub platform: String,
    pub pending: i32,
    pub last_seen_at: DateTime<Utc>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CashSessionSummaryView {
    pub id: Uuid,
    pub status: String,
    pub opening_amount: String,
    pub cash_sales: String,
    pub supplies: String,
    pub withdrawals: String,
    pub expected: String,
    pub methods: Vec<CashSummaryMethodView>,
    pub pending_devices: Vec<PendingDeviceView>,
}

async fn load_session(
    conn: &mut PgConnection,
    tenant: &str,
    id: Uuid,
    for_update: bool,
) -> AppResult<Option<CashSessionRow>> {
    let suffix = if for_update { " FOR UPDATE" } else { "" };
    let sql = format!(
        "SELECT {SESSION_COLS} FROM public.cash_session WHERE tenant_id = $1 AND id = $2{suffix}"
    );
    let row: Option<CashSessionRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?;
    Ok(row)
}

async fn lock_own_open_session(
    tx: &mut Transaction<'_, Postgres>,
    caller: &Caller,
    tenant: &str,
    id: Uuid,
) -> AppResult<CashSessionRow> {
    let Some(session) = load_session(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if session.operator_id != caller.user_id && !caller.can(READ_ALL) {
        return Err(AppError::not_found());
    }
    if session.status != "open" {
        return Err(AppError::conflict(
            "invalid_status",
            "O caixa já está fechado.",
        ));
    }
    Ok(session)
}

pub async fn compute_summary(
    conn: &mut PgConnection,
    tenant: &str,
    session: &CashSessionRow,
) -> AppResult<(Decimal, Decimal, Decimal, Decimal, Vec<CashSummaryMethodView>)> {
    let tx_rows: Vec<(String, String, Decimal)> = sqlx::query_as(
        r#"
        SELECT kind, direction, amount
        FROM public.financial_transaction
        WHERE tenant_id = $1 AND cash_session_id = $2 AND account_id = $3 AND kind <> 'cash_opening'
        "#,
    )
    .bind(tenant)
    .bind(session.id)
    .bind(session.financial_account_id)
    .fetch_all(&mut *conn)
    .await?;

    let mut sales = Decimal::ZERO;
    let mut supplies = Decimal::ZERO;
    let mut withdrawals = Decimal::ZERO;
    for (kind, direction, amount) in tx_rows {
        match kind.as_str() {
            "cash_supply" => supplies += amount,
            "cash_withdrawal" => withdrawals += amount,
            "settlement" | "reversal" => {
                if direction == CREDIT {
                    sales += amount;
                } else {
                    sales -= amount;
                }
            }
            _ => {}
        }
    }

    let method_rows: Vec<(Uuid, String, String, Decimal)> = sqlx::query_as(
        r#"
        SELECT m.id, m.name, m.kind, SUM(p.amount)
        FROM public.sales_order o
        JOIN public.sales_order_payment p ON p.tenant_id = o.tenant_id AND p.sales_order_id = o.id
        JOIN public.payment_method m ON m.tenant_id = p.tenant_id AND m.id = p.payment_method_id
        WHERE o.tenant_id = $1 AND o.cash_session_id = $2 AND o.status = 'completed'
        GROUP BY m.id, m.name, m.kind, m.sort_order
        ORDER BY m.sort_order, m.name
        "#,
    )
    .bind(tenant)
    .bind(session.id)
    .fetch_all(&mut *conn)
    .await?;

    let methods = method_rows
        .into_iter()
        .map(|(payment_method_id, name, kind, amount)| CashSummaryMethodView {
            payment_method_id,
            name,
            kind,
            amount: fmt_dec2(amount),
        })
        .collect();

    let expected = scale2(session.opening_amount + sales + supplies - withdrawals);
    Ok((scale2(sales), scale2(supplies), scale2(withdrawals), expected, methods))
}

/// Reconciles an offline sale that joined an already-closed cash session.
pub async fn apply_late_cash(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    session_id: Uuid,
) -> AppResult<()> {
    let Some(mut session) = load_session(&mut *tx, tenant, session_id, true).await? else {
        return Err(AppError::Internal(anyhow::anyhow!(
            "no cash session {session_id}"
        )));
    };
    let (_, _, _, expected, _) = compute_summary(&mut *tx, tenant, &session).await?;
    let before = session.closing_amount_expected.unwrap_or(Decimal::ZERO);
    let declared = session.closing_amount_declared.unwrap_or(Decimal::ZERO);
    let delta = scale2(expected - before);
    if delta.is_zero() {
        return Ok(());
    }

    let direction = if delta.is_sign_negative() {
        CREDIT
    } else {
        DEBIT
    };
    let mut adj = NewTransaction::simple(
        session.financial_account_id,
        direction,
        delta.abs(),
        "cash_closing_adjustment",
        "Venda offline depois do fechamento",
    );
    adj.cash_session_id = Some(session.id);
    post_transaction(tx, tenant, actor, now, adj).await?;

    let new_diff = scale2(declared - expected);
    let new_late = scale2(session.late_cash + delta);
    session.closing_amount_expected = Some(expected);
    session.difference = Some(new_diff);
    session.late_cash = new_late;
    session.updated_at = Some(now);

    sqlx::query(
        r#"
        UPDATE public.cash_session
        SET closing_amount_expected = $3, difference = $4, late_cash = $5,
            updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(session.id)
    .bind(expected)
    .bind(new_diff)
    .bind(new_late)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    let view = CashSessionView::from(session);
    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        ENTITY_CASH_SESSION,
        session_id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    Ok(())
}

#[utoipa::path(
    get,
    path = "/v1/cash-sessions",
    tag = "CashSession",
    params(CashSessionQuery),
    responses((status = 200, body = [CashSessionView])),
    security(("Bearer" = []))
)]
pub async fn list_sessions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<CashSessionQuery>,
) -> AppResult<Response> {
    let tenant = caller.active_company()?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;
    let scope = caller.store_scope();
    let operator = if caller.can(READ_ALL) {
        q.operator_id
    } else {
        Some(caller.user_id)
    };

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(sid) = q.store_id {
            qb.push(" AND store_id = ").push_bind(sid);
        }
        if let Some(ref st) = trim_opt(q.status.as_deref()) {
            qb.push(" AND status = ").push_bind(st.clone());
        }
        if let Some(op) = operator {
            qb.push(" AND operator_id = ").push_bind(op);
        }
        if let Some(scope) = scope {
            if !scope.is_empty() {
                qb.push(" AND store_id = ANY(")
                    .push_bind(scope.to_vec())
                    .push(")");
            }
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.cash_session WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {SESSION_COLS} FROM public.cash_session WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY opened_at DESC, id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let rows: Vec<CashSessionRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<CashSessionView> = rows.into_iter().map(Into::into).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/cash-sessions").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/cash-sessions/current",
    tag = "CashSession",
    params(CurrentCashSessionQuery),
    responses((status = 200, body = CashSessionView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn current_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<CurrentCashSessionQuery>,
) -> AppResult<Json<CashSessionView>> {
    let tenant = caller.active_company()?;
    let Some(store_id) = q.store_id else {
        return Err(AppError::invalid("storeId", "Informe a loja."));
    };
    if !caller.allowed_store(store_id) {
        return Err(AppError::forbidden(
            "store_forbidden",
            "Você não tem acesso a esta loja.",
        ));
    }
    let sql = format!(
        "SELECT {SESSION_COLS} FROM public.cash_session \
         WHERE tenant_id = $1 AND store_id = $2 AND status = 'open' AND operator_id = $3 \
         LIMIT 1"
    );
    let row: Option<CashSessionRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(store_id)
        .bind(caller.user_id)
        .fetch_optional(&state.db)
        .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?.into()))
}

#[utoipa::path(
    get,
    path = "/v1/cash-sessions/{id}",
    tag = "CashSession",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = CashSessionView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CashSessionView>> {
    let tenant = caller.active_company()?;
    let mut conn = state.db.acquire().await?;
    let Some(session) = load_session(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(session.store_id) {
        return Err(AppError::not_found());
    }
    if session.operator_id != caller.user_id && !caller.can(READ_ALL) {
        return Err(AppError::not_found());
    }
    Ok(Json(session.into()))
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/open",
    tag = "CashSession",
    request_body = OpenCashSessionInput,
    responses((status = 201, body = CashSessionView)),
    security(("Bearer" = []))
)]
pub async fn open_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<OpenCashSessionInput>,
) -> AppResult<Response> {
    let mut errs = ValidationErrors::new();
    if input.store_id.is_none() {
        errs.add("storeId", "não deve ser nulo");
    }
    if input.financial_account_id.is_none() {
        errs.add("financialAccountId", "não deve ser nulo");
    }
    if let Some(a) = input.opening_amount {
        if a < Decimal::ZERO {
            errs.add("openingAmount", "deve ser maior ou igual a zero");
        }
    }
    errs.check()?;

    let tenant = caller.allow("cash_sessions.open")?;
    let store_id = input.store_id.unwrap();
    if !caller.allowed_store(store_id) {
        return Err(AppError::forbidden(
            "store_forbidden",
            "Você não tem acesso a esta loja.",
        ));
    }

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let store_exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.store WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(store_id)
    .fetch_one(&mut *tx)
    .await?;
    if !store_exists {
        return Err(AppError::invalid("storeId", "Loja não encontrada."));
    }

    let account_id =
        require_account(&mut tx, tenant, input.financial_account_id, "financialAccountId").await?;
    let acc_kind: String = sqlx::query_scalar(
        "SELECT kind FROM public.financial_account WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(account_id)
    .fetch_one(&mut *tx)
    .await?;
    if acc_kind != "cash" {
        return Err(AppError::invalid(
            "financialAccountId",
            "Informe uma conta do tipo caixa.",
        ));
    }

    let already: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.cash_session WHERE tenant_id = $1 AND operator_id = $2 AND store_id = $3 AND status = 'open')",
    )
    .bind(tenant)
    .bind(caller.user_id)
    .bind(store_id)
    .fetch_one(&mut *tx)
    .await?;
    if already {
        return Err(AppError::conflict(
            "cash_session_open",
            "Você já tem um caixa aberto nesta loja.",
        ));
    }

    let opening = scale2(input.opening_amount.unwrap_or(Decimal::ZERO));
    let id = new_id();
    sqlx::query(
        r#"
        INSERT INTO public.cash_session (
            tenant_id, id, store_id, financial_account_id, operator_id, status,
            opened_at, opening_amount, late_cash, created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, 'open', $6, $7, 0, $6, $5, $6, $5)
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(store_id)
    .bind(account_id)
    .bind(caller.user_id)
    .bind(now)
    .bind(opening)
    .execute(&mut *tx)
    .await?;

    if let Some(from_id) = input.from_account_id {
        if opening > Decimal::ZERO {
            require_account(&mut tx, tenant, Some(from_id), "fromAccountId").await?;
            if from_id == account_id {
                return Err(AppError::invalid(
                    "fromAccountId",
                    "A origem deve ser outra conta.",
                ));
            }
            lock_accounts(&mut tx, tenant, &[from_id, account_id]).await?;
            for (acc, dir) in [(from_id, DEBIT), (account_id, CREDIT)] {
                let mut nt =
                    NewTransaction::simple(acc, dir, opening, "cash_opening", "Abertura de caixa");
                nt.cash_session_id = Some(id);
                post_transaction(&mut tx, tenant, caller.user_id, now, nt).await?;
            }
        }
    }

    let view = CashSessionView {
        id,
        store_id,
        financial_account_id: account_id,
        operator_id: caller.user_id,
        status: "open".to_string(),
        opened_at: now,
        opening_amount: fmt_dec2(opening),
        closed_at: None,
        closing_amount_declared: None,
        closing_amount_expected: None,
        difference: None,
        closing_summary: None,
        notes: None,
        late_cash: fmt_dec2(Decimal::ZERO),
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
        ENTITY_CASH_SESSION,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    let mut resp = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/cash-sessions/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

async fn move_cash(
    state: Arc<AppState>,
    caller: Caller,
    id: Uuid,
    input: CashMoveInput,
    direction: &str,
    kind: &str,
    label: &str,
) -> AppResult<Json<TransactionView>> {
    let mut errs = ValidationErrors::new();
    match input.amount {
        None => errs.add("amount", "não deve ser nulo"),
        Some(a) if a <= Decimal::ZERO => errs.add("amount", "deve ser maior que zero"),
        _ => {}
    }
    let desc_extra = trim_opt(input.description.as_deref());
    if let Some(ref d) = desc_extra {
        if d.chars().count() > 255 {
            errs.add("description", "tamanho deve ser no máximo 255");
        }
    }
    errs.check()?;

    let tenant = caller.allow("cash_sessions.open")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let session = lock_own_open_session(&mut tx, &caller, tenant, id).await?;
    let description = match desc_extra {
        Some(text) => format!("{label}: {text}"),
        None => label.to_string(),
    };
    let mut nt = NewTransaction::simple(
        session.financial_account_id,
        direction,
        input.amount.unwrap(),
        kind,
        description,
    );
    nt.cash_session_id = Some(session.id);
    let posted = post_transaction(&mut tx, tenant, caller.user_id, now, nt).await?;
    tx.commit().await?;
    Ok(Json(TransactionView::from(posted)))
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/withdrawal",
    tag = "CashSession",
    params(("id" = Uuid, Path)),
    request_body = CashMoveInput,
    responses((status = 200, body = TransactionView)),
    security(("Bearer" = []))
)]
pub async fn withdrawal_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CashMoveInput>,
) -> AppResult<Json<TransactionView>> {
    move_cash(state, caller, id, input, DEBIT, "cash_withdrawal", "Sangria").await
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/supply",
    tag = "CashSession",
    params(("id" = Uuid, Path)),
    request_body = CashMoveInput,
    responses((status = 200, body = TransactionView)),
    security(("Bearer" = []))
)]
pub async fn supply_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CashMoveInput>,
) -> AppResult<Json<TransactionView>> {
    move_cash(state, caller, id, input, CREDIT, "cash_supply", "Suprimento").await
}

#[utoipa::path(
    get,
    path = "/v1/cash-sessions/{id}/summary",
    tag = "CashSession",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = CashSessionSummaryView)),
    security(("Bearer" = []))
)]
pub async fn session_summary(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CashSessionSummaryView>> {
    let tenant = caller.allow("cash_sessions.open")?;
    let mut conn = state.db.acquire().await?;
    let Some(session) = load_session(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(session.store_id) {
        return Err(AppError::not_found());
    }
    if session.operator_id != caller.user_id && !caller.can(READ_ALL) {
        return Err(AppError::not_found());
    }

    let (cash_sales, supplies, withdrawals, expected, methods) =
        compute_summary(&mut conn, tenant, &session).await?;

    let devices: Vec<(Uuid, i32, Option<String>, String, i32, DateTime<Utc>)> = sqlx::query_as(
        r#"
        SELECT id, number, name, platform, pending, last_seen_at
        FROM public.sync_device
        WHERE tenant_id = $1 AND user_id = $2 AND pending > 0 AND revoked_at IS NULL
        ORDER BY number
        "#,
    )
    .bind(tenant)
    .bind(session.operator_id)
    .fetch_all(&mut *conn)
    .await?;

    let pending_devices = devices
        .into_iter()
        .map(
            |(id, number, name, platform, pending, last_seen_at)| PendingDeviceView {
                id,
                number,
                name,
                platform,
                pending,
                last_seen_at,
            },
        )
        .collect();

    Ok(Json(CashSessionSummaryView {
        id: session.id,
        status: session.status,
        opening_amount: fmt_dec2(session.opening_amount),
        cash_sales: fmt_dec2(cash_sales),
        supplies: fmt_dec2(supplies),
        withdrawals: fmt_dec2(withdrawals),
        expected: fmt_dec2(expected),
        methods,
        pending_devices,
    }))
}

#[utoipa::path(
    post,
    path = "/v1/cash-sessions/{id}/close",
    tag = "CashSession",
    params(("id" = Uuid, Path)),
    request_body = CloseCashSessionInput,
    responses((status = 200, body = CashSessionView)),
    security(("Bearer" = []))
)]
pub async fn close_session(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CloseCashSessionInput>,
) -> AppResult<Json<CashSessionView>> {
    let mut errs = ValidationErrors::new();
    match input.closing_amount_declared {
        None => errs.add("closingAmountDeclared", "não deve ser nulo"),
        Some(v) if v < Decimal::ZERO => {
            errs.add("closingAmountDeclared", "deve ser maior ou igual a zero")
        }
        _ => {}
    }
    let notes = trim_opt(input.notes.as_deref());
    if let Some(ref n) = notes {
        if n.chars().count() > 5000 {
            errs.add("notes", "tamanho deve ser no máximo 5000");
        }
    }
    errs.check()?;

    let tenant = caller.allow("cash_sessions.close")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut session = lock_own_open_session(&mut tx, &caller, tenant, id).await?;
    let (_, _, _, expected, methods) = compute_summary(&mut *tx, tenant, &session).await?;

    let declared = scale2(input.closing_amount_declared.unwrap());
    let difference = scale2(declared - expected);
    let summary_json = serde_json::to_value(&methods).unwrap_or_else(|_| Value::Array(vec![]));

    if !difference.is_zero() {
        let (direction, label) = if difference > Decimal::ZERO {
            (CREDIT, "Sobra de caixa")
        } else {
            (DEBIT, "Falta de caixa")
        };
        let mut adj = NewTransaction::simple(
            session.financial_account_id,
            direction,
            difference.abs(),
            "cash_closing_adjustment",
            label,
        );
        adj.cash_session_id = Some(session.id);
        post_transaction(&mut tx, tenant, caller.user_id, now, adj).await?;
    }

    session.closing_amount_expected = Some(expected);
    session.closing_amount_declared = Some(declared);
    session.difference = Some(difference);
    session.closing_summary = Some(summary_json.clone());
    session.notes = notes.clone();
    session.status = "closed".to_string();
    session.closed_at = Some(now);
    session.updated_at = Some(now);

    sqlx::query(
        r#"
        UPDATE public.cash_session
        SET status = 'closed', closed_at = $3, closing_amount_declared = $4,
            closing_amount_expected = $5, difference = $6, closing_summary = $7,
            notes = $8, updated_at = $3, updated_by = $9
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(declared)
    .bind(expected)
    .bind(difference)
    .bind(&summary_json)
    .bind(&notes)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = CashSessionView::from(session);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_CASH_SESSION,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}
