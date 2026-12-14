use chrono::{DateTime, Datelike, Duration, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::{FromRow, PgConnection, Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::core::{
    audit::{REV_ADD, REV_MOD, next_document_number, record_audit},
    error::{AppError, AppResult},
    ids::{new_id, today_brt},
};

pub const ENTITY_TITLE: &str = "FinancialTitle";

pub const SALES_CATEGORY: &str = "1.01";
pub const SERVICES_CATEGORY: &str = "1.02";
pub const PURCHASES_CATEGORY: &str = "2.01";
pub const CARD_FEES_CATEGORY: &str = "2.11";

pub const CREDIT: &str = "credit";
pub const DEBIT: &str = "debit";

pub fn fmt_dec2(v: Decimal) -> String {
    format!("{:.2}", v.round_dp(2))
}

pub fn fmt_dec2_opt(v: Option<Decimal>) -> Option<String> {
    v.map(fmt_dec2)
}

pub fn scale2(v: Decimal) -> Decimal {
    v.round_dp(2)
}

#[derive(Debug, Clone)]
pub struct Due {
    pub due_date: NaiveDate,
    pub amount: Decimal,
}

#[derive(Debug, Clone, Default)]
pub struct Settlement {
    pub account_id: Option<Uuid>,
    pub payment_method_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

#[derive(Debug, Clone)]
pub struct NewTransaction {
    pub account_id: Uuid,
    pub direction: String,
    pub amount: Decimal,
    pub transaction_date: Option<NaiveDate>,
    pub description: String,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub partner_id: Option<Uuid>,
    pub installment_id: Option<Uuid>,
    pub principal_amount: Option<Decimal>,
    pub interest_amount: Option<Decimal>,
    pub fine_amount: Option<Decimal>,
    pub discount_amount: Option<Decimal>,
    pub transfer_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub kind: String,
    pub reversal_of: Option<Uuid>,
}

impl NewTransaction {
    pub fn simple(
        account_id: Uuid,
        direction: &str,
        amount: Decimal,
        kind: &str,
        description: impl Into<String>,
    ) -> Self {
        Self {
            account_id,
            direction: direction.to_string(),
            amount,
            transaction_date: None,
            description: description.into(),
            category_id: None,
            cost_center_id: None,
            partner_id: None,
            installment_id: None,
            principal_amount: None,
            interest_amount: None,
            fine_amount: None,
            discount_amount: None,
            transfer_id: None,
            cash_session_id: None,
            kind: kind.to_string(),
            reversal_of: None,
        }
    }
}

#[derive(Debug, Clone, FromRow)]
pub struct TransactionRow {
    pub id: Uuid,
    pub created_at: DateTime<Utc>,
    pub created_by: Option<Uuid>,
    pub account_id: Uuid,
    pub direction: String,
    pub amount: Decimal,
    pub transaction_date: NaiveDate,
    pub description: String,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub partner_id: Option<Uuid>,
    pub installment_id: Option<Uuid>,
    pub principal_amount: Option<Decimal>,
    pub interest_amount: Option<Decimal>,
    pub fine_amount: Option<Decimal>,
    pub discount_amount: Option<Decimal>,
    pub transfer_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub kind: String,
    pub reversal_of: Option<Uuid>,
    pub reversed_at: Option<DateTime<Utc>>,
    pub reconciled: bool,
    pub balance_after: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransactionView {
    pub id: Uuid,
    pub created_at: DateTime<Utc>,
    pub created_by: Option<Uuid>,
    pub account_id: Uuid,
    pub direction: String,
    pub amount: String,
    pub transaction_date: NaiveDate,
    pub description: String,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub partner_id: Option<Uuid>,
    pub installment_id: Option<Uuid>,
    pub principal_amount: Option<String>,
    pub interest_amount: Option<String>,
    pub fine_amount: Option<String>,
    pub discount_amount: Option<String>,
    pub transfer_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub kind: String,
    pub reversal_of: Option<Uuid>,
    pub reversed_at: Option<DateTime<Utc>>,
    pub reconciled: bool,
    pub balance_after: String,
}

impl From<TransactionRow> for TransactionView {
    fn from(t: TransactionRow) -> Self {
        Self {
            id: t.id,
            created_at: t.created_at,
            created_by: t.created_by,
            account_id: t.account_id,
            direction: t.direction,
            amount: fmt_dec2(t.amount),
            transaction_date: t.transaction_date,
            description: t.description,
            category_id: t.category_id,
            cost_center_id: t.cost_center_id,
            partner_id: t.partner_id,
            installment_id: t.installment_id,
            principal_amount: fmt_dec2_opt(t.principal_amount),
            interest_amount: fmt_dec2_opt(t.interest_amount),
            fine_amount: fmt_dec2_opt(t.fine_amount),
            discount_amount: fmt_dec2_opt(t.discount_amount),
            transfer_id: t.transfer_id,
            cash_session_id: t.cash_session_id,
            kind: t.kind,
            reversal_of: t.reversal_of,
            reversed_at: t.reversed_at,
            reconciled: t.reconciled,
            balance_after: fmt_dec2(t.balance_after),
        }
    }
}

pub const TRANSACTION_COLUMNS: &str = "id, created_at, created_by, account_id, direction, amount, transaction_date, description, \
    category_id, cost_center_id, partner_id, installment_id, principal_amount, interest_amount, fine_amount, \
    discount_amount, transfer_id, cash_session_id, kind, reversal_of, reversed_at, reconciled, balance_after";

#[derive(Debug, Clone, FromRow)]
pub struct TitleRow {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub kind: String,
    pub partner_id: Option<Uuid>,
    pub description: String,
    pub category_id: Uuid,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub issue_date: NaiveDate,
    pub competence_date: NaiveDate,
    pub total_amount: Decimal,
    pub paid_amount: Decimal,
    pub status: String,
    pub document_number: Option<String>,
    pub source_type: String,
    pub source_id: Option<Uuid>,
    pub notes: Option<String>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub recurrence: Option<Value>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
pub struct InstallmentRow {
    pub id: Uuid,
    pub title_id: Uuid,
    pub installment_number: i16,
    pub installments_count: i16,
    pub due_date: NaiveDate,
    pub amount: Decimal,
    pub paid_amount: Decimal,
    pub interest_amount: Decimal,
    pub fine_amount: Decimal,
    pub discount_amount: Decimal,
    pub fee_amount: Decimal,
    pub status: String,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub bar_code: Option<String>,
    pub pix_copy_paste: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TitleInstallmentView {
    pub id: Uuid,
    pub installment_number: i16,
    pub installments_count: i16,
    pub due_date: NaiveDate,
    pub amount: String,
    pub paid_amount: String,
    pub interest_amount: String,
    pub fine_amount: String,
    pub discount_amount: String,
    pub fee_amount: String,
    pub status: String,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub bar_code: Option<String>,
    pub pix_copy_paste: Option<String>,
    pub remaining: String,
    pub overdue: bool,
}

impl From<&InstallmentRow> for TitleInstallmentView {
    fn from(r: &InstallmentRow) -> Self {
        let open = r.status == "open" || r.status == "partial";
        let overdue = open && r.due_date < today_brt();
        Self {
            id: r.id,
            installment_number: r.installment_number,
            installments_count: r.installments_count,
            due_date: r.due_date,
            amount: fmt_dec2(r.amount),
            paid_amount: fmt_dec2(r.paid_amount),
            interest_amount: fmt_dec2(r.interest_amount),
            fine_amount: fmt_dec2(r.fine_amount),
            discount_amount: fmt_dec2(r.discount_amount),
            fee_amount: fmt_dec2(r.fee_amount),
            status: r.status.clone(),
            payment_method_id: r.payment_method_id,
            paid_at: r.paid_at,
            bar_code: r.bar_code.clone(),
            pix_copy_paste: r.pix_copy_paste.clone(),
            remaining: fmt_dec2(r.amount - r.paid_amount),
            overdue,
        }
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TitleView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub kind: String,
    pub partner_id: Option<Uuid>,
    pub description: String,
    pub category_id: Uuid,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub issue_date: NaiveDate,
    pub competence_date: NaiveDate,
    pub total_amount: String,
    pub paid_amount: String,
    pub status: String,
    pub document_number: Option<String>,
    pub source_type: String,
    pub source_id: Option<Uuid>,
    pub notes: Option<String>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub recurrence: Option<Value>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
    pub installments: Vec<TitleInstallmentView>,
}

impl TitleView {
    pub fn from_parts(t: TitleRow, insts: &[InstallmentRow]) -> Self {
        Self {
            id: t.id,
            number: t.number,
            code: t.code,
            kind: t.kind,
            partner_id: t.partner_id,
            description: t.description,
            category_id: t.category_id,
            cost_center_id: t.cost_center_id,
            store_id: t.store_id,
            issue_date: t.issue_date,
            competence_date: t.competence_date,
            total_amount: fmt_dec2(t.total_amount),
            paid_amount: fmt_dec2(t.paid_amount),
            status: t.status,
            document_number: t.document_number,
            source_type: t.source_type,
            source_id: t.source_id,
            notes: t.notes,
            cancelled_at: t.cancelled_at,
            cancel_reason: t.cancel_reason,
            recurrence: t.recurrence,
            created_at: t.created_at,
            updated_at: t.updated_at,
            installments: insts.iter().map(TitleInstallmentView::from).collect(),
        }
    }
}

pub struct TitleWithInstallments {
    pub title: TitleRow,
    pub installments: Vec<InstallmentRow>,
}

impl TitleWithInstallments {
    pub fn to_view(&self) -> TitleView {
        TitleView::from_parts(self.title.clone(), &self.installments)
    }

    pub fn refresh(&mut self) {
        let mut paid = Decimal::ZERO;
        let mut all = true;
        let mut any = false;
        for row in &self.installments {
            paid += row.paid_amount;
            all = all && row.status == "paid";
            any = any || row.paid_amount > Decimal::ZERO;
        }
        self.title.paid_amount = scale2(paid);
        if self.title.status == "cancelled" {
            return;
        }
        self.title.status = if all && !self.installments.is_empty() {
            "paid".to_string()
        } else if any {
            "partial".to_string()
        } else {
            "open".to_string()
        };
    }
}

pub async fn require_account(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Option<Uuid>,
    field: &str,
) -> AppResult<Uuid> {
    let Some(aid) = id else {
        return Err(AppError::invalid(field, "Conta financeira não encontrada."));
    };
    let active: Option<bool> = sqlx::query_scalar(
        "SELECT active FROM public.financial_account WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(aid)
    .fetch_optional(&mut **tx)
    .await?;
    match active {
        None => Err(AppError::invalid(field, "Conta financeira não encontrada.")),
        Some(false) => Err(AppError::invalid(field, "A conta financeira está inativa.")),
        Some(true) => Ok(aid),
    }
}

pub async fn require_category(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Option<Uuid>,
    expected_kind: Option<&str>,
    field: &str,
) -> AppResult<Uuid> {
    let Some(cid) = id else {
        return Err(AppError::invalid(field, "Categoria financeira não encontrada."));
    };
    let kind: Option<String> = sqlx::query_scalar(
        "SELECT kind FROM public.financial_category WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(cid)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(found_kind) = kind else {
        return Err(AppError::invalid(field, "Categoria financeira não encontrada."));
    };
    if let Some(exp) = expected_kind {
        if found_kind != exp {
            let msg = if exp == "income" {
                "Informe uma categoria de receita."
            } else {
                "Informe uma categoria de despesa."
            };
            return Err(AppError::invalid(field, msg));
        }
    }
    Ok(cid)
}

pub async fn category_by_code(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    code: &str,
) -> AppResult<Option<Uuid>> {
    let id: Option<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.financial_category WHERE tenant_id = $1 AND code = $2 ORDER BY id LIMIT 1",
    )
    .bind(tenant)
    .bind(code)
    .fetch_optional(&mut **tx)
    .await?;
    Ok(id)
}

/// Locks financial accounts in deterministic UUID order to prevent AB-BA deadlocks.
pub async fn lock_accounts(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    ids: &[Uuid],
) -> AppResult<()> {
    let mut sorted = ids.to_vec();
    sorted.sort();
    sorted.dedup();
    if sorted.is_empty() {
        return Ok(());
    }
    let _: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.financial_account WHERE tenant_id = $1 AND id = ANY($2) ORDER BY id FOR UPDATE",
    )
    .bind(tenant)
    .bind(&sorted)
    .fetch_all(&mut **tx)
    .await?;
    Ok(())
}

/// Posts a financial transaction: locks the account, updates `current_balance`, and inserts the row.
pub async fn post_transaction(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    input: NewTransaction,
) -> AppResult<TransactionRow> {
    if input.amount <= Decimal::ZERO {
        return Err(AppError::invalid("amount", "O valor deve ser maior que zero."));
    }
    let balance: Option<Decimal> = sqlx::query_scalar(
        "SELECT current_balance FROM public.financial_account WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(input.account_id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(balance) = balance else {
        return Err(AppError::invalid(
            "accountId",
            "Conta financeira não encontrada.",
        ));
    };

    let amount = scale2(input.amount);
    let signed = if input.direction == CREDIT {
        amount
    } else {
        -amount
    };
    let balance_after = scale2(balance + signed);

    sqlx::query(
        "UPDATE public.financial_account SET current_balance = $1 WHERE tenant_id = $2 AND id = $3",
    )
    .bind(balance_after)
    .bind(tenant)
    .bind(input.account_id)
    .execute(&mut **tx)
    .await?;

    let id = new_id();
    let tx_date = input.transaction_date.unwrap_or_else(today_brt);
    let principal = input.principal_amount.map(scale2);
    let interest = input.interest_amount.map(scale2);
    let fine = input.fine_amount.map(scale2);
    let discount = input.discount_amount.map(scale2);

    sqlx::query(
        r#"
        INSERT INTO public.financial_transaction (
            tenant_id, id, created_at, created_by, account_id, direction, amount,
            transaction_date, description, category_id, cost_center_id, partner_id,
            installment_id, principal_amount, interest_amount, fine_amount, discount_amount,
            transfer_id, cash_session_id, kind, reversal_of, reversed_at, reconciled, balance_after
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7,
            $8, $9, $10, $11, $12,
            $13, $14, $15, $16, $17,
            $18, $19, $20, $21, NULL, false, $22
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(actor)
    .bind(input.account_id)
    .bind(&input.direction)
    .bind(amount)
    .bind(tx_date)
    .bind(&input.description)
    .bind(input.category_id)
    .bind(input.cost_center_id)
    .bind(input.partner_id)
    .bind(input.installment_id)
    .bind(principal)
    .bind(interest)
    .bind(fine)
    .bind(discount)
    .bind(input.transfer_id)
    .bind(input.cash_session_id)
    .bind(&input.kind)
    .bind(input.reversal_of)
    .bind(balance_after)
    .execute(&mut **tx)
    .await?;

    Ok(TransactionRow {
        id,
        created_at: now,
        created_by: Some(actor),
        account_id: input.account_id,
        direction: input.direction,
        amount,
        transaction_date: tx_date,
        description: input.description,
        category_id: input.category_id,
        cost_center_id: input.cost_center_id,
        partner_id: input.partner_id,
        installment_id: input.installment_id,
        principal_amount: principal,
        interest_amount: interest,
        fine_amount: fine,
        discount_amount: discount,
        transfer_id: input.transfer_id,
        cash_session_id: input.cash_session_id,
        kind: input.kind,
        reversal_of: input.reversal_of,
        reversed_at: None,
        reconciled: false,
        balance_after,
    })
}

pub async fn lock_transaction(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
) -> AppResult<Option<TransactionRow>> {
    let sql = format!(
        "SELECT {TRANSACTION_COLUMNS} FROM public.financial_transaction WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let row: Option<TransactionRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut **tx)
        .await?;
    Ok(row)
}

pub async fn load_title(
    conn: &mut PgConnection,
    tenant: &str,
    title_id: Uuid,
    for_update: bool,
) -> AppResult<Option<TitleWithInstallments>> {
    let suffix = if for_update { " FOR UPDATE" } else { "" };
    let sql = format!(
        r#"
        SELECT id, number, code, kind, partner_id, description, category_id, cost_center_id,
               store_id, issue_date, competence_date, total_amount, paid_amount, status,
               document_number, source_type, source_id, notes, cancelled_at, cancel_reason,
               recurrence, created_at, updated_at
        FROM public.financial_title
        WHERE tenant_id = $1 AND id = $2{suffix}
        "#
    );
    let Some(title) = sqlx::query_as::<_, TitleRow>(&sql)
        .bind(tenant)
        .bind(title_id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };

    let installments: Vec<InstallmentRow> = sqlx::query_as(
        r#"
        SELECT id, title_id, installment_number, installments_count, due_date, amount,
               paid_amount, interest_amount, fine_amount, discount_amount, fee_amount,
               status, payment_method_id, paid_at, bar_code, pix_copy_paste, created_at, updated_at
        FROM public.financial_installment
        WHERE tenant_id = $1 AND title_id = $2
        ORDER BY installment_number, id
        "#,
    )
    .bind(tenant)
    .bind(title_id)
    .fetch_all(&mut *conn)
    .await?;

    Ok(Some(TitleWithInstallments {
        title,
        installments,
    }))
}

/// Finds and locks the parent title of an installment, returning `(TitleWithInstallments, index)`.
pub async fn find_title_of(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    installment_id: Uuid,
) -> AppResult<Option<(TitleWithInstallments, usize)>> {
    let title_id: Option<Uuid> = sqlx::query_scalar(
        "SELECT title_id FROM public.financial_installment WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(installment_id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(title_id) = title_id else {
        return Ok(None);
    };
    let Some(loaded) = load_title(&mut *tx, tenant, title_id, true).await? else {
        return Ok(None);
    };
    let Some(idx) = loaded
        .installments
        .iter()
        .position(|i| i.id == installment_id)
    else {
        return Ok(None);
    };
    Ok(Some((loaded, idx)))
}

pub async fn persist_title_and_installments(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    twi: &mut TitleWithInstallments,
) -> AppResult<()> {
    twi.title.updated_at = Some(now);
    sqlx::query(
        r#"
        UPDATE public.financial_title
        SET paid_amount = $3,
            status = $4,
            cancelled_at = $5,
            cancel_reason = $6,
            updated_at = $7,
            updated_by = $8
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(twi.title.id)
    .bind(twi.title.paid_amount)
    .bind(&twi.title.status)
    .bind(twi.title.cancelled_at)
    .bind(&twi.title.cancel_reason)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    for row in &mut twi.installments {
        row.updated_at = Some(now);
        sqlx::query(
            r#"
            UPDATE public.financial_installment
            SET paid_amount = $3,
                interest_amount = $4,
                fine_amount = $5,
                discount_amount = $6,
                fee_amount = $7,
                status = $8,
                payment_method_id = $9,
                paid_at = $10,
                updated_at = $11,
                updated_by = $12
            WHERE tenant_id = $1 AND id = $2
            "#,
        )
        .bind(tenant)
        .bind(row.id)
        .bind(row.paid_amount)
        .bind(row.interest_amount)
        .bind(row.fine_amount)
        .bind(row.discount_amount)
        .bind(row.fee_amount)
        .bind(&row.status)
        .bind(row.payment_method_id)
        .bind(row.paid_at)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }

    let snap = serde_json::to_value(twi.to_view()).unwrap_or_default();
    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        ENTITY_TITLE,
        twi.title.id,
        REV_MOD,
        &snap,
    )
    .await?;
    Ok(())
}

/// Reverses a financial transaction once; if it was a settlement, reopens its installment & title.
pub async fn reverse_transaction(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    original: &TransactionRow,
    description: &str,
) -> AppResult<TransactionRow> {
    if original.kind == "reversal" {
        return Err(AppError::conflict(
            "not_reversible",
            "Um estorno não é estornado.",
        ));
    }
    if original.reversed_at.is_some() {
        return Err(AppError::conflict(
            "already_reversed",
            "Este lançamento já foi estornado.",
        ));
    }

    // Lock financial_title before financial_account to match Settle's global lock order.
    let mut locked_title: Option<(TitleWithInstallments, usize)> = None;
    if let Some(inst_id) = original.installment_id {
        if original.kind == "settlement" {
            let Some(found) = find_title_of(tx, tenant, inst_id).await? else {
                return Err(AppError::not_found());
            };
            locked_title = Some(found);
        }
    }

    let direction = if original.direction == CREDIT {
        DEBIT
    } else {
        CREDIT
    };
    let desc = if description.is_empty() {
        format!("Estorno: {}", original.description)
    } else {
        description.to_string()
    };

    let mut rev_tx = NewTransaction::simple(
        original.account_id,
        direction,
        original.amount,
        "reversal",
        desc,
    );
    rev_tx.category_id = original.category_id;
    rev_tx.cost_center_id = original.cost_center_id;
    rev_tx.partner_id = original.partner_id;
    rev_tx.installment_id = original.installment_id;
    rev_tx.transfer_id = original.transfer_id;
    rev_tx.cash_session_id = original.cash_session_id;
    rev_tx.reversal_of = Some(original.id);

    let reversal = post_transaction(tx, tenant, actor, now, rev_tx).await?;

    sqlx::query(
        "UPDATE public.financial_transaction SET reversed_at = $1 WHERE tenant_id = $2 AND id = $3",
    )
    .bind(now)
    .bind(tenant)
    .bind(original.id)
    .execute(&mut **tx)
    .await?;

    if let Some((mut twi, idx)) = locked_title {
        let row = &mut twi.installments[idx];
        let paid = scale2(row.paid_amount - original.principal_amount.unwrap_or(Decimal::ZERO));
        row.interest_amount =
            scale2(row.interest_amount - original.interest_amount.unwrap_or(Decimal::ZERO));
        row.fine_amount = scale2(row.fine_amount - original.fine_amount.unwrap_or(Decimal::ZERO));
        row.discount_amount =
            scale2(row.discount_amount - original.discount_amount.unwrap_or(Decimal::ZERO));
        row.paid_amount = paid;
        if row.status != "cancelled" {
            row.status = if paid.is_zero() {
                "open".to_string()
            } else {
                "partial".to_string()
            };
        }
        if paid.is_zero() {
            row.paid_at = None;
        }
        twi.refresh();
        persist_title_and_installments(tx, rev_id, tenant, actor, now, &mut twi).await?;
    }

    Ok(reversal)
}

/// Settles (part of) installment `at` on an already-locked `TitleWithInstallments`.
/// Caller persists the modified `twi` via `persist_title_and_installments`.
pub async fn settle_in_title(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    twi: &mut TitleWithInstallments,
    at: usize,
    s: &Settlement,
    field: &str,
) -> AppResult<TransactionRow> {
    let code = twi.title.code.clone();
    let row = &twi.installments[at];
    if twi.title.status == "cancelled" || row.status == "cancelled" {
        return Err(AppError::conflict(
            "invalid_status",
            format!("O título {code} está cancelado."),
        ));
    }
    if row.status == "paid" {
        return Err(AppError::conflict(
            "invalid_status",
            "A parcela já está paga.",
        ));
    }
    let account_id =
        require_account(tx, tenant, s.account_id, &format!("{field}accountId")).await?;

    let remaining = row.amount - row.paid_amount;
    let principal = s.amount.unwrap_or(remaining);
    let interest = s.interest.unwrap_or(Decimal::ZERO);
    let fine = s.fine.unwrap_or(Decimal::ZERO);
    let discount = s.discount.unwrap_or(Decimal::ZERO);

    if principal <= Decimal::ZERO || principal > remaining {
        return Err(AppError::invalid(
            format!("{field}amount"),
            format!(
                "O valor deve ser maior que zero e até {}.",
                remaining.normalize()
            ),
        ));
    }
    let paid = principal + interest + fine - discount;
    if paid <= Decimal::ZERO {
        return Err(AppError::invalid(
            format!("{field}discount"),
            "O desconto deve ser menor que o valor da baixa.",
        ));
    }
    let today = today_brt();
    let paid_at = s.paid_at.unwrap_or(today);
    if paid_at > today {
        return Err(AppError::invalid(
            format!("{field}paidAt"),
            "A data da baixa não pode ser futura.",
        ));
    }

    let direction = if twi.title.kind == "receivable" {
        CREDIT
    } else {
        DEBIT
    };
    let description = format!(
        "{} ({}/{})",
        twi.title.description, row.installment_number, row.installments_count
    );

    let mut new_tx = NewTransaction::simple(account_id, direction, paid, "settlement", description);
    new_tx.transaction_date = Some(paid_at);
    new_tx.category_id = Some(twi.title.category_id);
    new_tx.cost_center_id = twi.title.cost_center_id;
    new_tx.partner_id = twi.title.partner_id;
    new_tx.installment_id = Some(row.id);
    new_tx.principal_amount = Some(scale2(principal));
    new_tx.interest_amount = Some(scale2(interest));
    new_tx.fine_amount = Some(scale2(fine));
    new_tx.discount_amount = Some(scale2(discount));
    new_tx.cash_session_id = s.cash_session_id;

    let posted = post_transaction(tx, tenant, actor, now, new_tx).await?;

    let row = &mut twi.installments[at];
    row.paid_amount = scale2(row.paid_amount + principal);
    row.interest_amount = scale2(row.interest_amount + interest);
    row.fine_amount = scale2(row.fine_amount + fine);
    row.discount_amount = scale2(row.discount_amount + discount);
    row.status = if row.paid_amount >= row.amount {
        "paid".to_string()
    } else {
        "partial".to_string()
    };
    row.paid_at = Some(paid_at);
    if let Some(pm) = s.payment_method_id {
        row.payment_method_id = Some(pm);
    }
    twi.refresh();
    Ok(posted)
}

#[derive(Debug, Clone)]
pub struct NewTitle {
    pub kind: String,
    pub partner_id: Option<Uuid>,
    pub description: String,
    pub category_id: Uuid,
    pub cost_center_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub source_type: String,
    pub source_id: Option<Uuid>,
    pub dues: Vec<Due>,
    pub payment_method_id: Option<Uuid>,
    pub document_number: Option<String>,
}

/// Creates a financial title from a business document (sales order, purchase receipt, service order).
pub async fn create_document_title(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    input: NewTitle,
) -> AppResult<TitleWithInstallments> {
    let (number, code) = next_document_number(tx, tenant, "financial_title").await?;
    let id = new_id();
    let total: Decimal = scale2(input.dues.iter().map(|d| d.amount).sum());
    let today = today_brt();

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
            'open', $14, $15, $16, NULL, NULL, NULL,
            NULL, $17, $18, $17, $18
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(&input.kind)
    .bind(input.partner_id)
    .bind(&input.description)
    .bind(input.category_id)
    .bind(input.cost_center_id)
    .bind(input.store_id)
    .bind(today)
    .bind(today)
    .bind(total)
    .bind(&input.document_number)
    .bind(&input.source_type)
    .bind(input.source_id)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    let count = input.dues.len() as i16;
    let mut installments = Vec::with_capacity(input.dues.len());
    for (idx, due) in input.dues.into_iter().enumerate() {
        let inst_id = new_id();
        let inst_num = (idx + 1) as i16;
        let amount = scale2(due.amount);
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
                NULL, NULL, $9, $10, $9, $10
            )
            "#,
        )
        .bind(tenant)
        .bind(inst_id)
        .bind(id)
        .bind(inst_num)
        .bind(count)
        .bind(due.due_date)
        .bind(amount)
        .bind(input.payment_method_id)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;

        installments.push(InstallmentRow {
            id: inst_id,
            title_id: id,
            installment_number: inst_num,
            installments_count: count,
            due_date: due.due_date,
            amount,
            paid_amount: Decimal::ZERO,
            interest_amount: Decimal::ZERO,
            fine_amount: Decimal::ZERO,
            discount_amount: Decimal::ZERO,
            fee_amount: Decimal::ZERO,
            status: "open".to_string(),
            payment_method_id: input.payment_method_id,
            paid_at: None,
            bar_code: None,
            pix_copy_paste: None,
            created_at: Some(now),
            updated_at: Some(now),
        });
    }

    let twi = TitleWithInstallments {
        title: TitleRow {
            id,
            number,
            code,
            kind: input.kind,
            partner_id: input.partner_id,
            description: input.description,
            category_id: input.category_id,
            cost_center_id: input.cost_center_id,
            store_id: input.store_id,
            issue_date: today,
            competence_date: today,
            total_amount: total,
            paid_amount: Decimal::ZERO,
            status: "open".to_string(),
            document_number: input.document_number,
            source_type: input.source_type,
            source_id: input.source_id,
            notes: None,
            cancelled_at: None,
            cancel_reason: None,
            recurrence: None,
            created_at: Some(now),
            updated_at: Some(now),
        },
        installments,
    };

    let snap = serde_json::to_value(twi.to_view()).unwrap_or_default();
    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        ENTITY_TITLE,
        id,
        REV_ADD,
        &snap,
    )
    .await?;

    Ok(twi)
}

/// Marks an in-memory title and its installments cancelled (rejects if any installment has settlements).
pub fn cancel_title_in_memory(
    twi: &mut TitleWithInstallments,
    reason: Option<String>,
    now: DateTime<Utc>,
) -> AppResult<()> {
    if twi.title.status == "cancelled" {
        return Ok(());
    }
    for row in &twi.installments {
        if row.paid_amount > Decimal::ZERO {
            return Err(AppError::conflict(
                "title_has_settlements",
                format!(
                    "O título {} tem baixas: estorne-as antes de cancelar.",
                    twi.title.code
                ),
            ));
        }
    }
    twi.title.status = "cancelled".to_string();
    twi.title.cancelled_at = Some(now);
    twi.title.cancel_reason = reason;
    for row in &mut twi.installments {
        row.status = "cancelled".to_string();
    }
    Ok(())
}

#[derive(Debug, Clone, Deserialize)]
pub struct PaymentTermInstallment {
    #[serde(default)]
    pub days: i64,
    #[serde(default)]
    pub percent: Decimal,
}

pub async fn term_installments(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    term_id: Uuid,
) -> AppResult<Option<Vec<PaymentTermInstallment>>> {
    let raw: Option<Value> = sqlx::query_scalar(
        "SELECT installments FROM public.payment_term WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(term_id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(val) = raw else {
        return Ok(None);
    };
    let parsed: Vec<PaymentTermInstallment> = serde_json::from_value(val).unwrap_or_default();
    Ok(Some(parsed))
}

/// Splits `total` according to `[{days, percent}]` of a payment term; leftover cents go to the first installment.
pub fn split_by_term(
    total: Decimal,
    terms: &[PaymentTermInstallment],
    start: NaiveDate,
) -> AppResult<Vec<Due>> {
    let hundred = Decimal::from(100);
    let mut dues = Vec::with_capacity(terms.len());
    let mut given = Decimal::ZERO;
    for item in terms {
        let days = item.days.max(0);
        let amount = (total * item.percent / hundred).trunc_with_scale(2);
        dues.push(Due {
            due_date: start + Duration::days(days),
            amount,
        });
        given += amount;
    }
    first_takes_the_cents(dues, total - given)
}

/// Adds `n` calendar months to `date`, clamping to the last day of shorter months.
pub fn add_months(date: NaiveDate, n: i32) -> NaiveDate {
    let total_months = date.year() * 12 + (date.month0() as i32) + n;
    let year = total_months.div_euclid(12);
    let month0 = total_months.rem_euclid(12) as u32;
    let month = month0 + 1;
    let last_day = last_day_of_month(year, month);
    let day = date.day().min(last_day);
    NaiveDate::from_ymd_opt(year, month, day).unwrap_or(date)
}

fn last_day_of_month(year: i32, month: u32) -> u32 {
    let (next_year, next_month) = if month == 12 {
        (year + 1, 1)
    } else {
        (year, month + 1)
    };
    let first_next = NaiveDate::from_ymd_opt(next_year, next_month, 1).expect("valid date");
    (first_next - Duration::days(1)).day()
}

/// Splits `total` into `count` equal monthly installments from `first`; leftover cents go to the first.
pub fn split_monthly(total: Decimal, count: usize, first: NaiveDate) -> AppResult<Vec<Due>> {
    if count == 0 {
        return Err(AppError::invalid(
            "installments",
            "O valor é pequeno demais para tantas parcelas.",
        ));
    }
    let count_dec = Decimal::from(count as i64);
    let each = (total / count_dec).trunc_with_scale(2);
    let mut dues = Vec::with_capacity(count);
    for i in 0..count {
        dues.push(Due {
            due_date: add_months(first, i as i32),
            amount: each,
        });
    }
    first_takes_the_cents(dues, total - each * count_dec)
}

fn first_takes_the_cents(mut dues: Vec<Due>, left: Decimal) -> AppResult<Vec<Due>> {
    if !left.is_zero() && !dues.is_empty() {
        dues[0].amount = scale2(dues[0].amount + left);
    }
    if dues.iter().any(|d| d.amount <= Decimal::ZERO) {
        return Err(AppError::invalid(
            "installments",
            "O valor é pequeno demais para tantas parcelas.",
        ));
    }
    Ok(dues)
}
