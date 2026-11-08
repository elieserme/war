//! The only way money moves (04 §11.6): every transaction locks its account until the commit
//! of the caller's transaction, keeps its current balance and records the balance after it.
//! Titles, installments and their settlements and reversals are kept here too, through the
//! record of the title, so its history has every change. Also the agenda of the
//! installments, the entries of the accounts and their statement.

use chrono::NaiveDate;
use entity::{financial_installment, financial_title};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::{ActiveModelTrait, ColumnTrait, ConnectionTrait, DatabaseConnection, EntityTrait, FromQueryResult, IntoActiveModel,
    QueryFilter, QueryOrder};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::Validate;

use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Tx};
use crate::error::{Error, Result};
use crate::filters;
use crate::finance::{self, Accounts, CostCenters, InstallmentBody, TitleBody, TitleKept, Titles};
use crate::json::scaled;
use crate::partners::Partners;
use crate::payments::PaymentMethods;
use crate::rules;
use crate::stock::{Errors, at_least_zero, scale, stmt};
use crate::tenant;

/// Codes of the seeded chart of accounts (02 §11)
pub const SALES_CATEGORY: &str = "1.01";
pub const SERVICES_CATEGORY: &str = "1.02";
pub const PURCHASES_CATEGORY: &str = "2.01";
pub const CARD_FEES_CATEGORY: &str = "2.11";

pub const CREDIT: &str = "credit";
pub const DEBIT: &str = "debit";

/// An installment to be: its due date and amount
#[derive(Debug, Clone)]
pub struct Due {
    pub due_date: NaiveDate,
    pub amount: Decimal,
}

/// An entry of the statement of an account, as stored
#[derive(Debug, Clone, FromQueryResult)]
pub struct Transaction {
    pub id: Uuid,
    pub created_at: Instant,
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
    pub reversed_at: Option<Instant>,
    pub reconciled: bool,
    pub balance_after: Decimal,
}

const TRANSACTION_COLUMNS: &str = "id, created_at, created_by, account_id, direction, amount, transaction_date, description, \
    category_id, cost_center_id, partner_id, installment_id, principal_amount, interest_amount, fine_amount, \
    discount_amount, transfer_id, cash_session_id, kind, reversal_of, reversed_at, reconciled, balance_after";

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = FinancialTransaction)]
#[serde(rename_all = "camelCase")]
pub struct TransactionView {
    pub id: Uuid,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub created_at: Instant,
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
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub reversed_at: Option<Instant>,
    pub reconciled: bool,
    pub balance_after: String,
}

fn money(d: Option<Decimal>) -> Option<String> {
    d.map(|d| scaled(d, 2))
}

impl Transaction {
    pub fn view(&self) -> TransactionView {
        let t = self.clone();
        TransactionView {
            id: t.id, created_at: t.created_at, created_by: t.created_by, account_id: t.account_id, direction: t.direction,
            amount: scaled(t.amount, 2), transaction_date: t.transaction_date, description: t.description, category_id: t.category_id,
            cost_center_id: t.cost_center_id, partner_id: t.partner_id, installment_id: t.installment_id,
            principal_amount: money(t.principal_amount), interest_amount: money(t.interest_amount), fine_amount: money(t.fine_amount),
            discount_amount: money(t.discount_amount), transfer_id: t.transfer_id, cash_session_id: t.cash_session_id, kind: t.kind,
            reversal_of: t.reversal_of, reversed_at: t.reversed_at, reconciled: t.reconciled, balance_after: scaled(t.balance_after, 2),
        }
    }
}

/// A new entry of an account; `post` fills the balance and the stamps
#[derive(Debug, Clone, Default)]
pub struct NewTransaction {
    pub account_id: Uuid,
    pub direction: String,
    pub amount: Decimal,
    pub kind: String,
    pub description: String,
    /// Today when not given
    pub transaction_date: Option<NaiveDate>,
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
    pub reversal_of: Option<Uuid>,
}

impl NewTransaction {
    pub fn new(account: Uuid, direction: &str, amount: Decimal, kind: &str, description: &str) -> Self {
        NewTransaction { account_id: account, direction: direction.into(), amount, kind: kind.into(), description: description.into(), ..Default::default() }
    }
}

