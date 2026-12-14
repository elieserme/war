use chrono::{DateTime, Datelike, Duration, TimeZone, Timelike, Utc};
use rust_decimal::Decimal;
use serde::Serialize;
use serde_json::{Value, json};
use sqlx::{FromRow, PgConnection, PgPool, Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    error::{AppError, AppResult},
    ids::{format_brl, new_id, now_utc, sao_paulo},
    mail::Mailer,
};
use crate::routes::finance::service::scale2;

pub const BILLING_ADVISORY_LOCK: i64 = 1_003;

// ---------------------------------------------------------------------------
// Views & Rows
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, FromRow)]
pub struct PlanRow {
    pub id: Uuid,
    pub code: String,
    pub name: String,
    pub description: Option<String>,
    pub price: Decimal,
    pub max_users: Option<i32>,
    pub max_stores: Option<i32>,
    pub active: bool,
    pub public: bool,
    pub is_default: bool,
    pub sort_order: i32,
    pub created_at: DateTime<Utc>,
    pub max_fiscal_documents: Option<i32>,
}

pub const PLAN_COLUMNS: &str = "p.id, p.code, p.name, p.description, p.price, p.max_users, p.max_stores, \
    p.active, p.public, p.is_default, p.sort_order, p.created_at, p.max_fiscal_documents";

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlanView {
    pub id: Uuid,
    pub code: String,
    pub name: String,
    pub description: Option<String>,
    pub price: String,
    pub max_users: Option<i32>,
    pub max_stores: Option<i32>,
    pub max_fiscal_documents: Option<i32>,
    pub active: bool,
    pub public: bool,
    pub is_default: bool,
    pub sort_order: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub companies: Option<i64>,
}

impl From<&PlanRow> for PlanView {
    fn from(p: &PlanRow) -> Self {
        Self {
            id: p.id,
            code: p.code.clone(),
            name: p.name.clone(),
            description: p.description.clone(),
            price: format!("{:.2}", scale2(p.price)),
            max_users: p.max_users,
            max_stores: p.max_stores,
            max_fiscal_documents: p.max_fiscal_documents,
            active: p.active,
            public: p.public,
            is_default: p.is_default,
            sort_order: p.sort_order,
            companies: None,
        }
    }
}

#[derive(Debug, Clone, FromRow)]
pub struct InvoiceRow {
    pub id: Uuid,
    pub number: i64,
    pub company_id: String,
    pub company_name: String,
    pub plan_id: Uuid,
    pub plan_name: String,
    pub period_start: DateTime<Utc>,
    pub period_end: DateTime<Utc>,
    pub amount: Decimal,
    pub discount: Decimal,
    pub credit_applied: Decimal,
    pub total: Decimal,
    pub refunded: Decimal,
    pub paid_amount: Option<Decimal>,
    pub status: String,
    pub due_at: DateTime<Utc>,
    pub paid_at: Option<DateTime<Utc>>,
    pub payment_method: Option<String>,
    pub mp_payment_id: Option<String>,
    pub pending_payment_id: Option<String>,
    pub note: Option<String>,
    pub created_at: DateTime<Utc>,
    pub nfse: Option<Value>,
}

pub const INVOICE_COLUMNS: &str = r#"
    i.id, i.number, i.company_id, i.company_name, i.plan_id,
    COALESCE((SELECT p.name FROM public.plan p WHERE p.id = i.plan_id), '') AS plan_name,
    i.period_start, i.period_end, i.amount, i.discount, i.credit_applied, i.total,
    i.refunded, i.paid_amount, i.status, i.due_at, i.paid_at, i.payment_method,
    i.mp_payment_id, i.pending_payment_id, i.note, i.created_at,
    (SELECT jsonb_build_object('id', d.id, 'status', d.status, 'number', d.number, 'environment', d.environment)
     FROM public.platform_fiscal_document d WHERE d.invoice_id = i.id ORDER BY d.created_at DESC LIMIT 1) AS nfse
"#;

impl InvoiceRow {
    pub fn paid(&self) -> Decimal {
        self.paid_amount.unwrap_or(self.total)
    }

