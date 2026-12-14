use chrono::{DateTime, Duration, NaiveDate, Utc};
use rust_decimal::Decimal;
use sqlx::{FromRow, Postgres, Transaction};
use uuid::Uuid;

use crate::core::{
    company_settings::CompanySettings,
    error::{AppError, AppResult},
    ids::today_brt,
};
use crate::routes::finance::service::{
    CARD_FEES_CATEGORY, DEBIT, Due, NewTitle, NewTransaction, Settlement, TRANSACTION_COLUMNS,
    TransactionRow, cancel_title_in_memory, category_by_code, create_document_title, load_title,
    persist_title_and_installments, post_transaction, reverse_transaction, scale2, settle_in_title,
    split_by_term, split_monthly, term_installments,
};

#[derive(Debug, Clone)]
pub struct Charge {
    pub source_type: String,
    pub source_id: Uuid,
    pub label: String,
    pub customer_id: Option<Uuid>,
    pub store_id: Uuid,
    pub issue_date: NaiveDate,
    pub payment_term_id: Option<Uuid>,
    pub total: Decimal,
    pub category_code: String,
    pub offline_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone)]
pub struct PaymentSpec {
    pub payment_method_id: Uuid,
    pub amount: Decimal,
    pub installments: i16,
    pub received_amount: Option<Decimal>,
    pub first_due_date: Option<NaiveDate>,
}

#[derive(Debug, Clone, FromRow)]
pub struct MethodInfo {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub financial_account_id: Option<Uuid>,
    pub fee_percent: Decimal,
    pub days_to_settle: i32,
    pub max_installments: i16,
    pub generates_receivable: bool,
    pub allows_change: bool,
    pub active: bool,
}

#[derive(Debug, Clone)]
pub struct SessionRef {
    pub id: Uuid,
    pub financial_account_id: Uuid,
    pub closed: bool,
}

#[derive(Debug, Clone)]
pub struct CheckedPayments {
    pub methods: Vec<MethodInfo>,
    pub change: Decimal,
    pub session: Option<SessionRef>,
}

pub async fn find_method(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
) -> AppResult<Option<MethodInfo>> {
    let row: Option<MethodInfo> = sqlx::query_as(
        r#"
        SELECT id, name, kind, financial_account_id, fee_percent, days_to_settle,
               max_installments, generates_receivable, allows_change, active
        FROM public.payment_method
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut **tx)
    .await?;
    Ok(row)
}

pub async fn find_open_session(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    store_id: Uuid,
) -> AppResult<Option<SessionRef>> {
    // FOR SHARE prevents closing the cash session while a sale takes its money.
    let row: Option<(Uuid, Uuid)> = sqlx::query_as(
        r#"
        SELECT id, financial_account_id
        FROM public.cash_session
        WHERE tenant_id = $1 AND operator_id = $2 AND store_id = $3 AND status = 'open'
        FOR SHARE
        "#,
    )
    .bind(tenant)
    .bind(actor)
    .bind(store_id)
    .fetch_optional(&mut **tx)
    .await?;
    Ok(row.map(|(id, financial_account_id)| SessionRef {
        id,
        financial_account_id,
        closed: false,
    }))
}

pub async fn require_open_session(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    store_id: Uuid,
) -> AppResult<SessionRef> {
    match find_open_session(tx, tenant, actor, store_id).await? {
        Some(s) => Ok(s),
        None => Err(AppError::conflict(
            "cash_session_required",
            "Abra o caixa nesta loja para receber em dinheiro.",
        )),
    }
}

