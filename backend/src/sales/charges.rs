//! The money of a sale or a service order (04 §11.3): the payments must add up to the
//! total (cash may give change); cash needs the operator's open cash session in the store.
//! Each payment becomes a receivable of the document: open (store credit, bank slip) or
//! settled at once in the account of its method (cash in the session's), less the fee.

use chrono::{Days, NaiveDate};
use rust_decimal::Decimal;
use serde_json::Value;
use uuid::Uuid;

use crate::core::audit::Tx;
use crate::core::ids;
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource;
use crate::finance::TITLE;
use crate::finance::service::{self as finance, DEBIT, Due, NewTitle, Settlement, Transaction};
use crate::stock::service::{plain, scale};

/// What is charged: the document (sourceType, sourceId, label as "Venda PV-000001")
pub struct Charge {
    pub source_type: &'static str,
    pub source_id: Uuid,
    pub label: String,
    pub customer: Option<Uuid>,
    pub store: Uuid,
    pub issue_date: NaiveDate,
    pub payment_term: Option<Uuid>,
    pub total: Decimal,
    pub category_code: &'static str,
}

/// A payment of the document
#[derive(Clone, Debug)]
pub struct Payment {
    pub method: Option<Uuid>,
    pub amount: Decimal,
    pub installments: i64,
    pub received: Option<Decimal>,
    pub first_due_date: Option<NaiveDate>,
}

/// What the charges need of a payment method
#[derive(Clone, Debug, sqlx::FromRow)]
pub struct Method {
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

/// The open cash session a document joins
#[derive(Clone, Copy, Debug, sqlx::FromRow)]
pub struct Session {
    pub id: Uuid,
    pub financial_account_id: Uuid,
}

/// The checked payments: their methods, the change and the cash session they join
pub struct Checked {
    pub methods: Vec<Method>,
    pub change: Decimal,
    pub session: Option<Session>,
}

// Until the company settings exist (02 §11)
pub const REQUIRE_CASH_SESSION: bool = true;

pub async fn method(tx: &mut Tx, id: Uuid) -> ApiResult<Option<Method>> {
    let tenant = tx.tenant.clone();
    Ok(sqlx::query_as(
        "select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
         generates_receivable, allows_change, active from payment_method where tenant_id = $1 and id = $2",
    )
    .bind(&tenant)
    .bind(id)
    .fetch_optional(tx.db())
    .await?)
}

/// The installments of a payment term, None when there is no such term
pub async fn term(tx: &mut Tx, id: Uuid) -> ApiResult<Option<Value>> {
    let tenant = tx.tenant.clone();
    Ok(
        sqlx::query_scalar(
            "select installments from payment_term where tenant_id = $1 and id = $2",
        )
        .bind(&tenant)
        .bind(id)
        .fetch_optional(tx.db())
        .await?,
    )
}

pub async fn check(tx: &mut Tx, charge: &Charge, payments: &[Payment]) -> ApiResult<Checked> {
    let mut methods = vec![];
    let (mut paid, mut change) = (Decimal::ZERO, Decimal::ZERO);
    for (i, payment) in payments.iter().enumerate() {
        let field = format!("payments[{i}].");
        let found = match payment.method {
            Some(id) => method(tx, id).await?,
            None => None,
        };
        let method = found.filter(|m| m.active).ok_or_else(|| {
            Problem::field(
                format!("{field}paymentMethodId"),
                "Forma de pagamento não encontrada ou inativa.",
            )
        })?;
        if payment.installments > i64::from(method.max_installments) {
            let message = format!(
                "{} aceita até {} parcelas.",
                method.name, method.max_installments
            );
            return Err(Problem::field(format!("{field}installments"), message).into());
        }
        if method.generates_receivable && charge.customer.is_none() {
            return Err(
                Problem::field("customerId", format!("{} exige o cliente.", method.name)).into(),
            );
        }
        if let Some(received) = payment.received {
            if !method.allows_change {
                let message = format!("{} não dá troco.", method.name);
                return Err(Problem::field(format!("{field}receivedAmount"), message).into());
            }
            if received < payment.amount {
                return Err(Problem::field(
                    format!("{field}receivedAmount"),
                    "O valor recebido é menor que o pagamento.",
                )
                .into());
            }
            change += received - payment.amount;
        }
        paid += payment.amount;
        methods.push(method);
    }
    if paid != charge.total {
        let message = format!(
            "A soma dos pagamentos ({}) deve ser igual ao total ({}).",
            plain(paid),
            plain(charge.total)
        );
        return Err(Problem::field("payments", message).into());
    }
    // The document joins the operator's open session; its cash goes to the session's account
    let cash = methods.iter().any(|m| m.kind == "cash");
    let session = if cash && REQUIRE_CASH_SESSION {
        Some(open_session(tx, charge.store).await?)
    } else {
        find_session(tx, charge.store).await?
    };
    Ok(Checked {
        methods,
        change: scale(change, 2),
        session,
    })
}

/// The open cash session of the user in the store (409 cash_session_required)
pub async fn open_session(tx: &mut Tx, store: Uuid) -> ApiResult<Session> {
    find_session(tx, store).await?.ok_or_else(|| {
        Problem::conflict(
            "cash_session_required",
            "Abra o caixa nesta loja para receber em dinheiro.",
        )
        .into()
    })
}

pub async fn find_session(tx: &mut Tx, store: Uuid) -> ApiResult<Option<Session>> {
    let (tenant, operator) = (tx.tenant.clone(), tx.actor);
    // Shared: the session is not closed while a document takes its money
    Ok(sqlx::query_as(
        "select id, financial_account_id from cash_session where tenant_id = $1 and operator_id = $2
         and store_id = $3 and status = 'open' for share",
    )
    .bind(&tenant)
    .bind(operator)
    .bind(store)
    .fetch_optional(tx.db())
    .await?)
}

async fn category(tx: &mut Tx, charge: &Charge, field: &str) -> ApiResult<Uuid> {
    finance::category_by_code(tx, charge.category_code)
        .await?
        .ok_or_else(|| {
            Problem::field(
                field,
                format!(
                    "O plano de contas não tem a categoria {}.",
                    charge.category_code
                ),
            )
            .into()
        })
}

fn title<'a>(
    charge: &'a Charge,
    description: String,
    category: Uuid,
    dues: Vec<Due>,
    method: Option<Uuid>,
) -> NewTitle<'a> {
    NewTitle {
        kind: "receivable",
        partner: charge.customer,
        description,
        category: Some(category),
        store: Some(charge.store),
        source_type: charge.source_type,
        source_id: charge.source_id,
        dues,
        payment_method: method,
        document_number: None,
    }
}

