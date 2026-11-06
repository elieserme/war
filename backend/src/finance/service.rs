//! The only way money moves (04 §11.6): every transaction locks its account until the
//! commit of the caller's transaction, keeps its current balance and records the balance
//! after it. Titles, installments and their settlements and reversals are kept here too,
//! through the record of the title, so its history has every change as in the Java API.

use crate::core::db::sql::*;
use crate::entities::company::{
    financial_account, financial_category, financial_installment, financial_transaction,
};
use chrono::{Days, Months, NaiveDate, Utc};
use rust_decimal::{Decimal, RoundingStrategy};
use serde_json::{Value, json};
use uuid::Uuid;

use super::{CATEGORY, TITLE};
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::ids;
use crate::core::json::{decimal, instant};
use crate::core::model::{ChildRecord, Record, Val};
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource;
use crate::stock::service::{plain, scale};

// Codes of the seeded chart of accounts (02 §11)
pub const SALES_CATEGORY: &str = "1.01";
pub const SERVICES_CATEGORY: &str = "1.02";
pub const PURCHASES_CATEGORY: &str = "2.01";
pub const CARD_FEES_CATEGORY: &str = "2.11";

pub const CREDIT: &str = "credit";
pub const DEBIT: &str = "debit";

/// An installment to be: its due date and amount
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Due {
    pub due_date: NaiveDate,
    pub amount: Decimal,
}

/// A settlement of an installment: amount is the principal (None = what is left)
#[derive(Clone, Copy, Debug, Default)]
pub struct Settlement {
    pub account: Option<Uuid>,
    pub payment_method: Option<Uuid>,
    pub paid_at: Option<NaiveDate>,
    pub amount: Option<Decimal>,
    pub interest: Option<Decimal>,
    pub fine: Option<Decimal>,
    pub discount: Option<Decimal>,
    pub cash_session: Option<Uuid>,
}

/// An entry of the statement of an account, as stored and answered
#[derive(Clone, Debug, Default, sea_orm::FromQueryResult)]
pub struct Transaction {
    pub id: Uuid,
    pub created_at: chrono::DateTime<Utc>,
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
    pub reversed_at: Option<chrono::DateTime<Utc>>,
    pub reconciled: bool,
    pub balance_after: Decimal,
}

crate::from_row!(Transaction);

pub const TRANSACTION_COLUMNS: &str = "id, created_at, created_by, account_id, direction, amount, transaction_date, description,
    category_id, cost_center_id, partner_id, installment_id, principal_amount, interest_amount, fine_amount,
    discount_amount, transfer_id, cash_session_id, kind, reversal_of, reversed_at, reconciled, balance_after";

impl From<&Transaction> for financial_transaction::ActiveModel {
    fn from(t: &Transaction) -> Self {
        financial_transaction::Model {
            id: t.id,
            created_at: t.created_at,
            created_by: t.created_by,
            account_id: t.account_id,
            direction: t.direction.clone(),
            amount: t.amount,
            transaction_date: t.transaction_date,
            description: t.description.clone(),
            category_id: t.category_id,
            cost_center_id: t.cost_center_id,
            partner_id: t.partner_id,
            installment_id: t.installment_id,
            principal_amount: t.principal_amount,
            interest_amount: t.interest_amount,
            fine_amount: t.fine_amount,
            discount_amount: t.discount_amount,
            transfer_id: t.transfer_id,
            cash_session_id: t.cash_session_id,
            kind: t.kind.clone(),
            reversal_of: t.reversal_of,
            reversed_at: t.reversed_at,
            reconciled: t.reconciled,
            balance_after: t.balance_after,
        }
        .into()
    }
}

impl Transaction {
    /// A new entry of the account; post fills the balance and the stamps
    pub fn new(
        account: Uuid,
        direction: &str,
        amount: Decimal,
        kind: &str,
        description: &str,
    ) -> Transaction {
        Transaction {
            account_id: account,
            direction: direction.to_string(),
            amount,
            kind: kind.to_string(),
            description: description.to_string(),
            ..Transaction::default()
        }
    }

    // credit adds, debit takes
    pub fn signed(&self) -> Decimal {
        if self.direction == CREDIT {
            self.amount
        } else {
            -self.amount
        }
    }

