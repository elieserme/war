//! The money of a sale or a service order (04 §11.3): the payments must add up to the total
//! (cash may give change); cash needs the operator's open cash session in the store. Each
//! payment becomes a receivable of the document: open (store credit, bank slip) or settled at
//! once in the account of its method (cash in the session's), less the card fee.

use chrono::NaiveDate;
use entity::financial_title;
use rust_decimal::Decimal;
use sea_orm::{ColumnTrait, EntityTrait, FromQueryResult, QueryFilter, QueryOrder, QuerySelect};
use uuid::Uuid;

use crate::clock;
use crate::crud::{self, Tx};
use crate::error::{Error, Result};
use crate::finance::Titles;
use crate::ledger::{self, DEBIT, Due, NewTitle, NewTransaction, Settlement};
use crate::stock::{scale, stmt};

/// Until the company settings exist (02 §11)
pub const REQUIRE_CASH_SESSION: bool = true;

/// What is charged: the document, labelled as "Venda PV-000001"
#[derive(Debug, Clone)]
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
#[derive(Debug, Clone)]
pub struct Payment {
    pub method: Option<Uuid>,
    pub amount: Decimal,
    pub installments: i16,
    pub received: Option<Decimal>,
    pub first_due_date: Option<NaiveDate>,
}

/// What the charges need of a payment method
#[derive(Debug, Clone, FromQueryResult)]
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
#[derive(Debug, Clone, FromQueryResult)]
pub struct Session {
    pub id: Uuid,
    pub financial_account_id: Uuid,
}

/// The checked payments: their methods, the change and the cash session they join
#[derive(Debug, Clone)]
pub struct Checked {
    pub methods: Vec<Method>,
    pub change: Decimal,
    pub session: Option<Session>,
}

