//! Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the cash
//! sales, withdrawals and supplies move it; closing compares the amount counted with the
//! expected one and posts the difference. Without cash_sessions.read_all an operator only sees
//! their own sessions. Kept by the actions below, never by a body.

use entity::cash_session;
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::{ColumnTrait, ConnectionTrait, DatabaseConnection, EntityTrait, FromQueryResult, IntoActiveModel, PaginatorTrait,
    QueryFilter, QueryOrder, QuerySelect};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::Validate;

use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{self, Column, Kind, col};
use crate::json::scaled;
use crate::ledger::{self, CREDIT, DEBIT, NewTransaction, TransactionView};
use crate::registers::Stores;
use crate::rules;
use crate::stock::{Errors, at_least_zero, above_zero, scale, stmt};
use crate::tenant;

pub const READ_ALL: &str = "cash_sessions.read_all";

pub struct CashSessions;

/// What the actions write
#[derive(Debug, Default, Deserialize, Validate, utoipa::ToSchema)]
pub struct CashSessionBody {
    #[serde(skip)]
    pub store_id: Uuid,
    #[serde(skip)]
    pub financial_account_id: Uuid,
    #[serde(skip)]
    pub operator_id: Uuid,
    #[serde(skip)]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub opened_at: Option<Instant>,
    #[serde(skip)]
    pub opening_amount: Decimal,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = CashSession)]
#[serde(rename_all = "camelCase")]
pub struct CashSessionView {
    pub id: Uuid,
    pub store_id: Uuid,
    /// The cash account the money is in
    pub financial_account_id: Uuid,
    pub operator_id: Uuid,
    /// open or closed
    pub status: String,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub opened_at: Instant,
    pub opening_amount: String,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub closed_at: Option<Instant>,
    pub closing_amount_declared: Option<String>,
    pub closing_amount_expected: Option<String>,
    /// declared − expected
    pub difference: Option<String>,
    /// Totals of the sales by payment method
    pub closing_summary: Option<serde_json::Value>,
    pub notes: Option<String>,
}

impl Resource for CashSessions {
    type Entity = cash_session::Entity;
    type Model = cash_session::Model;
    type Active = cash_session::ActiveModel;
    type Body = CashSessionBody;
    type View = CashSessionView;

    const ENTITY: &'static str = "CashSession";
    const PERMISSION: &'static str = "cash_sessions";
    const COLUMNS: &'static [Column] = &[
        col("storeId", "store_id", Kind::Uuid, false),
        col("status", "status", Kind::Text, false),
        col("operatorId", "operator_id", Kind::Uuid, false),
    ];

    fn view(m: &cash_session::Model) -> CashSessionView {
        let money = |d: Option<Decimal>| d.map(|d| scaled(d, 2));
        CashSessionView {
            id: m.id, store_id: m.store_id, financial_account_id: m.financial_account_id, operator_id: m.operator_id, status: m.status.clone(),
            opened_at: m.opened_at, opening_amount: scaled(m.opening_amount, 2), closed_at: m.closed_at,
            closing_amount_declared: money(m.closing_amount_declared), closing_amount_expected: money(m.closing_amount_expected),
            difference: money(m.difference), closing_summary: m.closing_summary.clone(), notes: m.notes.clone(),
        }
    }

    fn owner(actor: &Actor) -> Option<&'static [&'static str]> {
        (!actor.access.can(READ_ALL)).then_some(&["operator_id"])
    }

    fn fill(b: &CashSessionBody, a: &mut cash_session::ActiveModel, _: Option<&cash_session::Model>) {
        a.store_id = Set(b.store_id);
        a.financial_account_id = Set(b.financial_account_id);
        a.operator_id = Set(b.operator_id);
        a.status = Set("open".into());
        a.opened_at = Set(b.opened_at.unwrap_or_else(clock::now));
        a.opening_amount = Set(scale(b.opening_amount, 2));
        a.closed_at = Set(None);
        a.closing_amount_declared = Set(None);
        a.closing_amount_expected = Set(None);
        a.difference = Set(None);
        a.closing_summary = Set(None);
        a.notes = Set(None);
    }
}

type Page<T> = (Vec<T>, u64, u64, u64);