    pub fn to_json(&self) -> Value {
        let money =
            |value: Option<Decimal>| value.map(|v| json!(decimal(&v, 2))).unwrap_or(Value::Null);
        json!({
            "id": self.id,
            "createdAt": instant(&self.created_at),
            "createdBy": self.created_by,
            "accountId": self.account_id,
            "direction": self.direction,
            "amount": decimal(&self.amount, 2),
            "transactionDate": self.transaction_date.to_string(),
            "description": self.description,
            "categoryId": self.category_id,
            "costCenterId": self.cost_center_id,
            "partnerId": self.partner_id,
            "installmentId": self.installment_id,
            "principalAmount": money(self.principal_amount),
            "interestAmount": money(self.interest_amount),
            "fineAmount": money(self.fine_amount),
            "discountAmount": money(self.discount_amount),
            "transferId": self.transfer_id,
            "cashSessionId": self.cash_session_id,
            "kind": self.kind,
            "reversalOf": self.reversal_of,
            "reversedAt": self.reversed_at.map(|at| instant(&at)),
            "reconciled": self.reconciled,
            "balanceAfter": decimal(&self.balance_after, 2),
        })
    }
}

/// 422 on field unless the account exists and is active
pub async fn require_account(tx: &mut Tx, id: Option<Uuid>, field: &str) -> ApiResult<()> {
    let active: Option<bool> = match id {
        Some(id) => {
            financial_account::Entity::find_by_id(id)
                .select_only()
                .column(financial_account::Column::Active)
                .into_tuple()
                .one(tx.db())
                .await?
        }
        None => None,
    };
    match active {
        None => Err(Problem::field(field, "Conta financeira não encontrada.").into()),
        Some(false) => Err(Problem::field(field, "A conta financeira está inativa.").into()),
        Some(true) => Ok(()),
    }
}

/// 422 on field unless the category exists and, when kind is given, is of it
pub async fn require_category(
    tx: &mut Tx,
    id: Option<Uuid>,
    kind: Option<&str>,
    field: &str,
) -> ApiResult<()> {
    let found = match id {
        Some(id) => resource::find(tx.db(), &CATEGORY, id, false).await?,
        None => None,
    };
    let Some(category) = found else {
        return Err(Problem::field(field, "Categoria financeira não encontrada.").into());
    };
    if let Some(kind) = kind
        && category.text("kind") != Some(kind)
    {
        let message = if kind == "income" {
            "Informe uma categoria de receita."
        } else {
            "Informe uma categoria de despesa."
        };
        return Err(Problem::field(field, message).into());
    }
    Ok(())
}

/// A category of the seed by its code; None when the company removed or recoded it
pub async fn category_by_code(tx: &mut Tx, code: &str) -> ApiResult<Option<Uuid>> {
    Ok(financial_category::Entity::find()
        .select_only()
        .column(financial_category::Column::Id)
        .filter(financial_category::Column::Code.eq(code))
        .order_by_asc(financial_category::Column::Id)
        .into_tuple()
        .one(tx.db())
        .await?)
}

/// Posts the transaction on its account: locks the account, moves its current balance and
/// records the balance after. The caller fills the rest.
pub async fn post(tx: &mut Tx, mut transaction: Transaction) -> ApiResult<Transaction> {
    if transaction.amount <= Decimal::ZERO {
        return Err(Problem::field("amount", "O valor deve ser maior que zero.").into());
    }
    let balance: Option<Decimal> = financial_account::Entity::find_by_id(transaction.account_id)
        .select_only()
        .column(financial_account::Column::CurrentBalance)
        .lock_exclusive()
        .into_tuple()
        .one(tx.db())
        .await?;
    let balance =
        balance.ok_or_else(|| Problem::field("accountId", "Conta financeira não encontrada."))?;
    transaction.amount = scale(transaction.amount, 2);
    transaction.balance_after = scale(balance + transaction.signed(), 2);
    financial_account::Entity::update_many()
        .col_expr(
            financial_account::Column::CurrentBalance,
            Expr::val(transaction.balance_after),
        )
        .filter(financial_account::Column::Id.eq(transaction.account_id))
        .exec(tx.db())
        .await?;
    transaction.id = ids::new_id();
    transaction.created_at = tx.now;
    transaction.created_by = Some(tx.actor);
    if transaction.transaction_date == NaiveDate::default() {
        transaction.transaction_date = ids::today();
    }
    financial_transaction::Entity::insert(financial_transaction::ActiveModel::from(&transaction))
        .exec_without_returning(tx.db())
        .await?;
    Ok(transaction)
}