    pub fn refundable(&self) -> Decimal {
        if self.status != "paid" {
            return Decimal::ZERO;
        }
        (self.paid() - self.refunded).max(Decimal::ZERO)
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InvoicePlanRef {
    pub id: Uuid,
    pub name: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InvoiceRefundView {
    pub id: Uuid,
    pub amount: String,
    pub reason: String,
    pub mercado_pago_refund_id: Option<String>,
    pub by: Option<String>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InvoiceView {
    pub id: Uuid,
    pub number: i64,
    pub company_id: String,
    pub company_name: String,
    pub plan: InvoicePlanRef,
    pub period_start: DateTime<Utc>,
    pub period_end: DateTime<Utc>,
    pub amount: String,
    pub discount: String,
    pub credit_applied: String,
    pub total: String,
    pub refunded: String,
    pub refundable: String,
    pub paid_amount: Option<String>,
    pub status: String,
    pub due_at: DateTime<Utc>,
    pub paid_at: Option<DateTime<Utc>>,
    pub payment_method: Option<String>,
    pub payment_id: Option<String>,
    pub note: Option<String>,
    pub created_at: DateTime<Utc>,
    pub nfse: Option<Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub refunds: Option<Vec<InvoiceRefundView>>,
}

impl From<&InvoiceRow> for InvoiceView {
    fn from(i: &InvoiceRow) -> Self {
        Self {
            id: i.id,
            number: i.number,
            company_id: i.company_id.clone(),
            company_name: i.company_name.clone(),
            plan: InvoicePlanRef {
                id: i.plan_id,
                name: i.plan_name.clone(),
            },
            period_start: i.period_start,
            period_end: i.period_end,
            amount: format!("{:.2}", scale2(i.amount)),
            discount: format!("{:.2}", scale2(i.discount)),
            credit_applied: format!("{:.2}", scale2(i.credit_applied)),
            total: format!("{:.2}", scale2(i.total)),
            refunded: format!("{:.2}", scale2(i.refunded)),
            refundable: format!("{:.2}", scale2(i.refundable())),
            paid_amount: i.paid_amount.map(|v| format!("{:.2}", scale2(v))),
            status: i.status.clone(),
            due_at: i.due_at,
            paid_at: i.paid_at,
            payment_method: i.payment_method.clone(),
            payment_id: i.mp_payment_id.clone(),
            note: i.note.clone(),
            created_at: i.created_at,
            nfse: i.nfse.clone(),
            refunds: None,
        }
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UsageView {
    pub users: i64,
    pub stores: i64,
    pub fiscal_documents: i64,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SubscriptionView {
    pub status: String,
    pub read_only: bool,
    pub plan: PlanView,
    pub next_plan: Option<PlanView>,
    pub trial_ends_at: Option<DateTime<Utc>>,
    pub period_start: Option<DateTime<Utc>>,
    pub period_end: Option<DateTime<Utc>>,
    pub last_paid_at: Option<DateTime<Utc>>,
    pub usage: UsageView,
    pub discount_percent: Option<String>,
    pub discount_until: Option<DateTime<Utc>>,
    pub credit: String,
    pub open_invoice: Option<InvoiceView>,
    pub created_at: DateTime<Utc>,
}

#[derive(Debug, Clone)]
pub struct LoadedSubscription {
    pub company_id: String,
    pub plan: PlanRow,
    pub next_plan: Option<PlanRow>,
    pub status: String,
    pub trial_ends_at: Option<DateTime<Utc>>,
    pub period_start: Option<DateTime<Utc>>,
    pub period_end: Option<DateTime<Utc>>,
    pub last_paid_at: Option<DateTime<Utc>>,
    pub discount_percent: Option<Decimal>,
    pub discount_until: Option<DateTime<Utc>>,
    pub users: i64,
    pub stores: i64,
    pub fiscal_documents: i64,
    pub credit: Decimal,
    pub open_invoice: Option<InvoiceRow>,
    pub created_at: DateTime<Utc>,
}

impl LoadedSubscription {
    pub fn to_view(&self) -> SubscriptionView {
        SubscriptionView {
            status: self.status.clone(),
            read_only: self.status == "read_only",
            plan: PlanView::from(&self.plan),
            next_plan: self.next_plan.as_ref().map(PlanView::from),
            trial_ends_at: self.trial_ends_at,
            period_start: self.period_start,
            period_end: self.period_end,
            last_paid_at: self.last_paid_at,
            usage: UsageView {
                users: self.users,
                stores: self.stores,
                fiscal_documents: self.fiscal_documents,
            },
            discount_percent: self
                .discount_percent
                .map(|d| format!("{:.2}", scale2(d))),
            discount_until: self.discount_until,
            credit: format!("{:.2}", scale2(self.credit)),
            open_invoice: self.open_invoice.as_ref().map(InvoiceView::from),
            created_at: self.created_at,
        }
    }
}

// ---------------------------------------------------------------------------
// Loaders & Helpers
// ---------------------------------------------------------------------------

pub fn normalize_referral(code: &str) -> String {
    code.trim().to_uppercase()
}

pub fn add_month_utc(t: DateTime<Utc>) -> DateTime<Utc> {
    let year = t.year();
    let month = t.month();
    let (ny, nm) = if month == 12 {
        (year + 1, 1)
    } else {
        (year, month + 1)
    };
    let last_day = last_day_of_month(ny, nm);
    let day = t.day().min(last_day);
    Utc.with_ymd_and_hms(ny, nm, day, t.hour(), t.minute(), t.second())
        .single()
        .unwrap_or(t + Duration::days(30))
}

fn last_day_of_month(year: i32, month: u32) -> u32 {
    let next = if month == 12 {
        chrono::NaiveDate::from_ymd_opt(year + 1, 1, 1).unwrap()
    } else {
        chrono::NaiveDate::from_ymd_opt(year, month + 1, 1).unwrap()
    };
    (next - Duration::days(1)).day()
}

pub async fn load_plan(conn: &mut PgConnection, id: Uuid) -> AppResult<Option<PlanRow>> {
    let sql = format!("SELECT {PLAN_COLUMNS} FROM public.plan p WHERE p.id = $1");
    let row = sqlx::query_as(&sql).bind(id).fetch_optional(conn).await?;
    Ok(row)
}

pub async fn load_invoice(
    conn: &mut PgConnection,
    id: Uuid,
    company_id: Option<&str>,
) -> AppResult<Option<InvoiceRow>> {
    let sql = format!(
        "SELECT {INVOICE_COLUMNS} FROM public.invoice i WHERE i.id = $1 AND ($2 = '' OR i.company_id = $2)"
    );
    let row = sqlx::query_as(&sql)
        .bind(id)
        .bind(company_id.unwrap_or(""))
        .fetch_optional(conn)
        .await?;
    Ok(row)
}

pub async fn load_refunds(
    conn: &mut PgConnection,
    invoice_id: Uuid,
) -> AppResult<Vec<InvoiceRefundView>> {
    let rows: Vec<(Uuid, Decimal, String, Option<String>, Option<String>, DateTime<Utc>)> =
        sqlx::query_as(
            r#"
            SELECT r.id, r.amount, r.reason, r.mp_refund_id, a.name, r.created_at
            FROM public.invoice_refund r
            LEFT JOIN public.platform_account a ON a.id = r.account_id
            WHERE r.invoice_id = $1
            ORDER BY r.created_at, r.id
            "#,
        )
        .bind(invoice_id)
        .fetch_all(conn)
        .await?;

    Ok(rows
        .into_iter()
        .map(
            |(id, amount, reason, mp_refund_id, by, created_at)| InvoiceRefundView {
                id,
                amount: format!("{:.2}", scale2(amount)),
                reason,
                mercado_pago_refund_id: mp_refund_id,
                by,
                created_at,
            },
        )
        .collect())
}

pub async fn credit_balance(conn: &mut PgConnection, company_id: &str) -> AppResult<Decimal> {
    let bal: Decimal = sqlx::query_scalar(
        "SELECT COALESCE(SUM(amount), 0) FROM public.company_credit WHERE company_id = $1",
    )
    .bind(company_id)
    .fetch_one(conn)
    .await?;
    Ok(scale2(bal))
}

pub async fn load_subscription(
    conn: &mut PgConnection,
    company_id: &str,
    lock: bool,
) -> AppResult<Option<LoadedSubscription>> {
    #[derive(FromRow)]
    struct SubRow {
        company_id: String,
        plan_id: Uuid,
        next_plan_id: Option<Uuid>,
        status: String,
        trial_ends_at: Option<DateTime<Utc>>,
        period_start: Option<DateTime<Utc>>,
        period_end: Option<DateTime<Utc>>,
        last_paid_at: Option<DateTime<Utc>>,
        discount_percent: Option<Decimal>,
        discount_until: Option<DateTime<Utc>>,
        created_at: DateTime<Utc>,
    }

    let mut sql = "SELECT company_id, plan_id, next_plan_id, status, trial_ends_at, period_start, period_end, \
        last_paid_at, discount_percent, discount_until, created_at FROM public.subscription WHERE company_id = $1"
        .to_string();
    if lock {
        sql.push_str(" FOR UPDATE");
    }
    let Some(s): Option<SubRow> = sqlx::query_as(&sql)
        .bind(company_id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };

    let plan = load_plan(&mut *conn, s.plan_id)
        .await?
        .ok_or_else(AppError::not_found)?;
    let next_plan = match s.next_plan_id {
        Some(nid) => load_plan(&mut *conn, nid).await?,
        None => None,
    };

    let (users, stores): (i64, i64) = sqlx::query_as(
        r#"
        SELECT
            (SELECT COUNT(*) FROM public.membership m WHERE m.tenant_id = $1 AND m.status = 'active')
            + (SELECT COUNT(*) FROM public.invitation i WHERE i.company_id = $1 AND i.status = 'pending' AND i.expires_at > now()),
            (SELECT COUNT(*) FROM public.store st WHERE st.tenant_id = $1)
        "#,
    )
    .bind(company_id)
    .fetch_one(&mut *conn)
    .await?;

    let month_start = {
        let local = now_utc().with_timezone(&sao_paulo());
        let naive = chrono::NaiveDate::from_ymd_opt(local.year(), local.month(), 1)
            .unwrap()
            .and_hms_opt(3, 0, 0)
            .unwrap();
        Utc.from_utc_datetime(&naive)
    };
    let fiscal_documents: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.fiscal_document
        WHERE tenant_id = $1 AND status IN ('pending', 'authorized', 'cancelling', 'cancelled')
          AND created_at >= $2
        "#,
    )
    .bind(company_id)
    .bind(month_start)
    .fetch_one(&mut *conn)
    .await?;

    let credit = credit_balance(&mut *conn, company_id).await?;
    let open_sql = format!(
        "SELECT {INVOICE_COLUMNS} FROM public.invoice i WHERE i.company_id = $1 AND i.status = 'open' ORDER BY i.due_at, i.number LIMIT 1"
    );
    let open_invoice: Option<InvoiceRow> = sqlx::query_as(&open_sql)
        .bind(company_id)
        .fetch_optional(&mut *conn)
        .await?;

    Ok(Some(LoadedSubscription {
        company_id: s.company_id,
        plan,
        next_plan,
        status: s.status,
        trial_ends_at: s.trial_ends_at,
        period_start: s.period_start,
        period_end: s.period_end,
        last_paid_at: s.last_paid_at,
        discount_percent: s.discount_percent,
        discount_until: s.discount_until,
        users,
        stores,
        fiscal_documents,
        credit,
        open_invoice,
        created_at: s.created_at,
    }))
}

pub fn fits_plan(plan: &PlanRow, users: i64, stores: i64) -> AppResult<()> {
    if let Some(max_u) = plan.max_users {
        if users > max_u as i64 {
            let unit = if max_u == 1 { "usuário" } else { "usuários" };
            return Err(AppError::conflict(
                "plan_limit",
                format!(
                    "O plano {} permite até {max_u} {unit}, e a empresa tem {users} (com os convites pendentes). Troque de plano em Configurações > Assinatura.",
                    plan.name
                ),
            ));
        }
    }
    if let Some(max_s) = plan.max_stores {
        if stores > max_s as i64 {
            let unit = if max_s == 1 { "loja" } else { "lojas" };
            return Err(AppError::conflict(
                "plan_limit",
                format!(
                    "O plano {} permite até {max_s} {unit}, e a empresa tem {stores}. Troque de plano em Configurações > Assinatura.",
                    plan.name
                ),
            ));
        }
    }
    Ok(())
}

// ---------------------------------------------------------------------------
// Pricing, Payment, Refunds, Partner Commissions, Settlement
// ---------------------------------------------------------------------------

async fn notify_owners(
    tx: &mut Transaction<'_, Postgres>,
    inv: &InvoiceRow,
    template: &str,
    grace_days: i64,
    web_url: &str,
) -> AppResult<()> {
    let owners: Vec<(String, String)> = sqlx::query_as(
        r#"
        SELECT u.name, u.email
        FROM public.user_company uc
        JOIN public.custom_user u ON u.id = uc.user_id
        WHERE uc.company_id = $1 AND uc.status = 'active' AND 'owner' = ANY(uc.roles) AND u.blocked_at IS NULL
        ORDER BY u.email
        "#,
    )
    .bind(&inv.company_id)
    .fetch_all(&mut **tx)
    .await?;

    let total = if template == "invoice_paid" {
        inv.paid()
    } else {
        inv.total
    };
    let day = |t: DateTime<Utc>| t.with_timezone(&sao_paulo()).format("%d/%m/%Y").to_string();
    for (name, email) in owners {
        let payload = json!({
            "name": name,
            "company": inv.company_name,
            "number": inv.number.to_string(),
            "total": format_brl(total),
            "plan": inv.plan_name,
            "period": format!("{} a {}", day(inv.period_start), day(inv.period_end)),
            "dueOn": day(inv.due_at),
            "readOnlyOn": day(inv.due_at + Duration::days(grace_days)),
            "link": format!("{}/settings/billing", web_url.trim_end_matches('/')),
        });
        Mailer::enqueue(&mut **tx, Some(&inv.company_id), &email, template, &payload).await?;
    }
    Ok(())
}

async fn record_partner_commission(
    tx: &mut Transaction<'_, Postgres>,
    inv: &InvoiceRow,
    paid: Decimal,
    now: DateTime<Utc>,
) -> AppResult<()> {
    if paid <= Decimal::ZERO {
        return Ok(());
    }
    let row: Option<(Uuid, Decimal, bool)> = sqlx::query_as(
        r#"
        SELECT p.id, p.commission_percent,
               (p.commission_months IS NULL OR $2 < s.partner_since + make_interval(months => p.commission_months))
        FROM public.subscription s
        JOIN public.platform_partner p ON p.id = s.partner_id
        WHERE s.company_id = $1 AND p.status = 'active'
        "#,
    )
    .bind(&inv.company_id)
    .bind(inv.period_start)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((partner_id, percent, within)) = row else {
        return Ok(());
    };
    let amount = scale2(paid * percent / Decimal::from(100));
    if !within || amount <= Decimal::ZERO {
        return Ok(());
    }
    sqlx::query(
        r#"
        INSERT INTO public.partner_commission (
            id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
        ON CONFLICT DO NOTHING
        "#,
    )
    .bind(new_id())
    .bind(partner_id)
    .bind(&inv.company_id)
    .bind(&inv.company_name)
    .bind(inv.id)
    .bind(scale2(paid))
    .bind(percent)
    .bind(amount)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

async fn take_back_partner_commission(
    tx: &mut Transaction<'_, Postgres>,
    inv: &InvoiceRow,
    refunded: Decimal,
    now: DateTime<Utc>,
) -> AppResult<()> {
    let row: Option<(Uuid, Decimal, String, Decimal)> = sqlx::query_as(
        r#"
        SELECT c.partner_id, c.percent, c.company_name,
               COALESCE((SELECT SUM(amount) FROM public.partner_commission WHERE invoice_id = $1), 0)
        FROM public.partner_commission c
        WHERE c.invoice_id = $1 AND c.amount > 0
        LIMIT 1
        "#,
    )
    .bind(inv.id)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((partner_id, percent, company_name, left)) = row else {
        return Ok(());
    };
    let amount = scale2(refunded * percent / Decimal::from(100)).min(left);
    if amount <= Decimal::ZERO {
        return Ok(());
    }
    sqlx::query(
        r#"
        INSERT INTO public.partner_commission (
            id, partner_id, company_id, company_name, invoice_id, base, percent, amount, created_at
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
        "#,
    )
    .bind(new_id())
    .bind(partner_id)
    .bind(&inv.company_id)
    .bind(&company_name)
    .bind(inv.id)
    .bind(-scale2(refunded))
    .bind(percent)
    .bind(-amount)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

#[allow(clippy::too_many_arguments)]
pub async fn mark_paid(
    tx: &mut Transaction<'_, Postgres>,
    inv: &mut InvoiceRow,
    method: &str,
    amount: Decimal,
    mp_payment_id: Option<&str>,
    note: Option<&str>,
    now: DateTime<Utc>,
    web_url: &str,
) -> AppResult<()> {
    sqlx::query(
        r#"
        UPDATE public.invoice
        SET status = 'paid', paid_at = $2, payment_method = $3, paid_amount = $4,
            mp_payment_id = COALESCE($5, mp_payment_id), note = COALESCE($6, note),
            pending_payment_id = NULL, updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(inv.id)
    .bind(now)
    .bind(method)
    .bind(scale2(amount))
    .bind(mp_payment_id)
    .bind(note)
    .execute(&mut **tx)
    .await?;

    if amount > Decimal::ZERO {
        sqlx::query(
            "UPDATE public.subscription SET last_paid_at = $2, updated_at = $2 WHERE company_id = $1",
        )
        .bind(&inv.company_id)
        .bind(now)
        .execute(&mut **tx)
        .await?;
    }
    inv.status = "paid".to_string();
    inv.paid_amount = Some(scale2(amount));

    if amount > Decimal::ZERO {
        record_partner_commission(tx, inv, amount, now).await?;
    }
    notify_owners(tx, inv, "invoice_paid", 0, web_url).await?;
    Ok(())
}

pub async fn record_refund(
    tx: &mut Transaction<'_, Postgres>,
    inv: &mut InvoiceRow,
    amount: Decimal,
    reason: &str,
    mp_refund_id: Option<&str>,
    account_id: Option<Uuid>,
    now: DateTime<Utc>,
) -> AppResult<()> {
    sqlx::query(
        r#"
        INSERT INTO public.invoice_refund (id, invoice_id, amount, reason, mp_refund_id, account_id, created_at)
        VALUES ($1, $2, $3, $4, $5, $6, $7)
        "#,
    )
    .bind(new_id())
    .bind(inv.id)
    .bind(scale2(amount))
    .bind(reason)
    .bind(mp_refund_id)
    .bind(account_id)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    take_back_partner_commission(tx, inv, amount, now).await?;
    inv.refunded = scale2(inv.refunded + amount);
    let next_status = if inv.refunded >= inv.paid() {
        "refunded"
    } else {
        "paid"
    };
    inv.status = next_status.to_string();
    sqlx::query(
        "UPDATE public.invoice SET refunded = $2, status = $3, updated_at = $4 WHERE id = $1",
    )
    .bind(inv.id)
    .bind(inv.refunded)
    .bind(next_status)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

pub async fn void_open_invoices(
    tx: &mut Transaction<'_, Postgres>,
    company_id: &str,
    now: DateTime<Utc>,
) -> AppResult<()> {
    sqlx::query(
        "DELETE FROM public.company_credit WHERE invoice_id IN (SELECT id FROM public.invoice WHERE company_id = $1 AND status = 'open')",
    )
    .bind(company_id)
    .execute(&mut **tx)
    .await?;
    sqlx::query(
        "UPDATE public.invoice SET status = 'void', pending_payment_id = NULL, updated_at = $2 WHERE company_id = $1 AND status = 'open'",
    )
    .bind(company_id)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

async fn price_invoice(
    tx: &mut Transaction<'_, Postgres>,
    s: &LoadedSubscription,
    invoice_id: Uuid,
    period_start: DateTime<Utc>,
    now: DateTime<Utc>,
    web_url: &str,
) -> AppResult<()> {
    let plan = s.next_plan.as_ref().unwrap_or(&s.plan);
    let amount = scale2(plan.price);
    let discount = match s.discount_percent {
        Some(pct) if s.discount_until.is_none_or(|u| period_start < u) => {
            scale2(amount * pct / Decimal::from(100))
        }
        _ => Decimal::ZERO,
    };

    sqlx::query("DELETE FROM public.company_credit WHERE invoice_id = $1")
        .bind(invoice_id)
        .execute(&mut **tx)
        .await?;

    let balance = credit_balance(&mut *tx, &s.company_id).await?;
    let rest = scale2(amount - discount);
    let mut credit = Decimal::ZERO;
    if balance > Decimal::ZERO && rest > Decimal::ZERO {
        credit = balance.min(rest);
        sqlx::query(
            r#"
            INSERT INTO public.company_credit (id, company_id, amount, invoice_id, reason, created_at)
            VALUES ($1, $2, $3, $4, 'Abatido na fatura', $5)
            "#,
        )
        .bind(new_id())
        .bind(&s.company_id)
        .bind(-credit)
        .bind(invoice_id)
        .bind(now)
        .execute(&mut **tx)
        .await?;
    }
    let total = scale2(rest - credit);
    sqlx::query(
        r#"
        UPDATE public.invoice
        SET plan_id = $2, amount = $3, discount = $4, credit_applied = $5, total = $6,
            pending_payment_id = CASE WHEN total = $6 THEN pending_payment_id ELSE NULL END,
            updated_at = $7
        WHERE id = $1
        "#,
    )
    .bind(invoice_id)
    .bind(plan.id)
    .bind(amount)
    .bind(discount)
    .bind(credit)
    .bind(total)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    if total.is_zero() {
        if let Some(mut inv) = load_invoice(&mut *tx, invoice_id, None).await? {
            mark_paid(tx, &mut inv, "credit", Decimal::ZERO, None, None, now, web_url).await?;
        }
    }
    Ok(())
}

pub async fn reprice_open_invoices(
    tx: &mut Transaction<'_, Postgres>,
    s: &LoadedSubscription,
    now: DateTime<Utc>,
    web_url: &str,
) -> AppResult<()> {
    let open: Vec<(Uuid, DateTime<Utc>)> = sqlx::query_as(
        "SELECT id, period_start FROM public.invoice WHERE company_id = $1 AND status = 'open'",
    )
    .bind(&s.company_id)
    .fetch_all(&mut **tx)
    .await?;
    for (id, start) in open {
        price_invoice(tx, s, id, start, now, web_url).await?;
    }
    Ok(())
}

pub async fn settle_subscription(
    tx: &mut Transaction<'_, Postgres>,
    s: &mut LoadedSubscription,
    grace_days: i64,
    now: DateTime<Utc>,
) -> AppResult<bool> {
    if s.status == "canceled" {
        return Ok(false);
    }
    let months: Vec<(Uuid, DateTime<Utc>, DateTime<Utc>)> = sqlx::query_as(
        r#"
        SELECT plan_id, period_start, period_end
        FROM public.invoice
        WHERE company_id = $1 AND status = 'paid' AND period_start <= $2
          AND ($3::timestamptz IS NULL OR period_end > $3)
        ORDER BY period_start
        "#,
    )
    .bind(&s.company_id)
    .bind(now)
    .bind(s.period_end)
    .fetch_all(&mut **tx)
    .await?;

    for (plan_id, start, end) in months {
        sqlx::query(
            r#"
            UPDATE public.subscription
            SET period_start = $2, period_end = $3, plan_id = $4,
                next_plan_id = CASE WHEN next_plan_id = $4 THEN NULL ELSE next_plan_id END,
                updated_at = $5
            WHERE company_id = $1
            "#,
        )
        .bind(&s.company_id)
        .bind(start)
        .bind(end)
        .bind(plan_id)
        .bind(now)
        .execute(&mut **tx)
        .await?;
        s.period_end = Some(end);
    }

    let min_due: Option<DateTime<Utc>> = sqlx::query_scalar(
        "SELECT MIN(due_at) FROM public.invoice WHERE company_id = $1 AND status = 'open'",
    )
    .bind(&s.company_id)
    .fetch_one(&mut **tx)
    .await?;

    let next_status = if let Some(due) = min_due {
        if now >= due + Duration::days(grace_days) {
            "read_only"
        } else if now >= due {
            "past_due"
        } else if s.period_end.is_some() {
            "active"
        } else {
            "trialing"
        }
    } else if s.period_end.is_some() {
        "active"
    } else {
        "trialing"
    };

    if next_status == s.status {
        return Ok(false);
    }
    s.status = next_status.to_string();
    sqlx::query("UPDATE public.subscription SET status = $2, updated_at = $3 WHERE company_id = $1")
        .bind(&s.company_id)
        .bind(next_status)
        .bind(now)
        .execute(&mut **tx)
        .await?;
    Ok(true)
}

async fn generate_next_invoice(
    tx: &mut Transaction<'_, Postgres>,
    s: &LoadedSubscription,
    days_before: i64,
    now: DateTime<Utc>,
    web_url: &str,
) -> AppResult<bool> {
    let end = s.period_end.or(s.trial_ends_at);
    let Some(end) = end else {
        return Ok(false);
    };
    if s.status == "canceled" || now < end - Duration::days(days_before) {
        return Ok(false);
    }
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.invoice WHERE company_id = $1 AND period_start = $2 AND status IN ('open', 'paid'))",
    )
    .bind(&s.company_id)
    .bind(end)
    .fetch_one(&mut **tx)
    .await?;
    if exists {
        return Ok(false);
    }

    let id = new_id();
    let period_end = add_month_utc(end);
    sqlx::query(
        r#"
        INSERT INTO public.invoice (
            id, company_id, company_name, plan_id, period_start, period_end,
            amount, total, status, due_at, created_at
        )
        SELECT $1, c.id, COALESCE(NULLIF(c.trade_name, ''), c.legal_name), $3, $4, $5, 0, 0, 'open', $4, $6
        FROM public.company c WHERE c.id = $2
        "#,
    )
    .bind(id)
    .bind(&s.company_id)
    .bind(s.plan.id)
    .bind(end)
    .bind(period_end)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    price_invoice(tx, s, id, end, now, web_url).await?;
    if let Some(inv) = load_invoice(&mut *tx, id, None).await? {
        if inv.status == "open" {
            notify_owners(tx, &inv, "invoice_created", 0, web_url).await?;
        }
    }
    Ok(true)
}

async fn send_reminders(
    tx: &mut Transaction<'_, Postgres>,
    company_id: &str,
    grace_days: i64,
    now: DateTime<Utc>,
    web_url: &str,
) -> AppResult<()> {
    let ids: Vec<(Uuid, bool, bool, bool)> = sqlx::query_as(
        r#"
        SELECT id, due_soon_sent_at IS NOT NULL, overdue_sent_at IS NOT NULL, read_only_sent_at IS NOT NULL
        FROM public.invoice
        WHERE company_id = $1 AND status = 'open'
        "#,
    )
    .bind(company_id)
    .fetch_all(&mut **tx)
    .await?;

    for (inv_id, soon_sent, overdue_sent, ro_sent) in ids {
        let Some(inv) = load_invoice(&mut *tx, inv_id, None).await? else {
            continue;
        };
        let due = inv.due_at;
        let (template, level) = if !ro_sent && now >= due + Duration::days(grace_days) {
            ("subscription_read_only", 3)
        } else if !overdue_sent && now >= due && now < due + Duration::days(grace_days) {
            ("invoice_overdue", 2)
        } else if !soon_sent && now >= due - Duration::hours(24) && now < due {
            ("invoice_due_soon", 1)
        } else {
            continue;
        };
        sqlx::query(
            r#"
            UPDATE public.invoice
            SET due_soon_sent_at = COALESCE(due_soon_sent_at, $2),
                overdue_sent_at = CASE WHEN $3 >= 2 THEN COALESCE(overdue_sent_at, $2) ELSE overdue_sent_at END,
                read_only_sent_at = CASE WHEN $3 >= 3 THEN COALESCE(read_only_sent_at, $2) ELSE read_only_sent_at END
            WHERE id = $1
            "#,
        )
        .bind(inv.id)
        .bind(now)
        .bind(level)
        .execute(&mut **tx)
        .await?;
        notify_owners(tx, &inv, template, grace_days, web_url).await?;
    }
    Ok(())
}

/// Hourly billing background pass (protected by PostgreSQL advisory lock).
pub async fn run_billing_job(state: &AppState) -> AppResult<(usize, usize)> {
    let mut lock_conn = state.db.acquire().await?;
    let locked: bool = sqlx::query_scalar("SELECT pg_try_advisory_lock($1)")
        .bind(BILLING_ADVISORY_LOCK)
        .fetch_one(&mut *lock_conn)
        .await?;
    if !locked {
        return Ok((0, 0));
    }

    let res = run_billing_inner(&state.db, state).await;
    let _ = sqlx::query("SELECT pg_advisory_unlock($1)")
        .bind(BILLING_ADVISORY_LOCK)
        .execute(&mut *lock_conn)
        .await;
    res
}

async fn run_billing_inner(pool: &PgPool, state: &AppState) -> AppResult<(usize, usize)> {
    let companies: Vec<String> = sqlx::query_scalar(
        "SELECT company_id FROM public.subscription WHERE status <> 'canceled' ORDER BY company_id",
    )
    .fetch_all(pool)
    .await?;

    let now = now_utc();
    let mut made = 0usize;
    let mut changed = 0usize;
    for company_id in companies {
        match run_company_cycle(state, &company_id, now).await {
            Ok((m, c)) => {
                if m {
                    made += 1;
                }
                if c {
                    changed += 1;
                }
            }
            Err(err) => {
                tracing::warn!(company = %company_id, error = %err, "billing cycle failed");
            }
        }
    }
    Ok((made, changed))
}

pub async fn run_company_cycle(
    state: &AppState,
    company_id: &str,
    now: DateTime<Utc>,
) -> AppResult<(bool, bool)> {
    let mut tx = state.db.begin().await?;
    let Some(mut s) = load_subscription(&mut tx, company_id, true).await? else {
        return Ok((false, false));
    };
    let made = generate_next_invoice(
        &mut tx,
        &s,
        state.settings.billing_invoice_days_before,
        now,
        &state.settings.web_url,
    )
    .await?;
    let changed = settle_subscription(&mut tx, &mut s, state.settings.billing_grace_days, now).await?;
    send_reminders(
        &mut tx,
        company_id,
        state.settings.billing_grace_days,
        now,
        &state.settings.web_url,
    )
    .await?;
    tx.commit().await?;
    if changed {
        state.access_cache.invalidate_tenant(&state.db, company_id).await;
    }
    Ok((made, changed))
}