pub async fn collect(
    tx: &mut Tx,
    charge: &Charge,
    payments: &[Payment],
    checked: &Checked,
) -> ApiResult<()> {
    for (i, (payment, method)) in payments.iter().zip(&checked.methods).enumerate() {
        collect_one(
            tx,
            charge,
            payment,
            method,
            checked.session,
            &format!("payments[{i}]."),
        )
        .await?;
    }
    Ok(())
}

/// Without payments: one receivable of the total, by the term from the issue date
pub async fn receivable(tx: &mut Tx, charge: &Charge, installments: &Value) -> ApiResult<()> {
    if charge.customer.is_none() {
        return Err(Problem::field("customerId", "A conta a receber exige o cliente.").into());
    }
    let category = category(tx, charge, "paymentTermId").await?;
    let dues = finance::split(charge.total, installments, charge.issue_date)?;
    finance::create_title(
        tx,
        title(charge, charge.label.clone(), category, dues, None),
    )
    .await?;
    Ok(())
}

async fn collect_one(
    tx: &mut Tx,
    charge: &Charge,
    payment: &Payment,
    method: &Method,
    session: Option<Session>,
    field: &str,
) -> ApiResult<()> {
    let category = category(tx, charge, &format!("{field}paymentMethodId")).await?;
    let description = format!("{} ({})", charge.label, method.name);
    let today = ids::today();
    let amount = payment.amount;
    if method.generates_receivable {
        let first = payment.first_due_date.unwrap_or(today + Days::new(30));
        let installments = match charge.payment_term {
            Some(id) if payment.installments == 1 => term(tx, id).await?,
            _ => None,
        };
        let dues = match installments {
            Some(installments) => finance::split(amount, &installments, charge.issue_date)?,
            None => finance::split_monthly(amount, payment.installments.max(1) as u32, first)?,
        };
        finance::create_title(
            tx,
            title(charge, description, category, dues, Some(method.id)),
        )
        .await?;
        return Ok(());
    }
    let in_session = session.filter(|_| method.kind == "cash");
    let account = match in_session {
        Some(session) => session.financial_account_id,
        None => method.financial_account_id.ok_or_else(|| {
            Problem::field(
                format!("{field}paymentMethodId"),
                format!(
                    "{} não tem conta financeira: informe-a na forma de pagamento.",
                    method.name
                ),
            )
        })?,
    };
    let due = Due {
        due_date: today + Days::new(method.days_to_settle.max(0) as u64),
        amount,
    };
    let stored = finance::create_title(
        tx,
        title(charge, description, category, vec![due], Some(method.id)),
    )
    .await?;
    let mut changed = stored.clone();
    let settlement = Settlement {
        account: Some(account),
        payment_method: Some(method.id),
        paid_at: Some(today),
        cash_session: in_session.map(|s| s.id),
        ..Settlement::default()
    };
    finance::settle(tx, &mut changed, 0, settlement, field).await?;
    if method.fee_percent > Decimal::ZERO {
        let fee = scale(amount * method.fee_percent / Decimal::from(100), 2);
        if fee > Decimal::ZERO {
            let fees = finance::category_by_code(tx, finance::CARD_FEES_CATEGORY).await?;
            let installment = changed.children[0][0].id;
            let label = format!("Taxa {} — {}", method.name, charge.label);
            let transaction = Transaction {
                category_id: fees,
                installment_id: installment,
                ..Transaction::new(account, DEBIT, fee, "fee", &label)
            };
            finance::post(tx, transaction).await?;
            finance::set(
                &mut changed.children[0][0],
                "feeAmount",
                crate::core::model::Val::Decimal(fee),
            );
        }
    }
    resource::write(tx, &stored, &mut changed).await
}