/// The transaction of the company, locked until the commit
pub async fn lock_transaction(tx: &mut Tx, id: Uuid) -> ApiResult<Option<Transaction>> {
    Ok(financial_transaction::Entity::find_by_id(id)
        .lock_exclusive()
        .into_model::<Transaction>()
        .one(tx.db())
        .await?)
}

/// The opposite transaction (kind reversal), once; a settlement reopens its installment
pub async fn reverse(
    tx: &mut Tx,
    original: &Transaction,
    description: Option<String>,
) -> ApiResult<Transaction> {
    if original.kind == "reversal" {
        return Err(Problem::conflict("not_reversible", "Um estorno não é estornado.").into());
    }
    if original.reversed_at.is_some() {
        return Err(
            Problem::conflict("already_reversed", "Este lançamento já foi estornado.").into(),
        );
    }
    let direction = if original.direction == CREDIT {
        DEBIT
    } else {
        CREDIT
    };
    let reversal = Transaction {
        category_id: original.category_id,
        cost_center_id: original.cost_center_id,
        partner_id: original.partner_id,
        installment_id: original.installment_id,
        transfer_id: original.transfer_id,
        cash_session_id: original.cash_session_id,
        reversal_of: Some(original.id),
        ..Transaction::new(
            original.account_id,
            direction,
            original.amount,
            "reversal",
            &description.unwrap_or_else(|| format!("Estorno: {}", original.description)),
        )
    };
    let reversal = post(tx, reversal).await?;
    financial_transaction::Entity::update_many()
        .col_expr(financial_transaction::Column::ReversedAt, Expr::val(tx.now))
        .filter(financial_transaction::Column::Id.eq(original.id))
        .exec(tx.db())
        .await?;
    if let (Some(installment), "settlement") = (original.installment_id, original.kind.as_str()) {
        let (existing, mut title, at) = title_of(tx, installment).await?;
        let row = &mut title.children[0][at];
        let less = |row: &ChildRecord, name: &str, by: Option<Decimal>| {
            scale(money(row, name) - by.unwrap_or_default(), 2)
        };
        let paid = less(row, "paidAmount", original.principal_amount);
        let interest = less(row, "interestAmount", original.interest_amount);
        let fine = less(row, "fineAmount", original.fine_amount);
        let discount = less(row, "discountAmount", original.discount_amount);
        set(row, "paidAmount", Val::Decimal(paid));
        set(row, "interestAmount", Val::Decimal(interest));
        set(row, "fineAmount", Val::Decimal(fine));
        set(row, "discountAmount", Val::Decimal(discount));
        if text(row, "status") != "cancelled" {
            set(
                row,
                "status",
                Val::Text(if paid.is_zero() { "open" } else { "partial" }.into()),
            );
        }
        if paid.is_zero() {
            set(row, "paidAt", Val::Null);
        }
        refresh(&mut title);
        resource::write(tx, &existing, &mut title).await?;
    }
    Ok(reversal)
}

fn position(name: &str) -> usize {
    TITLE.children[0]
        .fields
        .iter()
        .position(|f| f.name == name)
        .unwrap_or_else(|| panic!("no {name}"))
}

pub fn value<'a>(row: &'a ChildRecord, name: &str) -> &'a Val {
    &row.values[position(name)]
}

pub fn set(row: &mut ChildRecord, name: &str, value: Val) {
    row.values[position(name)] = value;
}

pub fn money(row: &ChildRecord, name: &str) -> Decimal {
    value(row, name).as_decimal().unwrap_or_default()
}

pub fn text<'a>(row: &'a ChildRecord, name: &str) -> &'a str {
    value(row, name).as_text().unwrap_or("")
}

