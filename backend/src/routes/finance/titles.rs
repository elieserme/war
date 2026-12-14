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
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, next_document_number,
        record_audit,
    },
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, today_brt},
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::finance::service::{
    CREDIT, DEBIT, ENTITY_TITLE, InstallmentRow, NewTransaction, Settlement, TRANSACTION_COLUMNS,
    TitleRow, TitleView, TitleWithInstallments, TransactionRow, TransactionView, add_months,
    cancel_title_in_memory, find_title_of, fmt_dec2, load_title, lock_transaction,
    persist_title_and_installments, post_transaction, require_account, require_category,
    reverse_transaction, scale2, settle_in_title, split_by_term, term_installments,
};

const CASH_KINDS: &[&str] = &[
    "transfer",
    "cash_opening",
    "cash_withdrawal",
    "cash_supply",
    "cash_closing_adjustment",
];

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Titles
        .route("/v1/financial-titles", get(list_titles).post(create_title))
        .route("/v1/financial-titles/trash", get(trash_titles))
        .route(
            "/v1/financial-titles/{id}",
            get(get_title).put(update_title).delete(delete_title),
        )
        .route("/v1/financial-titles/{id}/cancel", post(cancel_title))
        .route("/v1/financial-titles/{id}/revisions", get(revisions_title))
        // Installments
        .route("/v1/financial-installments", get(list_installments))
        .route(
            "/v1/financial-installments/settle-batch",
            post(settle_installments_batch),
        )
        .route("/v1/financial-installments/{id}", get(get_installment))
        .route(
            "/v1/financial-installments/{id}/settle",
            post(settle_installment),
        )
        // Transactions
        .route(
            "/v1/financial-transactions",
            get(list_transactions).post(create_transaction),
        )
        .route("/v1/financial-transactions/{id}", get(get_transaction))
        .route(
            "/v1/financial-transactions/{id}/reverse",
            post(reverse_transaction_handler),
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

fn from_document_err(code: &str, source_type: &str) -> AppError {
    AppError::conflict(
        "source_document",
        format!("O título {code} é de um documento ({source_type}): mude o documento."),
    )
}

async fn require_exists(
    tx: &mut Transaction<'_, Postgres>,
    table: &str,
    tenant: &str,
    id: Option<Uuid>,
    field: &str,
    msg: &str,
) -> AppResult<()> {
    let Some(uid) = id else {
        return Ok(());
    };
    let sql = format!("SELECT EXISTS (SELECT 1 FROM public.{table} WHERE tenant_id = $1 AND id = $2)");
    let ok: bool = sqlx::query_scalar(&sql)
        .bind(tenant)
        .bind(uid)
        .fetch_one(&mut **tx)
        .await?;
    if !ok {
        return Err(AppError::invalid(field, msg));
    }
    Ok(())
}

// ============================================================================
// FINANCIAL TITLES
// ============================================================================

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TitleInstallmentInput {
    pub due_date: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub payment_method_id: Option<Uuid>,
    pub bar_code: Option<String>,
    pub pix_copy_paste: Option<String>,
}

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TitleRepeatInput {
    pub frequency: Option<String>,
    pub count: Option<i32>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TitleInput {
    pub kind: Option<String>,
    pub partner_id: Option<Uuid>,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    pub competence_date: Option<NaiveDate>,
    pub total_amount: Option<Decimal>,
    pub document_number: Option<String>,
    pub notes: Option<String>,
    pub payment_term_id: Option<Uuid>,
    pub first_due_date: Option<NaiveDate>,
    pub installments: Option<Vec<TitleInstallmentInput>>,
    pub repeat: Option<TitleRepeatInput>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct TitleQuery {
    pub q: Option<String>,
    pub kind: Option<String>,
    pub status: Option<String>,
    pub partner_id: Option<Uuid>,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub source_type: Option<String>,
    pub due_from: Option<NaiveDate>,
    pub due_to: Option<NaiveDate>,
    pub overdue: Option<bool>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CancelReasonInput {
    pub reason: Option<String>,
}

struct PreparedInstallment {
    due_date: NaiveDate,
    amount: Decimal,
    payment_method_id: Option<Uuid>,
    bar_code: Option<String>,
    pix_copy_paste: Option<String>,
}

struct RepeatPlan {
    frequency: String,
    count: i32,
}

impl RepeatPlan {
    fn shift(&self, date: NaiveDate, n: i32) -> NaiveDate {
        match self.frequency.as_str() {
            "weekly" => date + Duration::days(7 * (n as i64)),
            "yearly" => add_months(date, 12 * n),
            _ => add_months(date, n),
        }
    }

    fn metadata(&self, number: i32, first_title_id: Uuid) -> Value {
        json!({
            "frequency": self.frequency,
            "count": self.count,
            "number": number,
            "firstTitleId": first_title_id.to_string(),
        })
    }
}

struct PreparedTitle {
    kind: String,
    partner_id: Option<Uuid>,
    description: String,
    category_id: Uuid,
    cost_center_id: Option<Uuid>,
    store_id: Option<Uuid>,
    issue_date: NaiveDate,
    competence_date: NaiveDate,
    total_amount: Decimal,
    document_number: Option<String>,
    notes: Option<String>,
    installments: Vec<PreparedInstallment>,
    repeat: Option<RepeatPlan>,
}

async fn validate_and_prepare_title(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    input: &TitleInput,
    is_create: bool,
) -> AppResult<PreparedTitle> {
    let mut errs = ValidationErrors::new();
    let kind = trim_opt(input.kind.as_deref()).unwrap_or_default();
    if kind.is_empty() {
        errs.add("kind", "não deve ser nulo");
    } else if kind != "receivable" && kind != "payable" {
        errs.add("kind", "valor inválido");
    }
    let description = trim_opt(input.description.as_deref()).unwrap_or_default();
    if description.is_empty() {
        errs.add("description", "não deve estar em branco");
    } else if description.chars().count() > 255 {
        errs.add("description", "tamanho deve ser no máximo 255");
    }
    if input.category_id.is_none() {
        errs.add("categoryId", "não deve ser nulo");
    }
    match input.total_amount {
        None => errs.add("totalAmount", "não deve ser nulo"),
        Some(t) if t <= Decimal::ZERO => errs.add("totalAmount", "deve ser maior que zero"),
        _ => {}
    }
    let document_number = trim_opt(input.document_number.as_deref());
    if let Some(ref dn) = document_number {
        if dn.chars().count() > 60 {
            errs.add("documentNumber", "tamanho deve ser no máximo 60");
        }
    }
    let notes = trim_opt(input.notes.as_deref());
    if let Some(ref n) = notes {
        if n.chars().count() > 5000 {
            errs.add("notes", "tamanho deve ser no máximo 5000");
        }
    }
    if let Some(ref list) = input.installments {
        if list.len() > 48 {
            errs.add("installments", "tamanho deve ser no máximo 48");
        }
        for (i, item) in list.iter().enumerate() {
            if item.due_date.is_none() {
                errs.add(format!("installments[{i}].dueDate"), "não deve ser nulo");
            }
            match item.amount {
                None => errs.add(format!("installments[{i}].amount"), "não deve ser nulo"),
                Some(a) if a <= Decimal::ZERO => errs.add(
                    format!("installments[{i}].amount"),
                    "deve ser maior que zero",
                ),
                _ => {}
            }
            if let Some(ref bc) = item.bar_code {
                if bc.trim().chars().count() > 100 {
                    errs.add(
                        format!("installments[{i}].barCode"),
                        "tamanho deve ser no máximo 100",
                    );
                }
            }
            if let Some(ref px) = item.pix_copy_paste {
                if px.trim().chars().count() > 1000 {
                    errs.add(
                        format!("installments[{i}].pixCopyPaste"),
                        "tamanho deve ser no máximo 1000",
                    );
                }
            }
        }
    }
    errs.check()?;

    let repeat = if is_create {
        if let Some(ref r) = input.repeat {
            let freq = trim_opt(r.frequency.as_deref()).unwrap_or_default();
            if freq != "weekly" && freq != "monthly" && freq != "yearly" {
                return Err(AppError::invalid(
                    "repeat.frequency",
                    "Use weekly, monthly ou yearly.",
                ));
            }
            let count = r.count.unwrap_or(0);
            if !(2..=60).contains(&count) {
                return Err(AppError::invalid(
                    "repeat.count",
                    "Informe de 2 a 60 títulos.",
                ));
            }
            Some(RepeatPlan {
                frequency: freq,
                count,
            })
        } else {
            None
        }
    } else {
        None
    };

    let cat_kind = if kind == "receivable" {
        "income"
    } else {
        "expense"
    };
    let category_id =
        require_category(tx, tenant, input.category_id, Some(cat_kind), "categoryId").await?;
    require_exists(
        tx,
        "partner",
        tenant,
        input.partner_id,
        "partnerId",
        "Parceiro não encontrado.",
    )
    .await?;
    require_exists(
        tx,
        "cost_center",
        tenant,
        input.cost_center_id,
        "costCenterId",
        "Centro de custo não encontrado.",
    )
    .await?;
    require_exists(
        tx,
        "store",
        tenant,
        input.store_id,
        "storeId",
        "Loja não encontrada.",
    )
    .await?;

    let issue_date = input.issue_date.unwrap_or_else(today_brt);
    let competence_date = input.competence_date.unwrap_or(issue_date);
    let first_due = input.first_due_date.unwrap_or(issue_date);
    let total = scale2(input.total_amount.unwrap());

    let installments = if let Some(term_id) = input.payment_term_id {
        let Some(terms) = term_installments(tx, tenant, term_id).await? else {
            return Err(AppError::invalid(
                "paymentTermId",
                "Condição de pagamento não encontrada.",
            ));
        };
        let dues = split_by_term(total, &terms, first_due)?;
        dues.into_iter()
            .map(|d| PreparedInstallment {
                due_date: d.due_date,
                amount: scale2(d.amount),
                payment_method_id: None,
                bar_code: None,
                pix_copy_paste: None,
            })
            .collect()
    } else if let Some(ref list) = input.installments {
        if list.is_empty() {
            vec![PreparedInstallment {
                due_date: first_due,
                amount: total,
                payment_method_id: None,
                bar_code: None,
                pix_copy_paste: None,
            }]
        } else {
            let mut parsed: Vec<PreparedInstallment> = Vec::with_capacity(list.len());
            let mut sum = Decimal::ZERO;
            for item in list {
                let amount = scale2(item.amount.unwrap());
                sum += amount;
                parsed.push(PreparedInstallment {
                    due_date: item.due_date.unwrap(),
                    amount,
                    payment_method_id: item.payment_method_id,
                    bar_code: trim_opt(item.bar_code.as_deref()),
                    pix_copy_paste: trim_opt(item.pix_copy_paste.as_deref()),
                });
            }
            if sum != total {
                return Err(AppError::invalid(
                    "installments",
                    format!(
                        "A soma das parcelas ({}) deve ser igual ao total.",
                        sum.normalize()
                    ),
                ));
            }
            parsed.sort_by_key(|p| p.due_date);
            parsed
        }
    } else {
        vec![PreparedInstallment {
            due_date: first_due,
            amount: total,
            payment_method_id: None,
            bar_code: None,
            pix_copy_paste: None,
        }]
    };

    Ok(PreparedTitle {
        kind,
        partner_id: input.partner_id,
        description,
        category_id,
        cost_center_id: input.cost_center_id,
        store_id: input.store_id,
        issue_date,
        competence_date,
        total_amount: total,
        document_number,
        notes,
        installments,
        repeat,
    })
}

async fn insert_manual_title(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    id: Uuid,
    prep: &PreparedTitle,
    shift_n: i32,
    recurrence: Option<Value>,
) -> AppResult<TitleView> {
    let (number, code) = next_document_number(tx, tenant, "financial_title").await?;
    let (issue_date, competence_date) = match (&prep.repeat, shift_n) {
        (Some(plan), n) if n > 0 => (
            plan.shift(prep.issue_date, n),
            plan.shift(prep.competence_date, n),
        ),
        _ => (prep.issue_date, prep.competence_date),
    };

    sqlx::query(
        r#"
        INSERT INTO public.financial_title (
            tenant_id, id, number, code, kind, partner_id, description, category_id,
            cost_center_id, store_id, issue_date, competence_date, total_amount, paid_amount,
            status, document_number, source_type, source_id, notes, cancelled_at, cancel_reason,
            recurrence, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, $8,
            $9, $10, $11, $12, $13, 0,
            'open', $14, 'manual', NULL, $15, NULL, NULL,
            $16, $17, $18, $17, $18
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(&prep.kind)
    .bind(prep.partner_id)
    .bind(&prep.description)
    .bind(prep.category_id)
    .bind(prep.cost_center_id)
    .bind(prep.store_id)
    .bind(issue_date)
    .bind(competence_date)
    .bind(prep.total_amount)
    .bind(&prep.document_number)
    .bind(&prep.notes)
    .bind(&recurrence)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    let count = prep.installments.len() as i16;
    let mut inst_rows = Vec::with_capacity(prep.installments.len());
    for (idx, inst) in prep.installments.iter().enumerate() {
        let inst_id = new_id();
        let num = (idx + 1) as i16;
        let due_date = match (&prep.repeat, shift_n) {
            (Some(plan), n) if n > 0 => plan.shift(inst.due_date, n),
            _ => inst.due_date,
        };
        sqlx::query(
            r#"
            INSERT INTO public.financial_installment (
                tenant_id, id, title_id, installment_number, installments_count,
                due_date, amount, paid_amount, interest_amount, fine_amount,
                discount_amount, fee_amount, status, payment_method_id, paid_at,
                bar_code, pix_copy_paste, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5,
                $6, $7, 0, 0, 0,
                0, 0, 'open', $8, NULL,
                $9, $10, $11, $12, $11, $12
            )
            "#,
        )
        .bind(tenant)
        .bind(inst_id)
        .bind(id)
        .bind(num)
        .bind(count)
        .bind(due_date)
        .bind(inst.amount)
        .bind(inst.payment_method_id)
        .bind(&inst.bar_code)
        .bind(&inst.pix_copy_paste)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;

        inst_rows.push(InstallmentRow {
            id: inst_id,
            title_id: id,
            installment_number: num,
            installments_count: count,
            due_date,
            amount: inst.amount,
            paid_amount: Decimal::ZERO,
            interest_amount: Decimal::ZERO,
            fine_amount: Decimal::ZERO,
            discount_amount: Decimal::ZERO,
            fee_amount: Decimal::ZERO,
            status: "open".to_string(),
            payment_method_id: inst.payment_method_id,
            paid_at: None,
            bar_code: inst.bar_code.clone(),
            pix_copy_paste: inst.pix_copy_paste.clone(),
            created_at: Some(now),
            updated_at: Some(now),
        });
    }

    let twi = TitleWithInstallments {
        title: TitleRow {
            id,
            number,
            code,
            kind: prep.kind.clone(),
            partner_id: prep.partner_id,
            description: prep.description.clone(),
            category_id: prep.category_id,
            cost_center_id: prep.cost_center_id,
            store_id: prep.store_id,
            issue_date,
            competence_date,
            total_amount: prep.total_amount,
            paid_amount: Decimal::ZERO,
            status: "open".to_string(),
            document_number: prep.document_number.clone(),
            source_type: "manual".to_string(),
            source_id: None,
            notes: prep.notes.clone(),
            cancelled_at: None,
            cancel_reason: None,
            recurrence,
            created_at: Some(now),
            updated_at: Some(now),
        },
        installments: inst_rows,
    };
    let view = twi.to_view();
    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        ENTITY_TITLE,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    Ok(view)
}

#[utoipa::path(
    get,
    path = "/v1/financial-titles",
    tag = "FinancialTitle",
    params(TitleQuery),
    responses((status = 200, body = [TitleView])),
    security(("Bearer" = []))
)]
pub async fn list_titles(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<TitleQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_titles.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
            qb.push(" AND kind = ").push_bind(kind.clone());
        }
        if let Some(ref status) = trim_opt(q.status.as_deref()) {
            qb.push(" AND status = ").push_bind(status.clone());
        }
        if let Some(pid) = q.partner_id {
            qb.push(" AND partner_id = ").push_bind(pid);
        }
        if let Some(cid) = q.category_id {
            qb.push(" AND category_id = ").push_bind(cid);
        }
        if let Some(cc) = q.cost_center_id {
            qb.push(" AND cost_center_id = ").push_bind(cc);
        }
        if let Some(sid) = q.store_id {
            qb.push(" AND store_id = ").push_bind(sid);
        }
        if let Some(ref st) = trim_opt(q.source_type.as_deref()) {
            qb.push(" AND source_type = ").push_bind(st.clone());
        }
        if let Some(ref text) = trim_opt(q.q.as_deref()) {
            let pat = search_pattern(text);
            qb.push(" AND (unaccent(code) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(description) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(document_number,'')) ILIKE unaccent(")
                .push_bind(pat)
                .push(") ESCAPE '\\')");
        }
        let overdue = q.overdue.unwrap_or(false);
        if q.due_from.is_some() || q.due_to.is_some() || overdue {
            qb.push(
                " AND EXISTS (SELECT 1 FROM public.financial_installment i \
                 WHERE i.tenant_id = financial_title.tenant_id AND i.title_id = financial_title.id",
            );
            if let Some(from) = q.due_from {
                qb.push(" AND i.due_date >= ").push_bind(from);
            }
            if let Some(to) = q.due_to {
                qb.push(" AND i.due_date <= ").push_bind(to);
            }
            if overdue {
                qb.push(" AND i.due_date < ")
                    .push_bind(today_brt())
                    .push(" AND i.status IN ('open', 'partial')");
            }
            qb.push(")");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.financial_title WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        "SELECT id, number, code, kind, partner_id, description, category_id, cost_center_id, \
         store_id, issue_date, competence_date, total_amount, paid_amount, status, \
         document_number, source_type, source_id, notes, cancelled_at, cancel_reason, \
         recurrence, created_at, updated_at \
         FROM public.financial_title WHERE tenant_id = ",
    );
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let titles: Vec<TitleRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let title_ids: Vec<Uuid> = titles.iter().map(|t| t.id).collect();
    let mut inst_by_title: HashMap<Uuid, Vec<InstallmentRow>> = HashMap::new();
    if !title_ids.is_empty() {
        let insts: Vec<InstallmentRow> = sqlx::query_as(
            r#"
            SELECT id, title_id, installment_number, installments_count, due_date, amount,
                   paid_amount, interest_amount, fine_amount, discount_amount, fee_amount,
                   status, payment_method_id, paid_at, bar_code, pix_copy_paste, created_at, updated_at
            FROM public.financial_installment
            WHERE tenant_id = $1 AND title_id = ANY($2)
            ORDER BY installment_number, id
            "#,
        )
        .bind(tenant)
        .bind(&title_ids)
        .fetch_all(&state.db)
        .await?;
        for inst in insts {
            inst_by_title.entry(inst.title_id).or_default().push(inst);
        }
    }

    let items: Vec<TitleView> = titles
        .into_iter()
        .map(|t| {
            let insts = inst_by_title.remove(&t.id).unwrap_or_default();
            TitleView::from_parts(t, &insts)
        })
        .collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-titles").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-titles/{id}",
    tag = "FinancialTitle",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = TitleView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<TitleView>> {
    let tenant = caller.allow("financial_titles.read")?;
    let mut conn = state.db.acquire().await?;
    let Some(twi) = load_title(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    Ok(Json(twi.to_view()))
}

#[utoipa::path(
    post,
    path = "/v1/financial-titles",
    tag = "FinancialTitle",
    request_body = TitleInput,
    responses((status = 201, body = TitleView)),
    security(("Bearer" = []))
)]
pub async fn create_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<TitleInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_titles.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let prep = validate_and_prepare_title(&mut tx, tenant, &input, true).await?;
    let first_id = new_id();
    let first_rec = prep.repeat.as_ref().map(|p| p.metadata(1, first_id));
    let mut rev_id = None;

    let first_view = insert_manual_title(
        &mut tx,
        &mut rev_id,
        tenant,
        caller.user_id,
        now,
        first_id,
        &prep,
        0,
        first_rec,
    )
    .await?;

    if let Some(ref plan) = prep.repeat {
        for n in 1..plan.count {
            let next_id = new_id();
            let rec = Some(plan.metadata(n + 1, first_id));
            insert_manual_title(
                &mut tx,
                &mut rev_id,
                tenant,
                caller.user_id,
                now,
                next_id,
                &prep,
                n,
                rec,
            )
            .await?;
        }
    }

    tx.commit().await?;
    Ok(created_response(
        format!("/v1/financial-titles/{first_id}"),
        first_view,
    ))
}

#[utoipa::path(
    put,
    path = "/v1/financial-titles/{id}",
    tag = "FinancialTitle",
    params(("id" = Uuid, Path)),
    request_body = TitleInput,
    responses((status = 200, body = TitleView)),
    security(("Bearer" = []))
)]
pub async fn update_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<TitleInput>,
) -> AppResult<Json<TitleView>> {
    let tenant = caller.allow("financial_titles.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some(existing) = load_title(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if existing.title.status != "open" {
        return Err(AppError::conflict(
            "invalid_status",
            format!(
                "Só é possível alterar ou excluir registros em 'open' (atual: '{}').",
                existing.title.status
            ),
        ));
    }
    if existing.title.source_type != "manual" {
        return Err(from_document_err(
            &existing.title.code,
            &existing.title.source_type,
        ));
    }
    if existing
        .installments
        .iter()
        .any(|i| i.paid_amount > Decimal::ZERO)
    {
        return Err(AppError::conflict(
            "title_has_settlements",
            "O título tem baixas: estorne-as antes de alterar.",
        ));
    }

    let prep = validate_and_prepare_title(&mut tx, tenant, &input, false).await?;

    sqlx::query(
        r#"
        UPDATE public.financial_title
        SET kind = $3, partner_id = $4, description = $5, category_id = $6,
            cost_center_id = $7, store_id = $8, issue_date = $9, competence_date = $10,
            total_amount = $11, paid_amount = 0, document_number = $12, notes = $13,
            updated_at = $14, updated_by = $15
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&prep.kind)
    .bind(prep.partner_id)
    .bind(&prep.description)
    .bind(prep.category_id)
    .bind(prep.cost_center_id)
    .bind(prep.store_id)
    .bind(prep.issue_date)
    .bind(prep.competence_date)
    .bind(prep.total_amount)
    .bind(&prep.document_number)
    .bind(&prep.notes)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    sqlx::query("DELETE FROM public.financial_installment WHERE tenant_id = $1 AND title_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let count = prep.installments.len() as i16;
    let mut inst_rows = Vec::with_capacity(prep.installments.len());
    for (idx, inst) in prep.installments.iter().enumerate() {
        let inst_id = new_id();
        let num = (idx + 1) as i16;
        sqlx::query(
            r#"
            INSERT INTO public.financial_installment (
                tenant_id, id, title_id, installment_number, installments_count,
                due_date, amount, paid_amount, interest_amount, fine_amount,
                discount_amount, fee_amount, status, payment_method_id, paid_at,
                bar_code, pix_copy_paste, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5,
                $6, $7, 0, 0, 0,
                0, 0, 'open', $8, NULL,
                $9, $10, $11, $12, $11, $12
            )
            "#,
        )
        .bind(tenant)
        .bind(inst_id)
        .bind(id)
        .bind(num)
        .bind(count)
        .bind(inst.due_date)
        .bind(inst.amount)
        .bind(inst.payment_method_id)
        .bind(&inst.bar_code)
        .bind(&inst.pix_copy_paste)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;

        inst_rows.push(InstallmentRow {
            id: inst_id,
            title_id: id,
            installment_number: num,
            installments_count: count,
            due_date: inst.due_date,
            amount: inst.amount,
            paid_amount: Decimal::ZERO,
            interest_amount: Decimal::ZERO,
            fine_amount: Decimal::ZERO,
            discount_amount: Decimal::ZERO,
            fee_amount: Decimal::ZERO,
            status: "open".to_string(),
            payment_method_id: inst.payment_method_id,
            paid_at: None,
            bar_code: inst.bar_code.clone(),
            pix_copy_paste: inst.pix_copy_paste.clone(),
            created_at: Some(now),
            updated_at: Some(now),
        });
    }

    let twi = TitleWithInstallments {
        title: TitleRow {
            id,
            number: existing.title.number,
            code: existing.title.code,
            kind: prep.kind,
            partner_id: prep.partner_id,
            description: prep.description,
            category_id: prep.category_id,
            cost_center_id: prep.cost_center_id,
            store_id: prep.store_id,
            issue_date: prep.issue_date,
            competence_date: prep.competence_date,
            total_amount: prep.total_amount,
            paid_amount: Decimal::ZERO,
            status: "open".to_string(),
            document_number: prep.document_number,
            source_type: existing.title.source_type,
            source_id: existing.title.source_id,
            notes: prep.notes,
            cancelled_at: None,
            cancel_reason: None,
            recurrence: existing.title.recurrence,
            created_at: existing.title.created_at,
            updated_at: Some(now),
        },
        installments: inst_rows,
    };
    let view = twi.to_view();
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_TITLE,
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
    path = "/v1/financial-titles/{id}",
    tag = "FinancialTitle",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("financial_titles.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some(existing) = load_title(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if existing.title.source_type != "manual" {
        return Err(from_document_err(
            &existing.title.code,
            &existing.title.source_type,
        ));
    }
    if existing.title.status != "open" {
        return Err(AppError::conflict(
            "invalid_status",
            format!(
                "Só é possível alterar ou excluir registros em 'open' (atual: '{}').",
                existing.title.status
            ),
        ));
    }
    if existing
        .installments
        .iter()
        .any(|i| i.paid_amount > Decimal::ZERO)
    {
        return Err(AppError::conflict(
            "title_has_settlements",
            "O título tem baixas: estorne-as antes de excluir.",
        ));
    }
    let snap = serde_json::to_value(existing.to_view()).unwrap_or_default();
    sqlx::query("DELETE FROM public.financial_installment WHERE tenant_id = $1 AND title_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.financial_title WHERE tenant_id = $1 AND id = $2")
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
        ENTITY_TITLE,
        id,
        REV_DEL,
        &snap,
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    post,
    path = "/v1/financial-titles/{id}/cancel",
    tag = "FinancialTitle",
    params(("id" = Uuid, Path)),
    request_body = CancelReasonInput,
    responses((status = 200, body = TitleView)),
    security(("Bearer" = []))
)]
pub async fn cancel_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CancelReasonInput>,
) -> AppResult<Json<TitleView>> {
    let reason = trim_opt(input.reason.as_deref()).unwrap_or_default();
    let mut errs = ValidationErrors::new();
    if reason.is_empty() {
        errs.add("reason", "não deve estar em branco");
    } else if reason.chars().count() > 1000 {
        errs.add("reason", "tamanho deve ser no máximo 1000");
    }
    errs.check()?;

    let tenant = caller.allow("financial_titles.cancel")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some(mut twi) = load_title(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if twi.title.status == "cancelled" {
        return Err(AppError::conflict(
            "invalid_status",
            "Não é possível cancelar com status 'cancelled'.",
        ));
    }
    if twi.title.source_type != "manual" {
        return Err(from_document_err(&twi.title.code, &twi.title.source_type));
    }
    cancel_title_in_memory(&mut twi, Some(reason), now)?;
    let mut rev_id = None;
    persist_title_and_installments(&mut tx, &mut rev_id, tenant, caller.user_id, now, &mut twi)
        .await?;
    tx.commit().await?;
    Ok(Json(twi.to_view()))
}

#[utoipa::path(
    get,
    path = "/v1/financial-titles/trash",
    tag = "FinancialTitle",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_titles(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_titles.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_TITLE, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-titles/trash").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-titles/{id}/revisions",
    tag = "FinancialTitle",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_title(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("financial_titles.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_TITLE, id).await?;
    Ok(Json(list))
}

// ============================================================================
// FINANCIAL INSTALLMENTS (AGENDA & SETTLEMENTS)
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct AgendaRow {
    id: Uuid,
    title_id: Uuid,
    title_code: String,
    kind: String,
    description: String,
    partner_id: Option<Uuid>,
    partner_name: Option<String>,
    category_id: Uuid,
    installment_number: i16,
    installments_count: i16,
    due_date: NaiveDate,
    amount: Decimal,
    paid_amount: Decimal,
    status: String,
    paid_at: Option<NaiveDate>,
    payment_method_id: Option<Uuid>,
    source_type: String,
    source_id: Option<Uuid>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InstallmentAgendaView {
    pub id: Uuid,
    pub title_id: Uuid,
    pub title_code: String,
    pub kind: String,
    pub description: String,
    pub partner_id: Option<Uuid>,
    pub partner_name: Option<String>,
    pub category_id: Uuid,
    pub installment_number: i16,
    pub installments_count: i16,
    pub due_date: NaiveDate,
    pub amount: String,
    pub paid_amount: String,
    pub remaining: String,
    pub status: String,
    pub overdue: bool,
    pub paid_at: Option<NaiveDate>,
    pub payment_method_id: Option<Uuid>,
    pub source_type: String,
    pub source_id: Option<Uuid>,
}

impl From<AgendaRow> for InstallmentAgendaView {
    fn from(r: AgendaRow) -> Self {
        let open = r.status == "open" || r.status == "partial";
        let overdue = open && r.due_date < today_brt();
        Self {
            id: r.id,
            title_id: r.title_id,
            title_code: r.title_code,
            kind: r.kind,
            description: r.description,
            partner_id: r.partner_id,
            partner_name: r.partner_name,
            category_id: r.category_id,
            installment_number: r.installment_number,
            installments_count: r.installments_count,
            due_date: r.due_date,
            amount: fmt_dec2(r.amount),
            paid_amount: fmt_dec2(r.paid_amount),
            remaining: fmt_dec2(r.amount - r.paid_amount),
            status: r.status,
            overdue,
            paid_at: r.paid_at,
            payment_method_id: r.payment_method_id,
            source_type: r.source_type,
            source_id: r.source_id,
        }
    }
}

const AGENDA_SELECT: &str = "SELECT i.id, t.id AS title_id, t.code AS title_code, t.kind, t.description, \
    t.partner_id, p.name AS partner_name, t.category_id, i.installment_number, i.installments_count, \
    i.due_date, i.amount, i.paid_amount, i.status, i.paid_at, i.payment_method_id, t.source_type, t.source_id";

const AGENDA_FROM: &str = " FROM public.financial_installment i \
    JOIN public.financial_title t ON t.tenant_id = i.tenant_id AND t.id = i.title_id \
    LEFT JOIN public.partner p ON p.tenant_id = t.tenant_id AND p.id = t.partner_id \
    WHERE i.tenant_id = ";

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct InstallmentQuery {
    pub q: Option<String>,
    pub kind: Option<String>,
    pub status: Option<String>,
    pub source_type: Option<String>,
    pub partner_id: Option<Uuid>,
    pub category_id: Option<Uuid>,
    pub due_from: Option<NaiveDate>,
    pub due_to: Option<NaiveDate>,
    pub overdue: Option<bool>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SettleInput {
    pub account_id: Option<Uuid>,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SettleBatchItemInput {
    pub installment_id: Option<Uuid>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SettleBatchInput {
    pub account_id: Option<Uuid>,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub items: Option<Vec<SettleBatchItemInput>>,
}

fn check_settle_amounts(
    errs: &mut ValidationErrors,
    prefix: &str,
    amount: Option<Decimal>,
    interest: Option<Decimal>,
    fine: Option<Decimal>,
    discount: Option<Decimal>,
) {
    if let Some(a) = amount {
        if a <= Decimal::ZERO {
            errs.add(format!("{prefix}amount"), "deve ser maior que zero");
        }
    }
    for (name, val) in [("interest", interest), ("fine", fine), ("discount", discount)] {
        if let Some(v) = val {
            if v < Decimal::ZERO {
                errs.add(format!("{prefix}{name}"), "deve ser maior ou igual a zero");
            }
        }
    }
}

async fn load_agenda_one(
    pool: &sqlx::PgPool,
    tenant: &str,
    id: Uuid,
) -> AppResult<InstallmentAgendaView> {
    let sql = format!("{AGENDA_SELECT}{AGENDA_FROM}$1 AND i.id = $2");
    let row: Option<AgendaRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(pool)
        .await?;
    Ok(row.ok_or_else(AppError::not_found)?.into())
}

#[utoipa::path(
    get,
    path = "/v1/financial-installments",
    tag = "FinancialInstallment",
    params(InstallmentQuery),
    responses((status = 200, body = [InstallmentAgendaView])),
    security(("Bearer" = []))
)]
pub async fn list_installments(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<InstallmentQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_titles.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
            qb.push(" AND t.kind = ").push_bind(kind.clone());
        }
        if let Some(ref status) = trim_opt(q.status.as_deref()) {
            qb.push(" AND i.status = ").push_bind(status.clone());
        }
        if let Some(ref st) = trim_opt(q.source_type.as_deref()) {
            qb.push(" AND t.source_type = ").push_bind(st.clone());
        }
        if let Some(pid) = q.partner_id {
            qb.push(" AND t.partner_id = ").push_bind(pid);
        }
        if let Some(cid) = q.category_id {
            qb.push(" AND t.category_id = ").push_bind(cid);
        }
        if let Some(from) = q.due_from {
            qb.push(" AND i.due_date >= ").push_bind(from);
        }
        if let Some(to) = q.due_to {
            qb.push(" AND i.due_date <= ").push_bind(to);
        }
        if let Some(ref text) = trim_opt(q.q.as_deref()) {
            let pat = search_pattern(text);
            qb.push(" AND (unaccent(t.code) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(t.description) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(p.name,'')) ILIKE unaccent(")
                .push_bind(pat)
                .push(") ESCAPE '\\')");
        }
        if q.overdue.unwrap_or(false) {
            qb.push(" AND i.due_date < ")
                .push_bind(today_brt())
                .push(" AND i.status IN ('open', 'partial')");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new(format!("SELECT COUNT(*){AGENDA_FROM}"));
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> =
        QueryBuilder::new(format!("{AGENDA_SELECT}{AGENDA_FROM}"));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY i.due_date, t.number, i.installment_number LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let rows: Vec<AgendaRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<InstallmentAgendaView> = rows.into_iter().map(Into::into).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-installments").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-installments/{id}",
    tag = "FinancialInstallment",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = InstallmentAgendaView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_installment(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InstallmentAgendaView>> {
    let tenant = caller.allow("financial_titles.read")?;
    Ok(Json(load_agenda_one(&state.db, tenant, id).await?))
}

async fn settle_installment_tx(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    inst_id: Uuid,
    s: &Settlement,
    field: &str,
) -> AppResult<()> {
    let Some((mut twi, at)) = find_title_of(tx, tenant, inst_id).await? else {
        return if field.is_empty() {
            Err(AppError::not_found())
        } else {
            Err(AppError::invalid(
                format!("{field}installmentId"),
                "Parcela não encontrada.",
            ))
        };
    };
    require_exists(
        tx,
        "payment_method",
        tenant,
        s.payment_method_id,
        &format!("{field}paymentMethodId"),
        "Forma de pagamento não encontrada.",
    )
    .await?;
    settle_in_title(tx, tenant, actor, now, &mut twi, at, s, field).await?;
    persist_title_and_installments(tx, rev_id, tenant, actor, now, &mut twi).await
}

#[utoipa::path(
    post,
    path = "/v1/financial-installments/{id}/settle",
    tag = "FinancialInstallment",
    params(("id" = Uuid, Path)),
    request_body = SettleInput,
    responses((status = 200, body = InstallmentAgendaView)),
    security(("Bearer" = []))
)]
pub async fn settle_installment(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<SettleInput>,
) -> AppResult<Json<InstallmentAgendaView>> {
    let mut errs = ValidationErrors::new();
    if input.account_id.is_none() {
        errs.add("accountId", "não deve ser nulo");
    }
    check_settle_amounts(
        &mut errs,
        "",
        input.amount,
        input.interest,
        input.fine,
        input.discount,
    );
    errs.check()?;

    let tenant = caller.allow("financial_titles.settle")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let s = Settlement {
        account_id: input.account_id,
        payment_method_id: input.payment_method_id,
        cash_session_id: None,
        paid_at: input.paid_at,
        amount: input.amount,
        interest: input.interest,
        fine: input.fine,
        discount: input.discount,
    };
    let mut rev_id = None;
    settle_installment_tx(&mut tx, &mut rev_id, tenant, caller.user_id, now, id, &s, "").await?;
    tx.commit().await?;
    Ok(Json(load_agenda_one(&state.db, tenant, id).await?))
}

#[utoipa::path(
    post,
    path = "/v1/financial-installments/settle-batch",
    tag = "FinancialInstallment",
    request_body = SettleBatchInput,
    responses((status = 200, body = [InstallmentAgendaView])),
    security(("Bearer" = []))
)]
pub async fn settle_installments_batch(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<SettleBatchInput>,
) -> AppResult<Json<Vec<InstallmentAgendaView>>> {
    let mut errs = ValidationErrors::new();
    if input.account_id.is_none() {
        errs.add("accountId", "não deve ser nulo");
    }
    match input.items.as_ref() {
        None => errs.add("items", "não deve estar vazio"),
        Some(list) if list.is_empty() => errs.add("items", "não deve estar vazio"),
        Some(list) if list.len() > 200 => errs.add("items", "tamanho deve ser entre 0 e 200"),
        Some(list) => {
            for (i, item) in list.iter().enumerate() {
                let prefix = format!("items[{i}].");
                if item.installment_id.is_none() {
                    errs.add(format!("{prefix}installmentId"), "não deve ser nulo");
                }
                check_settle_amounts(
                    &mut errs,
                    &prefix,
                    item.amount,
                    item.interest,
                    item.fine,
                    item.discount,
                );
            }
        }
    }
    errs.check()?;

    let tenant = caller.allow("financial_titles.settle")?;
    let items = input.items.unwrap();
    let inst_ids: Vec<Uuid> = items.iter().map(|i| i.installment_id.unwrap()).collect();

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    // Pre-lock affected financial_title rows in deterministic id order before any financial_account lock.
    let _: Vec<Uuid> = sqlx::query_scalar(
        r#"
        SELECT id FROM public.financial_title
        WHERE tenant_id = $1 AND id IN (
            SELECT DISTINCT title_id FROM public.financial_installment
            WHERE tenant_id = $1 AND id = ANY($2)
        )
        ORDER BY id FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(&inst_ids)
    .fetch_all(&mut *tx)
    .await?;

    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|&i| items[i].installment_id.unwrap());

    let mut rev_id = None;
    for i in order {
        let item = &items[i];
        let s = Settlement {
            account_id: input.account_id,
            payment_method_id: input.payment_method_id,
            cash_session_id: None,
            paid_at: input.paid_at,
            amount: item.amount,
            interest: item.interest,
            fine: item.fine,
            discount: item.discount,
        };
        settle_installment_tx(
            &mut tx,
            &mut rev_id,
            tenant,
            caller.user_id,
            now,
            item.installment_id.unwrap(),
            &s,
            &format!("items[{i}]."),
        )
        .await?;
    }
    tx.commit().await?;

    let sql = format!("{AGENDA_SELECT}{AGENDA_FROM}$1 AND i.id = ANY($2)");
    let rows: Vec<AgendaRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(&inst_ids)
        .fetch_all(&state.db)
        .await?;
    let mut by_id: HashMap<Uuid, InstallmentAgendaView> = rows
        .into_iter()
        .map(|r| (r.id, InstallmentAgendaView::from(r)))
        .collect();

    let mut out = Vec::with_capacity(inst_ids.len());
    for id in inst_ids {
        let Some(view) = by_id.remove(&id) else {
            return Err(AppError::not_found());
        };
        out.push(view);
    }
    Ok(Json(out))
}

// ============================================================================
// FINANCIAL TRANSACTIONS
// ============================================================================

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct TransactionQuery {
    pub account_id: Option<Uuid>,
    pub category_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub direction: Option<String>,
    pub kind: Option<String>,
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransactionCreateInput {
    pub account_id: Option<Uuid>,
    pub direction: Option<String>,
    pub amount: Option<Decimal>,
    pub transaction_date: Option<NaiveDate>,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub partner_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, Default, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReverseTransactionInput {
    pub description: Option<String>,
}

#[utoipa::path(
    get,
    path = "/v1/financial-transactions",
    tag = "FinancialTransaction",
    params(TransactionQuery),
    responses((status = 200, body = [TransactionView])),
    security(("Bearer" = []))
)]
pub async fn list_transactions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<TransactionQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("financial_transactions.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(aid) = q.account_id {
            qb.push(" AND account_id = ").push_bind(aid);
        }
        if let Some(cid) = q.category_id {
            qb.push(" AND category_id = ").push_bind(cid);
        }
        if let Some(csid) = q.cash_session_id {
            qb.push(" AND cash_session_id = ").push_bind(csid);
        }
        if let Some(ref dir) = trim_opt(q.direction.as_deref()) {
            qb.push(" AND direction = ").push_bind(dir.clone());
        }
        if let Some(ref kind) = trim_opt(q.kind.as_deref()) {
            qb.push(" AND kind = ").push_bind(kind.clone());
        }
        if let Some(from) = q.date_from {
            qb.push(" AND transaction_date >= ").push_bind(from);
        }
        if let Some(to) = q.date_to {
            qb.push(" AND transaction_date <= ").push_bind(to);
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.financial_transaction WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {TRANSACTION_COLUMNS} FROM public.financial_transaction WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY transaction_date DESC, id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let rows: Vec<TransactionRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let items: Vec<TransactionView> = rows.into_iter().map(Into::into).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/financial-transactions").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/financial-transactions/{id}",
    tag = "FinancialTransaction",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = TransactionView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_transaction(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<TransactionView>> {
    let tenant = caller.allow("financial_transactions.read")?;
    let sql = format!(
        "SELECT {TRANSACTION_COLUMNS} FROM public.financial_transaction WHERE tenant_id = $1 AND id = $2"
    );
    let row: Option<TransactionRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?;
    Ok(Json(row.ok_or_else(AppError::not_found)?.into()))
}

#[utoipa::path(
    post,
    path = "/v1/financial-transactions",
    tag = "FinancialTransaction",
    request_body = TransactionCreateInput,
    responses((status = 201, body = TransactionView)),
    security(("Bearer" = []))
)]
pub async fn create_transaction(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<TransactionCreateInput>,
) -> AppResult<Response> {
    let mut errs = ValidationErrors::new();
    if input.account_id.is_none() {
        errs.add("accountId", "não deve ser nulo");
    }
    let direction = trim_opt(input.direction.as_deref()).unwrap_or_default();
    if direction.is_empty() {
        errs.add("direction", "não deve ser nulo");
    } else if direction != CREDIT && direction != DEBIT {
        errs.add("direction", "valor inválido");
    }
    match input.amount {
        None => errs.add("amount", "não deve ser nulo"),
        Some(a) if a <= Decimal::ZERO => errs.add("amount", "deve ser maior que zero"),
        _ => {}
    }
    let description = trim_opt(input.description.as_deref()).unwrap_or_default();
    if description.is_empty() {
        errs.add("description", "não deve estar em branco");
    } else if description.chars().count() > 255 {
        errs.add("description", "tamanho deve ser no máximo 255");
    }
    if input.category_id.is_none() {
        errs.add("categoryId", "não deve ser nulo");
    }
    errs.check()?;

    let tenant = caller.allow("financial_transactions.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let account_id = require_account(&mut tx, tenant, input.account_id, "accountId").await?;
    let cat_kind = if direction == CREDIT {
        "income"
    } else {
        "expense"
    };
    let category_id =
        require_category(&mut tx, tenant, input.category_id, Some(cat_kind), "categoryId").await?;
    require_exists(
        &mut tx,
        "cost_center",
        tenant,
        input.cost_center_id,
        "costCenterId",
        "Centro de custo não encontrado.",
    )
    .await?;
    require_exists(
        &mut tx,
        "partner",
        tenant,
        input.partner_id,
        "partnerId",
        "Parceiro não encontrado.",
    )
    .await?;

    if let Some(d) = input.transaction_date {
        if d > today_brt() {
            return Err(AppError::invalid(
                "transactionDate",
                "A data não pode ser futura.",
            ));
        }
    }

    let mut nt = NewTransaction::simple(
        account_id,
        &direction,
        input.amount.unwrap(),
        "manual",
        description,
    );
    nt.transaction_date = input.transaction_date;
    nt.category_id = Some(category_id);
    nt.cost_center_id = input.cost_center_id;
    nt.partner_id = input.partner_id;

    let posted = post_transaction(&mut tx, tenant, caller.user_id, now, nt).await?;
    tx.commit().await?;
    let id = posted.id;
    Ok(created_response(
        format!("/v1/financial-transactions/{id}"),
        TransactionView::from(posted),
    ))
}

#[utoipa::path(
    post,
    path = "/v1/financial-transactions/{id}/reverse",
    tag = "FinancialTransaction",
    params(("id" = Uuid, Path)),
    request_body = Option<ReverseTransactionInput>,
    responses((status = 200, body = TransactionView)),
    security(("Bearer" = []))
)]
pub async fn reverse_transaction_handler(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    body: Option<Json<ReverseTransactionInput>>,
) -> AppResult<Json<TransactionView>> {
    let desc = body
        .and_then(|Json(b)| trim_opt(b.description.as_deref()))
        .unwrap_or_default();
    if desc.chars().count() > 255 {
        return Err(AppError::invalid(
            "description",
            "tamanho deve ser no máximo 255",
        ));
    }

    let tenant = caller.allow("financial_transactions.reverse")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some(original) = lock_transaction(&mut tx, tenant, id).await? else {
        return Err(AppError::not_found());
    };
    if CASH_KINDS.contains(&original.kind.as_str()) {
        let msg = if original.kind == "transfer" {
            "Exclua a transferência para estorná-la."
        } else {
            "Lançamentos do caixa não são estornados aqui."
        };
        return Err(AppError::conflict("not_reversible", msg));
    }
    let mut rev_id = None;
    let reversal =
        reverse_transaction(&mut tx, &mut rev_id, tenant, caller.user_id, now, &original, &desc)
            .await?;
    tx.commit().await?;
    Ok(Json(TransactionView::from(reversal)))
}