/// 422 on the field unless the account exists and is active
pub async fn require_account(tx: &Tx<'_>, id: Option<Uuid>, field: &str) -> Result<()> {
    let Some(id) = id else { return Err(Error::invalid(field, "Conta financeira não encontrada.")) };
    let row = tx.txn.query_one_raw(stmt("select active from financial_account where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), id.into()])).await?;
    match row {
        None => Err(Error::invalid(field, "Conta financeira não encontrada.")),
        Some(r) if !r.try_get_by_index::<bool>(0)? => Err(Error::invalid(field, "A conta financeira está inativa.")),
        Some(_) => Ok(()),
    }
}

/// A category of the seed by its code; none when the company removed or recoded it
pub async fn category_by_code(tx: &Tx<'_>, code: &str) -> Result<Option<Uuid>> {
    let row = tx.txn.query_one_raw(stmt("select id from financial_category where tenant_id = $1 and code = $2 order by id limit 1",
        vec![tx.tenant().into(), code.into()])).await?;
    Ok(row.map(|r| r.try_get_by_index::<Uuid>(0)).transpose()?)
}

/// Posts the transaction on its account: locks the account, moves its current balance and
/// records the balance after
pub async fn post(tx: &Tx<'_>, t: NewTransaction) -> Result<Transaction> {
    if t.amount <= Decimal::ZERO {
        return Err(Error::invalid("amount", "O valor deve ser maior que zero."));
    }
    let row = tx.txn.query_one_raw(stmt("select current_balance from financial_account where tenant_id = $1 and id = $2 for update",
        vec![tx.tenant().into(), t.account_id.into()])).await?;
    let Some(row) = row else { return Err(Error::invalid("accountId", "Conta financeira não encontrada.")) };
    let balance: Decimal = row.try_get_by_index(0)?;
    let amount = scale(t.amount, 2);
    let signed = if t.direction == CREDIT { amount } else { -amount };
    let after = scale(balance + signed, 2);
    tx.txn.execute_raw(stmt("update financial_account set current_balance = $1 where tenant_id = $2 and id = $3",
        vec![after.into(), tx.tenant().into(), t.account_id.into()])).await?;
    let id = Uuid::now_v7();
    tx.txn.execute_raw(stmt(&format!("insert into financial_transaction (tenant_id, {TRANSACTION_COLUMNS}) values \
        ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24)"),
        vec![
            tx.tenant().into(), id.into(), clock::now().into(), Some(tx.actor.user).into(), t.account_id.into(), t.direction.into(),
            amount.into(), t.transaction_date.unwrap_or_else(clock::today).into(), t.description.into(), t.category_id.into(),
            t.cost_center_id.into(), t.partner_id.into(), t.installment_id.into(), t.principal_amount.into(), t.interest_amount.into(),
            t.fine_amount.into(), t.discount_amount.into(), t.transfer_id.into(), t.cash_session_id.into(), t.kind.into(),
            t.reversal_of.into(), Option::<Instant>::None.into(), false.into(), after.into(),
        ])).await?;
    lock_transaction(tx, id).await?.ok_or(Error::NotFound)
}

/// The transaction, locked until the commit
pub async fn lock_transaction(tx: &Tx<'_>, id: Uuid) -> Result<Option<Transaction>> {
    Ok(Transaction::find_by_statement(stmt(&format!("select {TRANSACTION_COLUMNS} from financial_transaction \
        where tenant_id = $1 and id = $2 for update"), vec![tx.tenant().into(), id.into()])).one(&tx.txn).await?)
}

/// The installments of the title, in their order
pub async fn installments_of(tx: &Tx<'_>, title: Uuid) -> Result<Vec<financial_installment::Model>> {
    Ok(financial_installment::Entity::find()
        .filter(financial_installment::Column::TenantId.eq(tx.tenant()))
        .filter(financial_installment::Column::TitleId.eq(title))
        .order_by_asc(financial_installment::Column::InstallmentNumber)
        .order_by_asc(financial_installment::Column::Id)
        .all(&tx.txn)
        .await?)
}

pub(crate) async fn installment(tx: &Tx<'_>, id: Uuid) -> Result<Option<financial_installment::Model>> {
    Ok(financial_installment::Entity::find()
        .filter(financial_installment::Column::TenantId.eq(tx.tenant()))
        .filter(financial_installment::Column::Id.eq(id))
        .one(&tx.txn)
        .await?)
}

async fn save_installment(tx: &Tx<'_>, m: financial_installment::Model) -> Result<()> {
    let mut active = m.into_active_model();
    for c in [financial_installment::Column::PaidAmount, financial_installment::Column::InterestAmount,
        financial_installment::Column::FineAmount, financial_installment::Column::DiscountAmount, financial_installment::Column::Status,
        financial_installment::Column::PaidAt, financial_installment::Column::PaymentMethodId] {
        active.reset(c);
    }
    crud::stamp(&mut active, false, tx.actor);
    active.update(&tx.txn).await?;
    Ok(())
}

/// The card fee of the installment, posted apart
pub(crate) async fn set_fee(tx: &Tx<'_>, id: Uuid, fee: Decimal) -> Result<()> {
    let row = installment(tx, id).await?.ok_or(Error::NotFound)?;
    let mut active = row.into_active_model();
    active.fee_amount = Set(scale(fee, 2));
    crud::stamp(&mut active, false, tx.actor);
    active.update(&tx.txn).await?;
    Ok(())
}

/// The settlements and fees of the installment not reversed yet, locked
pub(crate) async fn open_entries(tx: &Tx<'_>, installment: Uuid) -> Result<Vec<Transaction>> {
    Ok(Transaction::find_by_statement(stmt(&format!("select {TRANSACTION_COLUMNS} from financial_transaction where tenant_id = $1 \
        and installment_id = $2 and reversed_at is null and kind in ('settlement', 'fee') order by id for update"),
        vec![tx.tenant().into(), installment.into()])).all(&tx.txn).await?)
}

/// The title with its status following its installments
pub async fn refreshed(tx: &Tx<'_>, title: &financial_title::Model) -> Result<financial_title::ActiveModel> {
    let rows = installments_of(tx, title.id).await?;
    let paid: Decimal = rows.iter().map(|r| r.paid_amount).sum();
    let mut active = title.clone().into_active_model();
    active.paid_amount = Set(scale(paid, 2));
    if title.status != "cancelled" {
        let status = if !rows.is_empty() && rows.iter().all(|r| r.status == "paid") {
            "paid"
        } else if rows.iter().any(|r| r.paid_amount > Decimal::ZERO) {
            "partial"
        } else {
            "open"
        };
        active.status = Set(status.into());
    }
    Ok(active)
}

/// The title of the installment, locked; none when the company has no such installment
async fn title_of(tx: &Tx<'_>, installment_id: Uuid) -> Result<Option<(financial_title::Model, financial_installment::Model)>> {
    let Some(row) = installment(tx, installment_id).await? else { return Ok(None) };
    let Some(title) = crud::find::<Titles>(&tx.txn, tx.tenant(), row.title_id, true).await? else { return Ok(None) };
    Ok(Some((title, row)))
}

/// Posts the opposite transaction (kind reversal), once; a settlement reopens its installment
pub async fn reverse(tx: &mut Tx<'_>, original: &Transaction, description: &str) -> Result<Transaction> {
    if original.kind == "reversal" {
        return Err(Error::Conflict("not_reversible", "Um estorno não é estornado.".into()));
    }
    if original.reversed_at.is_some() {
        return Err(Error::Conflict("already_reversed", "Este lançamento já foi estornado.".into()));
    }
    let direction = if original.direction == CREDIT { DEBIT } else { CREDIT };
    let description = if description.is_empty() { format!("Estorno: {}", original.description) } else { description.to_string() };
    let mut reversal = NewTransaction::new(original.account_id, direction, original.amount, "reversal", &description);
    reversal.category_id = original.category_id;
    reversal.cost_center_id = original.cost_center_id;
    reversal.partner_id = original.partner_id;
    reversal.installment_id = original.installment_id;
    reversal.transfer_id = original.transfer_id;
    reversal.cash_session_id = original.cash_session_id;
    reversal.reversal_of = Some(original.id);
    let posted = post(tx, reversal).await?;
    tx.txn.execute_raw(stmt("update financial_transaction set reversed_at = $1 where tenant_id = $2 and id = $3",
        vec![clock::now().into(), tx.tenant().into(), original.id.into()])).await?;
    if let (Some(installment_id), "settlement") = (original.installment_id, original.kind.as_str()) {
        let Some((title, _)) = title_of(tx, installment_id).await? else { return Err(Error::NotFound) };
        let original = original.clone();
        crud::edit::<Titles>(tx, &title, async |tx, title| {
            let mut row = installment(tx, installment_id).await?.ok_or(Error::NotFound)?;
            let less = |v: Decimal, by: Option<Decimal>| scale(v - by.unwrap_or_default(), 2);
            row.paid_amount = less(row.paid_amount, original.principal_amount);
            row.interest_amount = less(row.interest_amount, original.interest_amount);
            row.fine_amount = less(row.fine_amount, original.fine_amount);
            row.discount_amount = less(row.discount_amount, original.discount_amount);
            if row.status != "cancelled" {
                row.status = if row.paid_amount.is_zero() { "open" } else { "partial" }.into();
            }
            if row.paid_amount.is_zero() {
                row.paid_at = None;
            }
            save_installment(tx, row).await?;
            refreshed(tx, title).await
        })
        .await?;
    }
    Ok(posted)
}

/// A settlement of an installment: amount is the principal (none = what is left)
#[derive(Debug, Clone, Default)]
pub struct Settlement {
    pub account: Option<Uuid>,
    pub payment_method: Option<Uuid>,
    pub cash_session: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

/// Settles (part of) the installment of the title: the principal, plus interest and fine,
/// less the discount, enters (receivable) or leaves (payable) the account in one transaction.
/// `field` prefixes the errors of a batch item. The caller refreshes the title.
pub async fn settle(tx: &Tx<'_>, title: &financial_title::Model, mut row: financial_installment::Model, s: &Settlement, field: &str)
    -> Result<Transaction> {
    if title.status == "cancelled" || row.status == "cancelled" {
        return Err(Error::Conflict("invalid_status", format!("O título {} está cancelado.", title.code)));
    }
    if row.status == "paid" {
        return Err(Error::Conflict("invalid_status", "A parcela já está paga.".into()));
    }
    require_account(tx, s.account, &format!("{field}accountId")).await?;
    let remaining = row.amount - row.paid_amount;
    let principal = s.amount.unwrap_or(remaining);
    let (interest, fine, discount) = (s.interest.unwrap_or_default(), s.fine.unwrap_or_default(), s.discount.unwrap_or_default());
    if principal <= Decimal::ZERO || principal > remaining {
        return Err(Error::invalid(&format!("{field}amount"), format!("O valor deve ser maior que zero e até {}.", remaining.normalize())));
    }
    let paid = principal + interest + fine - discount;
    if paid <= Decimal::ZERO {
        return Err(Error::invalid(&format!("{field}discount"), "O desconto deve ser menor que o valor da baixa."));
    }
    let today = clock::today();
    let paid_at = s.paid_at.unwrap_or(today);
    if paid_at > today {
        return Err(Error::invalid(&format!("{field}paidAt"), "A data da baixa não pode ser futura."));
    }
    let direction = if title.kind == "receivable" { CREDIT } else { DEBIT };
    let description = format!("{} ({}/{})", title.description, row.installment_number, row.installments_count);
    let mut t = NewTransaction::new(s.account.unwrap_or_default(), direction, paid, "settlement", &description);
    t.transaction_date = Some(paid_at);
    t.category_id = Some(title.category_id);
    t.cost_center_id = title.cost_center_id;
    t.partner_id = title.partner_id;
    t.installment_id = Some(row.id);
    t.principal_amount = Some(scale(principal, 2));
    t.interest_amount = Some(scale(interest, 2));
    t.fine_amount = Some(scale(fine, 2));
    t.discount_amount = Some(scale(discount, 2));
    t.cash_session_id = s.cash_session;
    let posted = post(tx, t).await?;
    row.paid_amount = scale(row.paid_amount + principal, 2);
    row.interest_amount = scale(row.interest_amount + interest, 2);
    row.fine_amount = scale(row.fine_amount + fine, 2);
    row.discount_amount = scale(row.discount_amount + discount, 2);
    row.status = if row.paid_amount >= row.amount { "paid" } else { "partial" }.into();
    row.paid_at = Some(paid_at);
    if s.payment_method.is_some() {
        row.payment_method_id = s.payment_method;
    }
    save_installment(tx, row).await?;
    Ok(posted)
}

/// Settles the installment in the transaction, through the record of its title; `field`
/// prefixes the errors of a batch item
pub async fn settle_installment(tx: &mut Tx<'_>, id: Uuid, s: &Settlement, field: &str) -> Result<Transaction> {
    let Some((title, _)) = title_of(tx, id).await? else {
        if field.is_empty() {
            return Err(Error::NotFound);
        }
        return Err(Error::invalid(&format!("{field}installmentId"), "Parcela não encontrada."));
    };
    finance::require::<PaymentMethods>(tx, s.payment_method, &format!("{field}paymentMethodId"), "Forma de pagamento não encontrada.").await?;
    let mut posted = None;
    crud::edit::<Titles>(tx, &title, async |tx, title| {
        let row = installment(tx, id).await?.ok_or(Error::NotFound)?;
        posted = Some(settle(tx, title, row, s, field).await?);
        refreshed(tx, title).await
    })
    .await?;
    posted.ok_or(Error::NotFound)
}

/// The title cancelled, only without settlements (reverse them first); its installments too
pub async fn cancelled(tx: &Tx<'_>, title: &financial_title::Model, reason: Option<String>) -> Result<financial_title::ActiveModel> {
    if title.status == "cancelled" {
        return Ok(title.clone().into_active_model());
    }
    let rows = installments_of(tx, title.id).await?;
    if rows.iter().any(|r| r.paid_amount > Decimal::ZERO) {
        return Err(Error::Conflict("title_has_settlements", format!("O título {} tem baixas: estorne-as antes de cancelar.", title.code)));
    }
    for mut row in rows {
        row.status = "cancelled".into();
        save_installment(tx, row).await?;
    }
    let mut active = title.clone().into_active_model();
    active.status = Set("cancelled".into());
    active.cancelled_at = Set(Some(clock::now()));
    active.cancel_reason = Set(reason);
    Ok(active)
}

/// Cancels the title of a document in the transaction (its record keeps the history)
pub async fn cancel_title(tx: &mut Tx<'_>, title: &financial_title::Model, reason: Option<String>) -> Result<()> {
    let reason = reason.clone();
    crud::edit::<Titles>(tx, title, async |tx, title| cancelled(tx, title, reason).await).await?;
    Ok(())
}

/// What a document (a sale, a purchase receipt) says of its title
#[derive(Debug, Clone, Default)]
pub struct NewTitle {
    pub kind: String,
    pub partner: Option<Uuid>,
    pub description: String,
    pub category: Option<Uuid>,
    pub store: Option<Uuid>,
    pub source_type: String,
    pub source_id: Uuid,
    pub dues: Vec<Due>,
    pub payment_method: Option<Uuid>,
    pub document_number: Option<String>,
}

/// Creates the title of a document with its installments (number from the sequence), in the
/// order of the dues
pub async fn create_title(tx: &mut Tx<'_>, n: NewTitle) -> Result<financial_title::Model> {
    let total: Decimal = n.dues.iter().map(|d| d.amount).sum();
    let today = clock::today();
    let (number, code) = crud::next_number(tx, "financial_title").await?;
    let mut installments: Vec<InstallmentBody> = n.dues.iter().map(|d| InstallmentBody::of(d, n.payment_method)).collect();
    finance::number_installments(&mut installments);
    let body = TitleBody {
        kind: Some(n.kind), partner_id: n.partner, description: Some(n.description), category_id: n.category, cost_center_id: None,
        store_id: n.store, issue_date: Some(today), competence_date: Some(today), total_amount: Some(scale(total, 2)),
        document_number: n.document_number, notes: None, installments, payment_term_id: None, first_due_date: None,
        kept: TitleKept { number: Some(number), code: Some(code), status: Some("open".into()), source_type: Some(n.source_type),
            source_id: Some(n.source_id), ..Default::default() },
    };
    crud::insert::<Titles>(tx, Uuid::now_v7(), &body).await
}

/// The cents left go to the first; none may be zero
fn first_takes_the_cents(mut dues: Vec<Due>, left: Decimal) -> Result<Vec<Due>> {
    if !left.is_zero() && let Some(first) = dues.first_mut() {
        first.amount = scale(first.amount + left, 2);
    }
    if dues.iter().any(|d| d.amount <= Decimal::ZERO) {
        return Err(Error::invalid("installments", "O valor é pequeno demais para tantas parcelas."));
    }
    Ok(dues)
}

/// Splits the total by the installments of a term ([{days, percent}], 04 §11.6): each is its
/// percent of the total, due its days after start; the cents left go to the first
pub fn split(total: Decimal, terms: &serde_json::Value, start: NaiveDate) -> Result<Vec<Due>> {
    let mut dues = Vec::new();
    let mut given = Decimal::ZERO;
    for item in terms.as_array().into_iter().flatten() {
        let days = item["days"].as_i64().filter(|d| *d >= 0).unwrap_or(0);
        let percent = match &item["percent"] {
            serde_json::Value::String(s) => s.parse::<Decimal>().unwrap_or_default(),
            serde_json::Value::Number(n) => n.to_string().parse::<Decimal>().unwrap_or_default(),
            _ => Decimal::ZERO,
        };
        // Down, so what is left is never negative
        let amount = (total * percent / Decimal::ONE_HUNDRED).trunc_with_scale(2);
        dues.push(Due { due_date: start + chrono::Duration::days(days), amount });
        given += amount;
    }
    first_takes_the_cents(dues, total - given)
}

/// The date plus n months, on the last day of a shorter month
pub fn add_months(date: NaiveDate, n: u32) -> NaiveDate {
    date.checked_add_months(chrono::Months::new(n)).unwrap_or(date)
}

/// count equal monthly installments from first; the cents left go to the first
pub fn split_monthly(total: Decimal, count: u32, first: NaiveDate) -> Result<Vec<Due>> {
    let each = (total / Decimal::from(count.max(1))).trunc_with_scale(2);
    let dues = (0..count).map(|i| Due { due_date: add_months(first, i), amount: each }).collect();
    first_takes_the_cents(dues, total - each * Decimal::from(count))
}

/// The installments of the payment term; none when there is no such term
pub async fn term_installments(tx: &Tx<'_>, term: Uuid) -> Result<Option<serde_json::Value>> {
    let row = tx.txn.query_one_raw(stmt("select installments from payment_term where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), term.into()])).await?;
    Ok(row.map(|r| r.try_get_by_index::<serde_json::Value>(0)).transpose()?)
}

// ---- The agenda of the installments ----

const INSTALLMENTS_FROM: &str = " from financial_installment i join financial_title t on t.tenant_id = i.tenant_id and t.id = i.title_id \
    left join partner p on p.tenant_id = t.tenant_id and p.id = t.partner_id where i.tenant_id = $1";

const INSTALLMENT_COLUMNS: &str = "select i.id, t.id as title_id, t.code as title_code, t.kind, t.description, t.partner_id, \
    p.name as partner_name, t.category_id, i.installment_number, i.installments_count, i.due_date, i.amount, i.paid_amount, \
    i.status, i.paid_at, i.payment_method_id, t.source_type, t.source_id";

#[derive(Debug, FromQueryResult)]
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

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = FinancialInstallmentView)]
#[serde(rename_all = "camelCase")]
pub struct AgendaView {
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

impl From<AgendaRow> for AgendaView {
    fn from(r: AgendaRow) -> Self {
        let open = r.status == "open" || r.status == "partial";
        AgendaView {
            id: r.id, title_id: r.title_id, title_code: r.title_code, kind: r.kind, description: r.description,
            partner_id: r.partner_id, partner_name: r.partner_name, category_id: r.category_id,
            installment_number: r.installment_number, installments_count: r.installments_count, due_date: r.due_date,
            amount: scaled(r.amount, 2), paid_amount: scaled(r.paid_amount, 2), remaining: scaled(r.amount - r.paid_amount, 2),
            overdue: open && r.due_date < clock::today(), status: r.status, paid_at: r.paid_at,
            payment_method_id: r.payment_method_id, source_type: r.source_type, source_id: r.source_id,
        }
    }
}

type Page<T> = (Vec<T>, u64, u64, u64);

/// A query being built from the tenant ($1)
struct Query {
    sql: String,
    values: Vec<sea_orm::Value>,
}

impl Query {
    fn new(tenant: &str, sql: &str) -> Self {
        Query { sql: sql.into(), values: vec![tenant.to_string().into()] }
    }
    fn and(&mut self, sql: &str, value: impl Into<sea_orm::Value>) -> &mut Self {
        self.values.push(value.into());
        self.sql.push_str(&sql.replace('?', &format!("${}", self.values.len())));
        self
    }
    fn push(&mut self, sql: &str) -> &mut Self {
        self.sql.push_str(sql);
        self
    }
}

async fn count_of(db: &impl ConnectionTrait, q: &Query) -> Result<u64> {
    let row = db.query_one_raw(stmt(&q.sql, q.values.clone())).await?;
    Ok(row.map(|r| r.try_get_by_index::<i64>(0)).transpose()?.unwrap_or(0) as u64)
}

/// The installments by due date
pub async fn list_installments(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Page<AgendaView>> {
    actor.require("financial_titles.read")?;
    let (page, size) = filters::paging(params)?;
    let partner = filters::uuid_param(params, "partnerId")?;
    let category = filters::uuid_param(params, "categoryId")?;
    let from = filters::date_param(params, "dueFrom")?;
    let to = filters::date_param(params, "dueTo")?;
    let overdue = filters::flag(params, "overdue");
    let filter = |q: &mut Query| {
        for (column, name) in [("t.kind", "kind"), ("i.status", "status"), ("t.source_type", "sourceType")] {
            if let Some(v) = filters::text_param(params, name) {
                q.and(&format!(" and {column} = ?"), v);
            }
        }
        if let Some(p) = partner {
            q.and(" and t.partner_id = ?", p);
        }
        if let Some(c) = category {
            q.and(" and t.category_id = ?", c);
        }
        if let Some(f) = from {
            q.and(" and i.due_date >= ?", f);
        }
        if let Some(t) = to {
            q.and(" and i.due_date <= ?", t);
        }
        if let Some(text) = filters::text_param(params, "q").map(|t| t.trim().to_string()).filter(|t| !t.is_empty()) {
            let pattern = format!("%{}%", filters::escape_like(&text));
            q.and(" and (public.search_text(t.code) like public.search_text(?) escape '!'", pattern.clone());
            q.and(" or public.search_text(t.description) like public.search_text(?) escape '!'", pattern.clone());
            q.and(" or public.search_text(p.name) like public.search_text(?) escape '!')", pattern);
        }
        if overdue {
            q.and(" and i.due_date < ? and i.status in ('open', 'partial')", clock::today());
        }
    };
    let mut count = Query::new(&actor.tenant, &format!("select count(*){INSTALLMENTS_FROM}"));
    filter(&mut count);
    let mut sel = Query::new(&actor.tenant, &format!("{INSTALLMENT_COLUMNS}{INSTALLMENTS_FROM}"));
    filter(&mut sel);
    sel.push(" order by i.due_date, t.number, i.installment_number").and(" limit ?", size as i64).and(" offset ?", (page * size) as i64);
    let txn = tenant::read(db, &actor.tenant).await?;
    let total = count_of(&txn, &count).await?;
    let rows = AgendaRow::find_by_statement(stmt(&sel.sql, sel.values.clone())).all(&txn).await?;
    Ok((rows.into_iter().map(AgendaView::from).collect(), total, page, size))
}

async fn installment_view(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<AgendaView> {
    let mut q = Query::new(tenant, &format!("{INSTALLMENT_COLUMNS}{INSTALLMENTS_FROM}"));
    q.and(" and i.id = ?", id);
    AgendaRow::find_by_statement(stmt(&q.sql, q.values.clone())).one(db).await?.map(AgendaView::from).ok_or(Error::NotFound)
}

pub async fn one_installment(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<AgendaView> {
    actor.require("financial_titles.read")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let view = installment_view(&txn, &actor.tenant, id).await?;
    Ok(view)
}

fn check_amounts(errs: &mut Errors, prefix: &str, amount: Option<Decimal>, others: [(&str, Option<Decimal>); 3]) {
    if let Some(a) = amount {
        errs.rule(format!("{prefix}amount"), finance::check_money(&a));
    }
    for (name, value) in others {
        if let Some(v) = value {
            errs.rule(format!("{prefix}{name}"), at_least_zero(&v).and_then(|_| rules::digits(&v, 13, 2)));
        }
    }
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = Settle)]
#[serde(rename_all = "camelCase")]
pub struct SettleRequest {
    pub account_id: Option<Uuid>,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

pub async fn settle_one(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: SettleRequest) -> Result<AgendaView> {
    let mut errs = Errors::default();
    if r.account_id.is_none() {
        errs.add("accountId", rules::NULL);
    }
    check_amounts(&mut errs, "", r.amount, [("interest", r.interest), ("fine", r.fine), ("discount", r.discount)]);
    errs.check()?;
    actor.require("financial_titles.settle")?;
    let mut tx = Tx::begin(db, actor).await?;
    let s = Settlement { account: r.account_id, payment_method: r.payment_method_id, paid_at: r.paid_at, amount: r.amount,
        interest: r.interest, fine: r.fine, discount: r.discount, cash_session: None };
    settle_installment(&mut tx, id, &s, "").await?;
    tx.commit().await?;
    one_installment(db, actor, id).await
}

#[derive(Debug, Deserialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BatchItem {
    pub installment_id: Option<Uuid>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
}

/// Every item in the same account, method and date; all or none
#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SettleBatch {
    pub account_id: Option<Uuid>,
    pub payment_method_id: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub items: Option<Vec<Option<BatchItem>>>,
}

pub async fn settle_batch(db: &DatabaseConnection, actor: &Actor, b: SettleBatch) -> Result<Vec<AgendaView>> {
    let mut errs = Errors::default();
    if b.account_id.is_none() {
        errs.add("accountId", rules::NULL);
    }
    match &b.items {
        None => errs.add("items", rules::EMPTY),
        Some(items) if items.is_empty() => errs.add("items", rules::EMPTY),
        Some(items) if items.len() > 200 => errs.add("items", "tamanho deve ser entre 0 e 200"),
        _ => {}
    }
    for (i, item) in b.items.iter().flatten().enumerate() {
        let path = format!("items[{i}]");
        let Some(item) = item else {
            errs.add(path, rules::NULL);
            continue;
        };
        if item.installment_id.is_none() {
            errs.add(format!("{path}.installmentId"), rules::NULL);
        }
        check_amounts(&mut errs, &format!("{path}."), item.amount, [("interest", item.interest), ("fine", item.fine), ("discount", item.discount)]);
    }
    errs.check()?;
    actor.require("financial_titles.settle")?;
    let items: Vec<BatchItem> = b.items.unwrap_or_default().into_iter().flatten().collect();
    let mut tx = Tx::begin(db, actor).await?;
    // Locks in id order, as the stock does
    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|i| items[*i].installment_id);
    for i in order {
        let item = &items[i];
        let s = Settlement { account: b.account_id, payment_method: b.payment_method_id, paid_at: b.paid_at, amount: item.amount,
            interest: item.interest, fine: item.fine, discount: item.discount, cash_session: None };
        settle_installment(&mut tx, item.installment_id.unwrap_or_default(), &s, &format!("items[{i}].")).await?;
    }
    tx.commit().await?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let mut views = Vec::with_capacity(items.len());
    for item in &items {
        views.push(installment_view(&txn, &actor.tenant, item.installment_id.unwrap_or_default()).await?);
    }
    Ok(views)
}

// ---- Transactions ----

async fn transaction(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<Transaction> {
    Transaction::find_by_statement(stmt(&format!("select {TRANSACTION_COLUMNS} from financial_transaction where tenant_id = $1 and id = $2"),
        vec![tenant.into(), id.into()])).one(db).await?.ok_or(Error::NotFound)
}

/// The entries, newest first
pub async fn list_transactions(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Page<TransactionView>> {
    actor.require("financial_transactions.read")?;
    let (page, size) = filters::paging(params)?;
    let mut ids = Vec::new();
    for name in ["accountId", "categoryId", "cashSessionId"] {
        ids.push(filters::uuid_param(params, name)?);
    }
    let from = filters::date_param(params, "dateFrom")?;
    let to = filters::date_param(params, "dateTo")?;
    let filter = |q: &mut Query| {
        q.push(" from financial_transaction where tenant_id = $1");
        for (column, id) in ["account_id", "category_id", "cash_session_id"].iter().zip(&ids) {
            if let Some(id) = id {
                q.and(&format!(" and {column} = ?"), *id);
            }
        }
        for name in ["direction", "kind"] {
            if let Some(v) = filters::text_param(params, name) {
                q.and(&format!(" and {name} = ?"), v);
            }
        }
        if let Some(f) = from {
            q.and(" and transaction_date >= ?", f);
        }
        if let Some(t) = to {
            q.and(" and transaction_date <= ?", t);
        }
    };
    let mut count = Query::new(&actor.tenant, "select count(*)");
    filter(&mut count);
    let mut sel = Query::new(&actor.tenant, &format!("select {TRANSACTION_COLUMNS}"));
    filter(&mut sel);
    sel.push(" order by transaction_date desc, id desc").and(" limit ?", size as i64).and(" offset ?", (page * size) as i64);
    let txn = tenant::read(db, &actor.tenant).await?;
    let total = count_of(&txn, &count).await?;
    let rows = Transaction::find_by_statement(stmt(&sel.sql, sel.values.clone())).all(&txn).await?;
    Ok((rows.iter().map(Transaction::view).collect(), total, page, size))
}

pub async fn one_transaction(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<TransactionView> {
    actor.require("financial_transactions.read")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let t = transaction(&txn, &actor.tenant, id).await?;
    Ok(t.view())
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = FinancialEntry)]
#[serde(rename_all = "camelCase")]
pub struct Entry {
    pub account_id: Option<Uuid>,
    pub direction: Option<String>,
    pub amount: Option<Decimal>,
    pub transaction_date: Option<NaiveDate>,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub cost_center_id: Option<Uuid>,
    pub partner_id: Option<Uuid>,
}

/// An income or expense paid on the spot
pub async fn create_transaction(db: &DatabaseConnection, actor: &Actor, e: Entry) -> Result<TransactionView> {
    let mut errs = Errors::default();
    if e.account_id.is_none() {
        errs.add("accountId", rules::NULL);
    }
    match &e.direction {
        None => errs.add("direction", rules::NULL),
        Some(d) => errs.rule("direction", rules::one_of(d, "credit|debit")),
    }
    match &e.amount {
        None => errs.add("amount", rules::NULL),
        Some(a) => errs.rule("amount", finance::check_money(a)),
    }
    match e.description.as_deref().map(str::trim) {
        None | Some("") => errs.add("description", rules::BLANK),
        Some(d) if e.description.as_ref().is_some_and(|_| d.chars().count() > 255) => errs.add("description", "tamanho deve ser entre 0 e 255"),
        _ => {}
    }
    if e.category_id.is_none() {
        errs.add("categoryId", rules::NULL);
    }
    errs.check()?;
    actor.require("financial_transactions.create")?;
    let tx = Tx::begin(db, actor).await?;
    require_account(&tx, e.account_id, "accountId").await?;
    let credit = e.direction.as_deref() == Some(CREDIT);
    let (kind, direction) = if credit { ("income", CREDIT) } else { ("expense", DEBIT) };
    finance::require_category(&tx, e.category_id, Some(kind), "categoryId").await?;
    finance::require::<CostCenters>(&tx, e.cost_center_id, "costCenterId", "Centro de custo não encontrado.").await?;
    finance::require::<Partners>(&tx, e.partner_id, "partnerId", "Parceiro não encontrado.").await?;
    if e.transaction_date.is_some_and(|d| d > clock::today()) {
        return Err(Error::invalid("transactionDate", "A data não pode ser futura."));
    }
    let mut t = NewTransaction::new(e.account_id.unwrap_or_default(), direction, e.amount.unwrap_or_default(), "manual",
        e.description.as_deref().unwrap_or_default().trim());
    t.transaction_date = e.transaction_date;
    t.category_id = e.category_id;
    t.cost_center_id = e.cost_center_id;
    t.partner_id = e.partner_id;
    let posted = post(&tx, t).await?;
    tx.commit().await?;
    Ok(posted.view())
}

#[derive(Debug, Default, Deserialize, Validate, utoipa::ToSchema)]
pub struct ReverseRequest {
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
}

const CASH_KINDS: [&str; 5] = ["transfer", "cash_opening", "cash_withdrawal", "cash_supply", "cash_closing_adjustment"];

/// Reverses an entry: transfers are reversed by deleting them, and the cash session by its
/// own actions
pub async fn reverse_transaction(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: ReverseRequest) -> Result<TransactionView> {
    actor.require("financial_transactions.reverse")?;
    let mut tx = Tx::begin(db, actor).await?;
    let original = lock_transaction(&tx, id).await?.ok_or(Error::NotFound)?;
    if CASH_KINDS.contains(&original.kind.as_str()) {
        let message = if original.kind == "transfer" { "Exclua a transferência para estorná-la." } else { "Lançamentos do caixa não são estornados aqui." };
        return Err(Error::Conflict("not_reversible", message.into()));
    }
    let description = r.description.as_deref().map(str::trim).unwrap_or_default().to_string();
    let reversal = reverse(&mut tx, &original, &description).await?;
    tx.commit().await?;
    Ok(reversal.view())
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct Statement {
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

/// The statement of the days (the last 30 by default): the balance before them, the entries
/// by date and the balance at the end
pub async fn statement(db: &DatabaseConnection, actor: &Actor, id: Uuid, params: &[(String, String)]) -> Result<Statement> {
    let date_from = filters::date_param(params, "dateFrom")?;
    let date_to = filters::date_param(params, "dateTo")?;
    actor.require("financial_transactions.read")?;
    let to = date_to.unwrap_or_else(clock::today);
    let from = date_from.unwrap_or(to - chrono::Duration::days(29));
    let txn = tenant::read(db, &actor.tenant).await?;
    let account = crud::find::<Accounts>(&txn, &actor.tenant, id, false).await?.ok_or(Error::NotFound)?;
    if from > to {
        return Err(Error::invalid("dateFrom", "A data inicial deve ser até a final."));
    }
    let before: Option<Decimal> = txn.query_one_raw(stmt("select sum(case when direction = 'credit' then amount else -amount end) \
        from financial_transaction where tenant_id = $1 and account_id = $2 and transaction_date < $3",
        vec![actor.tenant.clone().into(), id.into(), from.into()])).await?.map(|r| r.try_get_by_index(0)).transpose()?.flatten();
    let list = Transaction::find_by_statement(stmt(&format!("select {TRANSACTION_COLUMNS} from financial_transaction \
        where tenant_id = $1 and account_id = $2 and transaction_date >= $3 and transaction_date <= $4 order by transaction_date, id"),
        vec![actor.tenant.clone().into(), id.into(), from.into(), to.into()])).all(&txn).await?;
    let credits: Decimal = list.iter().filter(|t| t.direction == CREDIT).map(|t| t.amount).sum();
    let debits: Decimal = list.iter().filter(|t| t.direction != CREDIT).map(|t| t.amount).sum();
    let opening = scale(account.opening_balance + before.unwrap_or_default(), 2);
    Ok(Statement {
        account_id: id, name: account.name, date_from: from, date_to: to, opening_balance: scaled(opening, 2),
        credits: scaled(credits, 2), debits: scaled(debits, 2), closing_balance: scaled(opening + credits - debits, 2),
        transactions: list.iter().map(Transaction::view).collect(),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::str::FromStr;

    fn d(s: &str) -> Decimal {
        Decimal::from_str(s).unwrap()
    }

    #[test]
    fn splits() {
        let start = NaiveDate::from_ymd_opt(2026, 1, 31).unwrap();
        let terms = serde_json::json!([{ "days": 0, "percent": "33.3333" }, { "days": 30, "percent": "33.3333" }, { "days": 60, "percent": "33.3334" }]);
        let dues = split(d("100"), &terms, start).unwrap();
        assert_eq!(dues.iter().map(|d| d.amount.to_string()).collect::<Vec<_>>(), ["33.34", "33.33", "33.33"]);
        let monthly = split_monthly(d("100"), 3, start).unwrap();
        assert_eq!(monthly[0].amount, d("33.34"));
        assert_eq!(monthly[1].due_date, NaiveDate::from_ymd_opt(2026, 2, 28).unwrap());
        assert!(split_monthly(d("0.02"), 3, start).is_err());
    }
}