/// The title of the installment, locked: (as stored, a copy to change, the index of the
/// installment); None when the company has no such installment
pub async fn find_title_of(
    tx: &mut Tx,
    installment: Uuid,
) -> ApiResult<Option<(Record, Record, usize)>> {
    let title: Option<Uuid> = financial_installment::Entity::find_by_id(installment)
        .select_only()
        .column(financial_installment::Column::TitleId)
        .into_tuple()
        .one(tx.db())
        .await?;
    let Some(title) = title else { return Ok(None) };
    let Some(existing) = resource::find(tx.db(), &TITLE, title, true).await? else {
        return Ok(None);
    };
    let at = existing.children[0]
        .iter()
        .position(|row| row.id == Some(installment))
        .unwrap_or_default();
    let copy = existing.clone();
    Ok(Some((existing, copy, at)))
}

async fn title_of(tx: &mut Tx, installment: Uuid) -> ApiResult<(Record, Record, usize)> {
    find_title_of(tx, installment)
        .await?
        .ok_or_else(|| Problem::not_found().into())
}

/// Settles (part of) the installment at of the title: the principal, plus interest and fine,
/// less the discount, enters (receivable) or leaves (payable) the account in one transaction
pub async fn settle(
    tx: &mut Tx,
    title: &mut Record,
    at: usize,
    settlement: Settlement,
    field: &str,
) -> ApiResult<Transaction> {
    let code = title.text("code").unwrap_or("").to_string();
    let row = &title.children[0][at];
    if title.text("status") == Some("cancelled") || text(row, "status") == "cancelled" {
        return Err(Problem::conflict(
            "invalid_status",
            format!("O título {code} está cancelado."),
        )
        .into());
    }
    if text(row, "status") == "paid" {
        return Err(Problem::conflict("invalid_status", "A parcela já está paga.").into());
    }
    require_account(tx, settlement.account, &format!("{field}accountId")).await?;
    let remaining = money(row, "amount") - money(row, "paidAmount");
    let principal = settlement.amount.unwrap_or(remaining);
    let interest = settlement.interest.unwrap_or_default();
    let fine = settlement.fine.unwrap_or_default();
    let discount = settlement.discount.unwrap_or_default();
    if principal <= Decimal::ZERO || principal > remaining {
        let message = format!(
            "O valor deve ser maior que zero e até {}.",
            plain(remaining)
        );
        return Err(Problem::field(format!("{field}amount"), message).into());
    }
    let paid = principal + interest + fine - discount;
    if paid <= Decimal::ZERO {
        return Err(Problem::field(
            format!("{field}discount"),
            "O desconto deve ser menor que o valor da baixa.",
        )
        .into());
    }
    let today = ids::today();
    let paid_at = settlement.paid_at.unwrap_or(today);
    if paid_at > today {
        return Err(Problem::field(
            format!("{field}paidAt"),
            "A data da baixa não pode ser futura.",
        )
        .into());
    }
    let number = value(row, "installmentNumber").as_int().unwrap_or_default();
    let count = value(row, "installmentsCount").as_int().unwrap_or_default();
    let receivable = title.text("kind") == Some("receivable");
    let transaction = Transaction {
        transaction_date: paid_at,
        category_id: title.uuid("categoryId"),
        cost_center_id: title.uuid("costCenterId"),
        partner_id: title.uuid("partnerId"),
        installment_id: row.id,
        principal_amount: Some(scale(principal, 2)),
        interest_amount: Some(scale(interest, 2)),
        fine_amount: Some(scale(fine, 2)),
        discount_amount: Some(scale(discount, 2)),
        cash_session_id: settlement.cash_session,
        ..Transaction::new(
            settlement.account.unwrap_or_default(),
            if receivable { CREDIT } else { DEBIT },
            paid,
            "settlement",
            &format!(
                "{} ({number}/{count})",
                title.text("description").unwrap_or("")
            ),
        )
    };
    let transaction = post(tx, transaction).await?;
    let row = &mut title.children[0][at];
    let more = |row: &ChildRecord, name: &str, by: Decimal| scale(money(row, name) + by, 2);
    let paid_amount = more(row, "paidAmount", principal);
    let (interest, fine, discount) = (
        more(row, "interestAmount", interest),
        more(row, "fineAmount", fine),
        more(row, "discountAmount", discount),
    );
    let status = if paid_amount >= money(row, "amount") {
        "paid"
    } else {
        "partial"
    };
    set(row, "paidAmount", Val::Decimal(paid_amount));
    set(row, "interestAmount", Val::Decimal(interest));
    set(row, "fineAmount", Val::Decimal(fine));
    set(row, "discountAmount", Val::Decimal(discount));
    set(row, "status", Val::Text(status.into()));
    set(row, "paidAt", Val::Date(paid_at));
    if let Some(method) = settlement.payment_method {
        set(row, "paymentMethodId", Val::Uuid(method));
    }
    refresh(title);
    Ok(transaction)
}