pub async fn find_method(tx: &Tx<'_>, id: Uuid) -> Result<Option<Method>> {
    Ok(Method::find_by_statement(stmt("select id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments, \
        generates_receivable, allows_change, active from payment_method where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), id.into()])).one(&tx.txn).await?)
}

pub async fn check_payments(tx: &Tx<'_>, charge: &Charge, payments: &[Payment]) -> Result<Checked> {
    let mut methods = Vec::with_capacity(payments.len());
    let (mut paid, mut change) = (Decimal::ZERO, Decimal::ZERO);
    for (i, payment) in payments.iter().enumerate() {
        let field = format!("payments[{i}].");
        let method = match payment.method {
            Some(id) => find_method(tx, id).await?,
            None => None,
        };
        let Some(method) = method.filter(|m| m.active) else {
            return Err(Error::invalid(&format!("{field}paymentMethodId"), "Forma de pagamento não encontrada ou inativa."));
        };
        if payment.installments > method.max_installments {
            return Err(Error::invalid(&format!("{field}installments"), format!("{} aceita até {} parcelas.", method.name, method.max_installments)));
        }
        if method.generates_receivable && charge.customer.is_none() {
            return Err(Error::invalid("customerId", format!("{} exige o cliente.", method.name)));
        }
        if let Some(received) = payment.received {
            if !method.allows_change {
                return Err(Error::invalid(&format!("{field}receivedAmount"), format!("{} não dá troco.", method.name)));
            }
            if received < payment.amount {
                return Err(Error::invalid(&format!("{field}receivedAmount"), "O valor recebido é menor que o pagamento."));
            }
            change += received - payment.amount;
        }
        paid += payment.amount;
        methods.push(method);
    }
    if paid != charge.total {
        return Err(Error::invalid("payments", format!("A soma dos pagamentos ({}) deve ser igual ao total ({}).",
            paid.normalize(), charge.total.normalize())));
    }
    // The document joins the operator's open session; its cash goes to the session's account
    let cash = methods.iter().any(|m| m.kind == "cash");
    let session = if cash && REQUIRE_CASH_SESSION { Some(open_session(tx, charge.store).await?) } else { find_session(tx, charge.store).await? };
    Ok(Checked { methods, change: scale(change, 2), session })
}

/// The open cash session of the user in the store (409 cash_session_required)
pub async fn open_session(tx: &Tx<'_>, store: Uuid) -> Result<Session> {
    find_session(tx, store).await?
        .ok_or_else(|| Error::Conflict("cash_session_required", "Abra o caixa nesta loja para receber em dinheiro.".into()))
}

pub async fn find_session(tx: &Tx<'_>, store: Uuid) -> Result<Option<Session>> {
    // Shared: the session is not closed while a document takes its money
    Ok(Session::find_by_statement(stmt("select id, financial_account_id from cash_session where tenant_id = $1 and operator_id = $2 \
        and store_id = $3 and status = 'open' for share", vec![tx.tenant().into(), tx.actor.user.into(), store.into()])).one(&tx.txn).await?)
}

async fn category(tx: &Tx<'_>, charge: &Charge, field: &str) -> Result<Uuid> {
    ledger::category_by_code(tx, charge.category_code).await?
        .ok_or_else(|| Error::invalid(field, format!("O plano de contas não tem a categoria {}.", charge.category_code)))
}

fn title(charge: &Charge, description: String, category: Uuid, dues: Vec<Due>, method: Option<Uuid>) -> NewTitle {
    NewTitle {
        kind: "receivable".into(), partner: charge.customer, description, category: Some(category), store: Some(charge.store),
        source_type: charge.source_type.into(), source_id: charge.source_id, dues, payment_method: method, document_number: None,
    }
}

pub async fn collect(tx: &mut Tx<'_>, charge: &Charge, payments: &[Payment], checked: &Checked) -> Result<()> {
    for (i, payment) in payments.iter().enumerate() {
        collect_one(tx, charge, payment, &checked.methods[i], checked.session.as_ref(), &format!("payments[{i}].")).await?;
    }
    Ok(())
}

/// Without payments, one receivable of the total by the term from the issue date
pub async fn receivable(tx: &mut Tx<'_>, charge: &Charge, installments: &serde_json::Value) -> Result<()> {
    if charge.customer.is_none() {
        return Err(Error::invalid("customerId", "A conta a receber exige o cliente."));
    }
    let category = category(tx, charge, "paymentTermId").await?;
    let dues = ledger::split(charge.total, installments, charge.issue_date)?;
    ledger::create_title(tx, title(charge, charge.label.clone(), category, dues, None)).await?;
    Ok(())
}

async fn collect_one(tx: &mut Tx<'_>, charge: &Charge, payment: &Payment, method: &Method, session: Option<&Session>, field: &str)
    -> Result<()> {
    let category = category(tx, charge, &format!("{field}paymentMethodId")).await?;
    let description = format!("{} ({})", charge.label, method.name);
    let today = clock::today();
    let amount = payment.amount;
    if method.generates_receivable {
        let first = payment.first_due_date.unwrap_or(today + chrono::Duration::days(30));
        let term = match (charge.payment_term, payment.installments) {
            (Some(term), 1) => ledger::term_installments(tx, term).await?,
            _ => None,
        };
        let dues = match term {
            Some(installments) => ledger::split(amount, &installments, charge.issue_date)?,
            None => ledger::split_monthly(amount, payment.installments.max(1) as u32, first)?,
        };
        ledger::create_title(tx, title(charge, description, category, dues, Some(method.id))).await?;
        return Ok(());
    }
    let in_session = session.filter(|_| method.kind == "cash");
    let account = match (in_session, method.financial_account_id) {
        (Some(s), _) => s.financial_account_id,
        (None, Some(a)) => a,
        (None, None) => return Err(Error::invalid(&format!("{field}paymentMethodId"),
            format!("{} não tem conta financeira: informe-a na forma de pagamento.", method.name))),
    };
    let due = Due { due_date: today + chrono::Duration::days(method.days_to_settle.max(0) as i64), amount };
    let stored = ledger::create_title(tx, title(charge, description, category, vec![due], Some(method.id))).await?;
    let s = Settlement { account: Some(account), payment_method: Some(method.id), paid_at: Some(today),
        cash_session: in_session.map(|s| s.id), ..Default::default() };
    let fee = scale(amount * method.fee_percent / Decimal::ONE_HUNDRED, 2);
    let fees = if fee > Decimal::ZERO { ledger::category_by_code(tx, ledger::CARD_FEES_CATEGORY).await? } else { None };
    crud::edit::<Titles>(tx, &stored, async |tx, title| {
        let row = ledger::installments_of(tx, title.id).await?.into_iter().next().ok_or(Error::NotFound)?;
        let installment = row.id;
        ledger::settle(tx, title, row, &s, field).await?;
        if fee > Decimal::ZERO {
            let mut t = NewTransaction::new(account, DEBIT, fee, "fee", &format!("Taxa {} — {}", method.name, charge.label));
            t.category_id = fees;
            t.installment_id = Some(installment);
            ledger::post(tx, t).await?;
            ledger::set_fee(tx, installment, fee).await?;
        }
        ledger::refreshed(tx, title).await
    })
    .await?;
    Ok(())
}

/// Undoes the money of the document: the settlements and fees made at once are reversed and
/// the titles cancelled. A receivable already (partly) paid stops it (409): reverse its
/// settlements first.
pub async fn undo(tx: &mut Tx<'_>, source_type: &str, source_id: Uuid, reason: &str) -> Result<()> {
    let titles = financial_title::Entity::find()
        .filter(financial_title::Column::TenantId.eq(tx.tenant()))
        .filter(financial_title::Column::SourceType.eq(source_type))
        .filter(financial_title::Column::SourceId.eq(source_id))
        .order_by_asc(financial_title::Column::Number)
        .lock_exclusive()
        .all(&tx.txn)
        .await?;
    for t in titles {
        for row in ledger::installments_of(tx, t.id).await? {
            let method = match row.payment_method_id {
                Some(id) => find_method(tx, id).await?,
                None => None,
            };
            let entries = ledger::open_entries(tx, row.id).await?;
            if method.as_ref().is_none_or(|m| m.generates_receivable) && !entries.is_empty() {
                return Err(Error::Conflict("title_has_settlements", format!("O título {} já tem baixas: estorne-as antes de cancelar.", t.code)));
            }
            for entry in &entries {
                ledger::reverse(tx, entry, reason).await?;
            }
        }
        // As the reversals left it
        let tenant = tx.tenant().to_string();
        if let Some(stored) = crud::find::<Titles>(&tx.txn, &tenant, t.id, true).await? {
            ledger::cancel_title(tx, &stored, Some(reason.to_string())).await?;
        }
    }
    Ok(())
}