/// The sessions, newest first: the caller's own, or anyone's with read_all (operatorId)
pub async fn list(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Page<CashSessionView>> {
    let (page, size) = filters::paging(params)?;
    let store = filters::uuid_param(params, "storeId")?;
    let status = filters::text_param(params, "status");
    let operator = if actor.access.can(READ_ALL) { filters::uuid_param(params, "operatorId")? } else { Some(actor.user) };
    let mut select = cash_session::Entity::find().filter(cash_session::Column::TenantId.eq(&actor.tenant));
    if let Some(s) = store {
        select = select.filter(cash_session::Column::StoreId.eq(s));
    }
    if let Some(s) = status {
        select = select.filter(cash_session::Column::Status.eq(s));
    }
    if let Some(o) = operator {
        select = select.filter(cash_session::Column::OperatorId.eq(o));
    }
    let txn = tenant::read(db, &actor.tenant).await?;
    let total = select.clone().count(&txn).await?;
    let rows = select.order_by_desc(cash_session::Column::OpenedAt).order_by_desc(cash_session::Column::Id)
        .offset(page * size).limit(size).all(&txn).await?;
    Ok((rows.iter().map(CashSessions::view).collect(), total, page, size))
}

/// The open session of the caller in the store
pub async fn current(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<CashSessionView> {
    let Some(store) = filters::uuid_param(params, "storeId")? else { return Err(Error::invalid("storeId", "Informe a loja.")) };
    let txn = tenant::read(db, &actor.tenant).await?;
    let found = cash_session::Entity::find()
        .filter(cash_session::Column::TenantId.eq(&actor.tenant))
        .filter(cash_session::Column::StoreId.eq(store))
        .filter(cash_session::Column::Status.eq("open"))
        .filter(cash_session::Column::OperatorId.eq(actor.user))
        .one(&txn)
        .await?;
    found.as_ref().map(CashSessions::view).ok_or(Error::NotFound)
}

/// The session, 404 when it is another operator's and the caller cannot see them all
pub async fn one(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<CashSessionView> {
    let txn = tenant::read(db, &actor.tenant).await?;
    let found = crud::find_visible::<CashSessions>(&txn, actor, id, false).await?;
    found.as_ref().map(CashSessions::view).ok_or(Error::NotFound)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = OpenCash)]
#[serde(rename_all = "camelCase")]
pub struct OpenRequest {
    pub store_id: Option<Uuid>,
    pub financial_account_id: Option<Uuid>,
    pub opening_amount: Option<Decimal>,
    /// The opening amount comes from this account (a transfer into the cash)
    pub from_account_id: Option<Uuid>,
}

pub async fn open(db: &DatabaseConnection, actor: &Actor, r: OpenRequest) -> Result<CashSessionView> {
    let mut errs = Errors::default();
    if r.store_id.is_none() {
        errs.add("storeId", rules::NULL);
    }
    if r.financial_account_id.is_none() {
        errs.add("financialAccountId", rules::NULL);
    }
    if let Some(a) = &r.opening_amount {
        errs.rule("openingAmount", at_least_zero(a).and_then(|_| rules::digits(a, 13, 2)));
    }
    errs.check()?;
    actor.require("cash_sessions.open")?;
    let mut tx = Tx::begin(db, actor).await?;
    let store = r.store_id.unwrap_or_default();
    if !crud::exists::<Stores>(&tx.txn, tx.tenant(), store).await? {
        return Err(Error::invalid("storeId", "Loja não encontrada."));
    }
    ledger::require_account(&tx, r.financial_account_id, "financialAccountId").await?;
    let account = r.financial_account_id.unwrap_or_default();
    let kind: String = tx.txn.query_one_raw(stmt("select kind from financial_account where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), account.into()])).await?.ok_or(Error::NotFound)?.try_get_by_index(0)?;
    if kind != "cash" {
        return Err(Error::invalid("financialAccountId", "Informe uma conta do tipo caixa."));
    }
    let already = cash_session::Entity::find()
        .filter(cash_session::Column::TenantId.eq(tx.tenant()))
        .filter(cash_session::Column::OperatorId.eq(actor.user))
        .filter(cash_session::Column::StoreId.eq(store))
        .filter(cash_session::Column::Status.eq("open"))
        .count(&tx.txn)
        .await? > 0;
    if already {
        return Err(Error::Conflict("cash_session_open", "Você já tem um caixa aberto nesta loja.".into()));
    }
    let opening = scale(r.opening_amount.unwrap_or_default(), 2);
    let id = Uuid::now_v7();
    let body = CashSessionBody { store_id: store, financial_account_id: account, operator_id: actor.user, opened_at: Some(clock::now()),
        opening_amount: opening };
    let model = crud::insert::<CashSessions>(&mut tx, id, &body).await?;
    if let Some(from) = r.from_account_id.filter(|_| opening > Decimal::ZERO) {
        ledger::require_account(&tx, Some(from), "fromAccountId").await?;
        if from == account {
            return Err(Error::invalid("fromAccountId", "A origem deve ser outra conta."));
        }
        for (each, direction) in [(from, DEBIT), (account, CREDIT)] {
            let mut t = NewTransaction::new(each, direction, opening, "cash_opening", "Abertura de caixa");
            t.cash_session_id = Some(id);
            ledger::post(&tx, t).await?;
        }
    }
    tx.commit().await?;
    Ok(CashSessions::view(&model))
}

/// The caller's own open session, locked (read_all may act on any)
async fn lock_own_open(tx: &Tx<'_>, id: Uuid) -> Result<cash_session::Model> {
    let session = crud::find_visible::<CashSessions>(&tx.txn, tx.actor, id, true).await?.ok_or(Error::NotFound)?;
    if session.status != "open" {
        return Err(Error::Conflict("invalid_status", "O caixa já está fechado.".into()));
    }
    Ok(session)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = CashMove)]
pub struct MoveRequest {
    pub amount: Option<Decimal>,
    pub description: Option<String>,
}

/// A withdrawal (sangria, a debit) or a supply (suprimento, a credit) of the open session
pub async fn move_cash(db: &DatabaseConnection, actor: &Actor, id: Uuid, supply: bool, r: MoveRequest) -> Result<TransactionView> {
    let mut errs = Errors::default();
    match &r.amount {
        None => errs.add("amount", rules::NULL),
        Some(a) => errs.rule("amount", above_zero(a).and_then(|_| rules::digits(a, 13, 2))),
    }
    if r.description.as_ref().is_some_and(|d| d.chars().count() > 255) {
        errs.add("description", "tamanho deve ser entre 0 e 255");
    }
    errs.check()?;
    actor.require("cash_sessions.open")?;
    let tx = Tx::begin(db, actor).await?;
    let session = lock_own_open(&tx, id).await?;
    let (direction, kind, label) = if supply { (CREDIT, "cash_supply", "Suprimento") } else { (DEBIT, "cash_withdrawal", "Sangria") };
    let description = match r.description.as_deref().map(str::trim).filter(|d| !d.is_empty()) {
        Some(text) => format!("{label}: {text}"),
        None => label.to_string(),
    };
    let mut t = NewTransaction::new(session.financial_account_id, direction, r.amount.unwrap_or_default(), kind, &description);
    t.cash_session_id = Some(id);
    let posted = ledger::post(&tx, t).await?;
    tx.commit().await?;
    Ok(posted.view())
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MethodTotal {
    pub payment_method_id: Uuid,
    pub name: String,
    pub kind: String,
    pub amount: String,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = CashSummary)]
#[serde(rename_all = "camelCase")]
pub struct Summary {
    pub id: Uuid,
    pub status: String,
    pub opening_amount: String,
    pub cash_sales: String,
    pub supplies: String,
    pub withdrawals: String,
    pub expected: String,
    pub methods: Vec<MethodTotal>,
}

#[derive(FromQueryResult)]
struct MethodRow {
    id: Uuid,
    name: String,
    kind: String,
    amount: Decimal,
}

/// expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash sales are
/// posted net of the change, and their reversals count against them
pub(crate) async fn summary_of(db: &impl ConnectionTrait, tenant: &str, session: &cash_session::Model) -> Result<(Summary, Decimal)> {
    let rows = db.query_all_raw(stmt("select kind, direction, amount from financial_transaction where tenant_id = $1 \
        and cash_session_id = $2 and account_id = $3 and kind <> 'cash_opening'",
        vec![tenant.into(), session.id.into(), session.financial_account_id.into()])).await?;
    let (mut sales, mut supplies, mut withdrawals) = (Decimal::ZERO, Decimal::ZERO, Decimal::ZERO);
    for row in rows {
        let kind: String = row.try_get_by_index(0)?;
        let direction: String = row.try_get_by_index(1)?;
        let amount: Decimal = row.try_get_by_index(2)?;
        match kind.as_str() {
            "cash_supply" => supplies += amount,
            "cash_withdrawal" => withdrawals += amount,
            "settlement" | "reversal" if direction == CREDIT => sales += amount,
            "settlement" | "reversal" => sales -= amount,
            _ => {}
        }
    }
    let methods = MethodRow::find_by_statement(stmt("select m.id, m.name, m.kind, sum(p.amount) as amount from sales_order o \
        join sales_order_payment p on p.tenant_id = o.tenant_id and p.sales_order_id = o.id \
        join payment_method m on m.tenant_id = p.tenant_id and m.id = p.payment_method_id \
        where o.tenant_id = $1 and o.cash_session_id = $2 and o.status = 'completed' \
        group by m.id, m.name, m.kind, m.sort_order order by m.sort_order, m.name", vec![tenant.into(), session.id.into()]))
        .all(db).await?;
    let expected = scale(session.opening_amount + sales + supplies - withdrawals, 2);
    Ok((Summary {
        id: session.id, status: session.status.clone(), opening_amount: scaled(session.opening_amount, 2), cash_sales: scaled(scale(sales, 2), 2),
        supplies: scaled(scale(supplies, 2), 2), withdrawals: scaled(scale(withdrawals, 2), 2), expected: scaled(expected, 2),
        methods: methods.into_iter().map(|m| MethodTotal { payment_method_id: m.id, name: m.name, kind: m.kind,
            amount: scaled(scale(m.amount, 2), 2) }).collect(),
    }, expected))
}

/// The totals by payment method and the cash expected
pub async fn summary(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Summary> {
    actor.require("cash_sessions.open")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let session = crud::find_visible::<CashSessions>(&txn, actor, id, false).await?.ok_or(Error::NotFound)?;
    let (summary, _) = summary_of(&txn, &actor.tenant, &session).await?;
    Ok(summary)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = CloseCash)]
#[serde(rename_all = "camelCase")]
pub struct CloseRequest {
    pub closing_amount_declared: Option<Decimal>,
    pub notes: Option<String>,
}

/// Closes the session: the difference between the amount counted and the expected one is
/// posted (a shortage or a surplus of the cash)
pub async fn close(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: CloseRequest) -> Result<CashSessionView> {
    let mut errs = Errors::default();
    match &r.closing_amount_declared {
        None => errs.add("closingAmountDeclared", rules::NULL),
        Some(a) => errs.rule("closingAmountDeclared", at_least_zero(a).and_then(|_| rules::digits(a, 13, 2))),
    }
    if r.notes.as_ref().is_some_and(|n| n.chars().count() > 5000) {
        errs.add("notes", "tamanho deve ser entre 0 e 5000");
    }
    errs.check()?;
    actor.require("cash_sessions.close")?;
    let mut tx = Tx::begin(db, actor).await?;
    let stored = lock_own_open(&tx, id).await?;
    let tenant = tx.tenant().to_string();
    let (summary, expected) = summary_of(&tx.txn, &tenant, &stored).await?;
    let declared = scale(r.closing_amount_declared.unwrap_or_default(), 2);
    let difference = scale(declared - expected, 2);
    if !difference.is_zero() {
        let (direction, label) = if difference > Decimal::ZERO { (CREDIT, "Sobra de caixa") } else { (DEBIT, "Falta de caixa") };
        let mut t = NewTransaction::new(stored.financial_account_id, direction, difference.abs(), "cash_closing_adjustment", label);
        t.cash_session_id = Some(id);
        ledger::post(&tx, t).await?;
    }
    let methods = serde_json::to_value(&summary.methods).map_err(|e| Error::Internal(e.to_string()))?;
    let model = crud::edit::<CashSessions>(&mut tx, &stored, async |_, s| {
        let mut active = s.clone().into_active_model();
        active.closing_amount_expected = Set(Some(expected));
        active.closing_amount_declared = Set(Some(declared));
        active.difference = Set(Some(difference));
        active.closing_summary = Set(Some(methods));
        active.notes = Set(r.notes.clone());
        active.status = Set("closed".into());
        active.closed_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await?;
    tx.commit().await?;
    Ok(CashSessions::view(&model))
}