/// The status of the title follows its installments
pub fn refresh(title: &mut Record) {
    let rows = &title.children[0];
    let paid: Decimal = rows.iter().map(|row| money(row, "paidAmount")).sum();
    let all = rows.iter().all(|row| text(row, "status") == "paid");
    let any = rows
        .iter()
        .any(|row| money(row, "paidAmount") > Decimal::ZERO);
    title.set("paidAmount", Val::Decimal(scale(paid, 2)));
    if title.text("status") == Some("cancelled") {
        return;
    }
    title.set(
        "status",
        Val::Text(
            if all {
                "paid"
            } else if any {
                "partial"
            } else {
                "open"
            }
            .into(),
        ),
    );
}

/// Gives the installments of the title their number and count, in their order
pub fn number_installments(title: &mut Record) {
    let count = title.children[0].len() as i64;
    for (i, row) in title.children[0].iter_mut().enumerate() {
        set(row, "installmentNumber", Val::Int(i as i64 + 1));
        set(row, "installmentsCount", Val::Int(count));
    }
}

/// A new installment, open, of the due
pub fn installment(due: Due, payment_method: Option<Uuid>) -> ChildRecord {
    let child = &TITLE.children[0];
    let mut row = ChildRecord {
        id: Some(ids::new_id()),
        values: child.fields.iter().map(|f| f.default_value()).collect(),
    };
    set(&mut row, "dueDate", Val::Date(due.due_date));
    set(&mut row, "amount", Val::Decimal(scale(due.amount, 2)));
    set(
        &mut row,
        "paymentMethodId",
        payment_method.map(Val::Uuid).unwrap_or(Val::Null),
    );
    row
}

/// What a document (a sale, a purchase receipt) says of its title
pub struct NewTitle<'a> {
    pub kind: &'a str,
    pub partner: Option<Uuid>,
    pub description: String,
    pub category: Option<Uuid>,
    pub store: Option<Uuid>,
    pub source_type: &'a str,
    pub source_id: Uuid,
    pub dues: Vec<Due>,
    pub payment_method: Option<Uuid>,
    pub document_number: Option<String>,
}

/// Creates the title of a document with its installments (number from the sequence), in
/// the order of the dues
pub async fn create_title(tx: &mut Tx, new: NewTitle<'_>) -> ApiResult<Record> {
    let mut title = Record::empty(&TITLE);
    title.id = Some(ids::new_id());
    let total: Decimal = new.dues.iter().map(|d| d.amount).sum();
    let today = ids::today();
    title.set("kind", Val::Text(new.kind.into()));
    title.set("partnerId", new.partner.map(Val::Uuid).unwrap_or(Val::Null));
    title.set("description", Val::Text(new.description));
    title.set(
        "categoryId",
        new.category.map(Val::Uuid).unwrap_or(Val::Null),
    );
    title.set("storeId", new.store.map(Val::Uuid).unwrap_or(Val::Null));
    title.set("sourceType", Val::Text(new.source_type.into()));
    title.set("sourceId", Val::Uuid(new.source_id));
    title.set("totalAmount", Val::Decimal(scale(total, 2)));
    title.set("issueDate", Val::Date(today));
    title.set("competenceDate", Val::Date(today));
    title.set(
        "documentNumber",
        new.document_number.map(Val::Text).unwrap_or(Val::Null),
    );
    document::number(tx, &mut title, "financial_title").await?;
    title.children[0] = new
        .dues
        .iter()
        .map(|due| installment(*due, new.payment_method))
        .collect();
    number_installments(&mut title);
    resource::insert(tx, &mut title).await?;
    Ok(title)
}