/// Undoes the money of the document: the settlements and fees made at once are reversed and
/// the titles cancelled. A receivable already (partly) paid stops it (409): reverse its
/// settlements first.
pub async fn undo(tx: &mut Tx, source_type: &str, source_id: Uuid, reason: &str) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    let source = source_type.to_string();
    let titles = resource::records(tx.db(), &TITLE, &tenant, |q| {
        q.push(" and source_type = ")
            .push_bind(source)
            .push(" and source_id = ")
            .push_bind(source_id)
            .push(" order by number");
    })
    .await?;
    for title in titles {
        let code = title.text("code").unwrap_or("").to_string();
        for row in &title.children[0] {
            let Some(installment) = row.id else { continue };
            let method = match finance::value(row, "paymentMethodId").as_uuid() {
                Some(id) => method(tx, id).await?,
                None => None,
            };
            let transactions: Vec<Transaction> = sqlx::query_as(sqlx::AssertSqlSafe(format!(
                "select {} from financial_transaction where tenant_id = $1 and installment_id = $2
                 and reversed_at is null and kind in ('settlement', 'fee') order by id for update",
                finance::TRANSACTION_COLUMNS
            )))
            .bind(&tenant)
            .bind(installment)
            .fetch_all(tx.db())
            .await?;
            if method.is_none_or(|m| m.generates_receivable) && !transactions.is_empty() {
                return Err(Problem::conflict(
                    "title_has_settlements",
                    format!("O título {code} já tem baixas: estorne-as antes de cancelar."),
                )
                .into());
            }
            for transaction in transactions {
                finance::reverse(tx, &transaction, Some(reason.to_string())).await?;
            }
        }
        // As the reversals left it
        if let Some(stored) = resource::find(tx.db(), &TITLE, &tenant, title.id(), true).await? {
            let mut changed = stored.clone();
            finance::cancel(&mut changed, Some(reason.to_string()), tx.now)?;
            resource::write(tx, &stored, &mut changed).await?;
        }
    }
    Ok(())
}