pub async fn session_at(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    store_id: Uuid,
    at: DateTime<Utc>,
) -> AppResult<Option<SessionRef>> {
    // FOR UPDATE because a closed session may be updated by apply_late_cash.
    let row: Option<(Uuid, Uuid, String)> = sqlx::query_as(
        r#"
        SELECT id, financial_account_id, status
        FROM public.cash_session
        WHERE tenant_id = $1 AND operator_id = $2 AND store_id = $3
          AND opened_at <= $4 AND (closed_at IS NULL OR closed_at >= $4)
        ORDER BY opened_at DESC
        LIMIT 1
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(actor)
    .bind(store_id)
    .bind(at)
    .fetch_optional(&mut **tx)
    .await?;

    Ok(row.map(|(id, financial_account_id, status)| SessionRef {
        id,
        financial_account_id,
        closed: status == "closed",
    }))
}

pub async fn check_payments(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    charge: &Charge,
    payments: &[PaymentSpec],
) -> AppResult<CheckedPayments> {
    let mut methods = Vec::with_capacity(payments.len());
    let mut paid = Decimal::ZERO;
    let mut change = Decimal::ZERO;

    for (i, p) in payments.iter().enumerate() {
        let field = format!("payments[{i}].");
        let Some(method) = find_method(tx, tenant, p.payment_method_id).await? else {
            return Err(AppError::invalid(
                format!("{field}paymentMethodId"),
                "Forma de pagamento não encontrada ou inativa.",
            ));
        };
        if !method.active {
            return Err(AppError::invalid(
                format!("{field}paymentMethodId"),
                "Forma de pagamento não encontrada ou inativa.",
            ));
        }
        if p.installments > method.max_installments {
            return Err(AppError::invalid(
                format!("{field}installments"),
                format!("{} aceita até {} parcelas.", method.name, method.max_installments),
            ));
        }
        if method.generates_receivable && charge.customer_id.is_none() {
            return Err(AppError::invalid(
                "customerId",
                format!("{} exige o cliente.", method.name),
            ));
        }
        if let Some(received) = p.received_amount {
            if !method.allows_change {
                return Err(AppError::invalid(
                    format!("{field}receivedAmount"),
                    format!("{} não dá troco.", method.name),
                ));
            }
            if received < p.amount {
                return Err(AppError::invalid(
                    format!("{field}receivedAmount"),
                    "O valor recebido é menor que o pagamento.",
                ));
            }
            change += received - p.amount;
        }
        paid += p.amount;
        methods.push(method);
    }

    if paid != charge.total {
        return Err(AppError::invalid(
            "payments",
            format!(
                "A soma dos pagamentos ({}) deve ser igual ao total ({}).",
                paid.normalize(),
                charge.total.normalize()
            ),
        ));
    }

    let has_cash = methods.iter().any(|m| m.kind == "cash");
    let mut session = if let Some(at) = charge.offline_at {
        session_at(tx, tenant, actor, charge.store_id, at).await?
    } else {
        None
    };

    if session.is_none() {
        let required = if has_cash {
            let settings = CompanySettings::load(&mut **tx, tenant).await?;
            settings.require_cash_session
        } else {
            false
        };
        session = if required {
            Some(require_open_session(tx, tenant, actor, charge.store_id).await?)
        } else {
            find_open_session(tx, tenant, actor, charge.store_id).await?
        };
    }

    Ok(CheckedPayments {
        methods,
        change: scale2(change),
        session,
    })
}

async fn require_charge_category(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    code: &str,
    field: &str,
) -> AppResult<Uuid> {
    match category_by_code(tx, tenant, code).await? {
        Some(id) => Ok(id),
        None => Err(AppError::invalid(
            field,
            format!("O plano de contas não tem a categoria {code}."),
        )),
    }
}

pub async fn collect_payments(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    charge: &Charge,
    payments: &[PaymentSpec],
    checked: &CheckedPayments,
) -> AppResult<()> {
    for (i, (payment, method)) in payments.iter().zip(checked.methods.iter()).enumerate() {
        let field = format!("payments[{i}].");
        let category_id = require_charge_category(
            tx,
            tenant,
            &charge.category_code,
            &format!("{field}paymentMethodId"),
        )
        .await?;
        let description = format!("{} ({})", charge.label, method.name);
        let today = today_brt();

        if method.generates_receivable {
            let first = payment
                .first_due_date
                .unwrap_or_else(|| today + Duration::days(30));
            let dues = if let Some(term_id) = charge.payment_term_id {
                if payment.installments == 1 {
                    if let Some(terms) = term_installments(tx, tenant, term_id).await? {
                        split_by_term(payment.amount, &terms, charge.issue_date)?
                    } else {
                        split_monthly(payment.amount, payment.installments.max(1) as usize, first)?
                    }
                } else {
                    split_monthly(payment.amount, payment.installments.max(1) as usize, first)?
                }
            } else {
                split_monthly(payment.amount, payment.installments.max(1) as usize, first)?
            };

            create_document_title(
                tx,
                rev_id,
                tenant,
                actor,
                now,
                NewTitle {
                    kind: "receivable".to_string(),
                    partner_id: charge.customer_id,
                    description,
                    category_id,
                    cost_center_id: None,
                    store_id: Some(charge.store_id),
                    source_type: charge.source_type.clone(),
                    source_id: Some(charge.source_id),
                    dues,
                    payment_method_id: Some(method.id),
                    document_number: None,
                },
            )
            .await?;
            continue;
        }

        let in_session = if method.kind == "cash" {
            checked.session.as_ref()
        } else {
            None
        };
        let account_id = if let Some(s) = in_session {
            s.financial_account_id
        } else if let Some(acc) = method.financial_account_id {
            acc
        } else {
            return Err(AppError::invalid(
                format!("{field}paymentMethodId"),
                format!(
                    "{} não tem conta financeira: informe-a na forma de pagamento.",
                    method.name
                ),
            ));
        };

        let due = Due {
            due_date: today + Duration::days(method.days_to_settle.max(0) as i64),
            amount: payment.amount,
        };
        let mut twi = create_document_title(
            tx,
            rev_id,
            tenant,
            actor,
            now,
            NewTitle {
                kind: "receivable".to_string(),
                partner_id: charge.customer_id,
                description,
                category_id,
                cost_center_id: None,
                store_id: Some(charge.store_id),
                source_type: charge.source_type.clone(),
                source_id: Some(charge.source_id),
                dues: vec![due],
                payment_method_id: Some(method.id),
                document_number: None,
            },
        )
        .await?;

        let s = Settlement {
            account_id: Some(account_id),
            payment_method_id: Some(method.id),
            cash_session_id: in_session.map(|s| s.id),
            paid_at: Some(today),
            amount: None,
            interest: None,
            fine: None,
            discount: None,
        };
        settle_in_title(tx, tenant, actor, now, &mut twi, 0, &s, &field).await?;

        if method.fee_percent > Decimal::ZERO {
            let fee = scale2(payment.amount * method.fee_percent / Decimal::from(100));
            if fee > Decimal::ZERO {
                let fees_cat = category_by_code(tx, tenant, CARD_FEES_CATEGORY).await?;
                let mut fee_tx = NewTransaction::simple(
                    account_id,
                    DEBIT,
                    fee,
                    "fee",
                    format!("Taxa {} — {}", method.name, charge.label),
                );
                fee_tx.category_id = fees_cat;
                fee_tx.installment_id = Some(twi.installments[0].id);
                post_transaction(tx, tenant, actor, now, fee_tx).await?;
                twi.installments[0].fee_amount = fee;
            }
        }
        persist_title_and_installments(tx, rev_id, tenant, actor, now, &mut twi).await?;
    }
    Ok(())
}

/// Generates a single open receivable title from a payment term (used by Service Orders without direct payments).
pub async fn create_term_receivable(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    charge: &Charge,
    term_id: Uuid,
) -> AppResult<()> {
    if charge.customer_id.is_none() {
        return Err(AppError::invalid(
            "customerId",
            "A conta a receber exige o cliente.",
        ));
    }
    let category_id =
        require_charge_category(tx, tenant, &charge.category_code, "paymentTermId").await?;
    let terms = term_installments(tx, tenant, term_id)
        .await?
        .unwrap_or_default();
    let dues = split_by_term(charge.total, &terms, charge.issue_date)?;
    create_document_title(
        tx,
        rev_id,
        tenant,
        actor,
        now,
        NewTitle {
            kind: "receivable".to_string(),
            partner_id: charge.customer_id,
            description: charge.label.clone(),
            category_id,
            cost_center_id: None,
            store_id: Some(charge.store_id),
            source_type: charge.source_type.clone(),
            source_id: Some(charge.source_id),
            dues,
            payment_method_id: None,
            document_number: None,
        },
    )
    .await?;
    Ok(())
}

/// Undoes the financial side of a completed sale/OS: reverses immediate settlements/fees and cancels titles.
/// Rejects (409 `title_has_settlements`) if an open receivable already has manual settlements.
pub async fn undo_charges(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    source_type: &str,
    source_id: Uuid,
    reason: &str,
) -> AppResult<()> {
    let title_ids: Vec<Uuid> = sqlx::query_scalar(
        r#"
        SELECT id FROM public.financial_title
        WHERE tenant_id = $1 AND source_type = $2 AND source_id = $3
        ORDER BY number
        "#,
    )
    .bind(tenant)
    .bind(source_type)
    .bind(source_id)
    .fetch_all(&mut **tx)
    .await?;

    for tid in title_ids {
        let Some(twi) = load_title(&mut *tx, tenant, tid, true).await? else {
            continue;
        };
        let code = twi.title.code.clone();
        for inst in &twi.installments {
            let method = if let Some(pm_id) = inst.payment_method_id {
                find_method(tx, tenant, pm_id).await?
            } else {
                None
            };
            let sql = format!(
                "SELECT {TRANSACTION_COLUMNS} FROM public.financial_transaction \
                 WHERE tenant_id = $1 AND installment_id = $2 AND reversed_at IS NULL \
                   AND kind IN ('settlement', 'fee') \
                 ORDER BY id FOR UPDATE"
            );
            let txs: Vec<TransactionRow> = sqlx::query_as(&sql)
                .bind(tenant)
                .bind(inst.id)
                .fetch_all(&mut **tx)
                .await?;
            let is_receivable_method = method.as_ref().map(|m| m.generates_receivable).unwrap_or(true);
            if is_receivable_method && !txs.is_empty() {
                return Err(AppError::conflict(
                    "title_has_settlements",
                    format!("O título {code} já tem baixas: estorne-as antes de cancelar."),
                ));
            }
            for orig in &txs {
                reverse_transaction(tx, rev_id, tenant, actor, now, orig, reason).await?;
            }
        }
        // Reload after reversals and cancel the title.
        if let Some(mut reloaded) = load_title(&mut *tx, tenant, tid, true).await? {
            cancel_title_in_memory(&mut reloaded, Some(reason.to_string()), now)?;
            persist_title_and_installments(tx, rev_id, tenant, actor, now, &mut reloaded).await?;
        }
    }
    Ok(())
}