/// Cancels the title, only without settlements (reverse them first)
pub fn cancel(
    title: &mut Record,
    reason: Option<String>,
    now: chrono::DateTime<Utc>,
) -> ApiResult<()> {
    if title.text("status") == Some("cancelled") {
        return Ok(());
    }
    if title.children[0]
        .iter()
        .any(|row| money(row, "paidAmount") > Decimal::ZERO)
    {
        let code = title.text("code").unwrap_or("").to_string();
        return Err(Problem::conflict(
            "title_has_settlements",
            format!("O título {code} tem baixas: estorne-as antes de cancelar."),
        )
        .into());
    }
    title.set("status", Val::Text("cancelled".into()));
    title.set("cancelledAt", Val::Instant(now));
    title.set("cancelReason", reason.map(Val::Text).unwrap_or(Val::Null));
    for row in title.children[0].iter_mut() {
        set(row, "status", Val::Text("cancelled".into()));
    }
    Ok(())
}

/// Splits the total by the installments of a term ([{days, percent}], 04 §11.6): each is
/// its percent of the total, due its days after start; the cents left go to the first
pub fn split(total: Decimal, installments: &Value, start: NaiveDate) -> ApiResult<Vec<Due>> {
    let mut dues = vec![];
    let mut given = Decimal::ZERO;
    for each in installments.as_array().into_iter().flatten() {
        let days = each.get("days").and_then(Value::as_u64).unwrap_or_default();
        let percent = each
            .get("percent")
            .and_then(crate::core::json::parse_decimal)
            .unwrap_or_default();
        // Down, so what is left is never negative
        let amount = scale(
            (total * percent / Decimal::from(100))
                .round_dp_with_strategy(2, RoundingStrategy::ToZero),
            2,
        );
        dues.push(Due {
            due_date: start + Days::new(days),
            amount,
        });
        given += amount;
    }
    first_takes_the_cents(dues, total - given)
}

/// count equal monthly installments from first; the cents left go to the first
pub fn split_monthly(total: Decimal, count: u32, first: NaiveDate) -> ApiResult<Vec<Due>> {
    let each = scale(
        (total / Decimal::from(count)).round_dp_with_strategy(2, RoundingStrategy::ToZero),
        2,
    );
    let dues = (0..count)
        .map(|i| Due {
            due_date: first.checked_add_months(Months::new(i)).unwrap_or(first),
            amount: each,
        })
        .collect();
    first_takes_the_cents(dues, total - each * Decimal::from(count))
}

fn first_takes_the_cents(mut dues: Vec<Due>, left: Decimal) -> ApiResult<Vec<Due>> {
    if !left.is_zero()
        && let Some(first) = dues.first_mut()
    {
        first.amount = scale(first.amount + left, 2);
    }
    if dues.iter().any(|due| due.amount <= Decimal::ZERO) {
        return Err(Problem::field(
            "installments",
            "O valor é pequeno demais para tantas parcelas.",
        )
        .into());
    }
    Ok(dues)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn d(text: &str) -> Decimal {
        text.parse().unwrap()
    }

    #[test]
    fn the_first_installment_takes_the_cents() {
        let start = NaiveDate::from_ymd_opt(2026, 11, 1).unwrap();
        let term = json!([{"days": 30, "percent": "33.3334"}, {"days": 60, "percent": "33.3333"}, {"days": 90, "percent": "33.3333"}]);
        let dues = split(d("100"), &term, start).unwrap();
        let amounts: Vec<String> = dues.iter().map(|due| due.amount.to_string()).collect();
        assert_eq!(amounts, ["33.34", "33.33", "33.33"]);
        assert_eq!(
            dues[2].due_date,
            NaiveDate::from_ymd_opt(2027, 1, 30).unwrap()
        );
        let monthly =
            split_monthly(d("100"), 3, NaiveDate::from_ymd_opt(2026, 1, 31).unwrap()).unwrap();
        assert_eq!(
            monthly[1].due_date,
            NaiveDate::from_ymd_opt(2026, 2, 28).unwrap()
        );
        assert_eq!(monthly[0].amount.to_string(), "33.34");
        assert!(split_monthly(d("0.02"), 3, start).is_err());
    }
}
