//! Cash sessions (04 §8, §11.6): an operator opens one per store in a cash account; the cash
//! sales, withdrawals and supplies move it; closing compares the amount counted with the
//! expected one and posts the difference. Without cash_sessions.read_all an operator only
//! sees their own sessions.

use crate::core::db::sql::*;
use crate::core::db::{self, DbConn};
use crate::entities::company::{
    cash_session, financial_account, financial_transaction, payment_method, sales_order,
    sales_order_payment,
};
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::json::decimal;
use crate::core::model::{Default, Kind, Record, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, NoHooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::finance::service::{self as finance, CREDIT, DEBIT, Transaction};
use crate::registers::STORE;
use crate::state::AppState;
use crate::stock::service::scale;

pub const READ_ALL: &str = "cash_sessions.read_all";

/// Kept by the endpoints below, never by a body
pub static CASH_SESSION: Spec = Spec {
    entity: "CashSession",
    table: "cash_session",
    permission: "cash_sessions",
    trash_permission: None,
    guard: None,
    fields: &[
        field("storeId", "store_id", Kind::Uuid),
        // The cash account the money is in
        field("financialAccountId", "financial_account_id", Kind::Uuid),
        field("operatorId", "operator_id", Kind::Uuid),
        // open or closed
        field("status", "status", Kind::Text).value(Default::Text("open")),
        field("openedAt", "opened_at", Kind::Instant),
        field("openingAmount", "opening_amount", Kind::Decimal(2)).value(Default::Decimal("0.00")),
        field("closedAt", "closed_at", Kind::Instant),
        field(
            "closingAmountDeclared",
            "closing_amount_declared",
            Kind::Decimal(2),
        ),
        field(
            "closingAmountExpected",
            "closing_amount_expected",
            Kind::Decimal(2),
        ),
        // declared - expected
        field("difference", "difference", Kind::Decimal(2)),
        // Totals of the sales by payment method
        field("closingSummary", "closing_summary", Kind::Json),
        field("notes", "notes", Kind::Text),
    ],
    children: &[],
    search: &[],
    extra: &[],
    hooks: &NoHooks,
};

fn money(value: Option<Decimal>) -> Val {
    value.map(Val::Decimal).unwrap_or(Val::Null)
}

fn conditions(store: Option<Uuid>, status: Option<String>, operator: Option<Uuid>) -> Condition {
    let mut all = Condition::all();
    if let Some(store) = store {
        all = all.add(db::col("store_id").eq(store));
    }
    if let Some(status) = status {
        all = all.add(db::col("status").eq(status));
    }
    if let Some(operator) = operator {
        all = all.add(db::col("operator_id").eq(operator));
    }
    all
}

// Sessions, newest first
async fn list(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    let (page, size) = http::paging(&origin)?;
    let store = origin.uuid("storeId")?;
    let status = origin
        .param("status")
        .filter(|s| !s.is_empty())
        .map(str::to_string);
    let operator = if caller.can(&state, READ_ALL).await? {
        origin.uuid("operatorId")?
    } else {
        Some(caller.user_id)
    };
    let filter = conditions(store, status, operator);
    let conn = state.db.read(caller.company()?).await?;
    let total = cash_session::Entity::find()
        .filter(filter.clone())
        .count(&*conn)
        .await? as i64;
    let records = resource::records(&conn, &CASH_SESSION, |q| {
        q.cond_where(filter)
            .order_by(Alias::new("opened_at"), Order::Desc)
            .order_by(Alias::new("id"), Order::Desc)
            .limit(size as u64)
            .offset((page * size) as u64);
    })
    .await?;
    drop(conn);
    let mut items = vec![];
    for record in &records {
        items.push(resource::present(&state, &caller, record).await?);
    }
    Ok(http::page(&origin, items, page, size, total))
}

// The open session of the user in the store
async fn current(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    let store = origin
        .uuid("storeId")?
        .ok_or_else(|| Problem::field("storeId", "Informe a loja."))?;
    let conn = state.db.read(caller.company()?).await?;
    let found = resource::records(&conn, &CASH_SESSION, |q| {
        q.cond_where(conditions(
            Some(store),
            Some("open".into()),
            Some(caller.user_id),
        ));
    })
    .await?;
    drop(conn);
    let session = found.into_iter().next().ok_or_else(Problem::not_found)?;
    Ok(http::ok(
        resource::present(&state, &caller, &session).await?,
    ))
}

/// The session, 404 when it is another operator's and the caller cannot see them all
async fn get_session(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<Record> {
    let conn = state.db.read(caller.company()?).await?;
    let found = resource::find(&conn, &CASH_SESSION, id, false).await?;
    drop(conn);
    match found {
        Some(session)
            if session.uuid("operatorId") == Some(caller.user_id)
                || caller.can(state, READ_ALL).await? =>
        {
            Ok(session)
        }
        _ => Err(Problem::not_found().into()),
    }
}

async fn one(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let session = get_session(&state, &caller, id).await?;
    Ok(http::ok(
        resource::present(&state, &caller, &session).await?,
    ))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct OpenRequest {
    store_id: Option<Uuid>,
    financial_account_id: Option<Uuid>,
    opening_amount: Option<Decimal>,
    // The opening amount comes from this account (a transfer into the cash)
    from_account_id: Option<Uuid>,
}

fn check_money(errors: &mut Errors, name: &str, value: Option<Decimal>, rules: &[Rule]) {
    validation::check(errors, name, &money(value), rules);
}

async fn open(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    body: JsonBody,
) -> ApiResult<Response> {
    let open: OpenRequest = body.parse("open")?;
    let mut errors = Errors::new();
    if open.store_id.is_none() {
        errors.add("storeId", "não deve ser nulo");
    }
    if open.financial_account_id.is_none() {
        errors.add("financialAccountId", "não deve ser nulo");
    }
    check_money(
        &mut errors,
        "openingAmount",
        open.opening_amount,
        &[Rule::DecimalMin("0", true), Rule::Digits(13, 2)],
    );
    errors.check()?;
    caller.require(&state, "cash_sessions.open").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let store = open.store_id.unwrap_or_default();
    if !resource::exists(tx.db(), &STORE, store).await? {
        return Err(Problem::field("storeId", "Loja não encontrada.").into());
    }
    finance::require_account(&mut tx, open.financial_account_id, "financialAccountId").await?;
    let account = open.financial_account_id.unwrap_or_default();
    let kind: String = financial_account::Entity::find_by_id(account)
        .select_only()
        .column(financial_account::Column::Kind)
        .into_tuple()
        .one(tx.db())
        .await?
        .unwrap_or_default();
    if kind != "cash" {
        return Err(
            Problem::field("financialAccountId", "Informe uma conta do tipo caixa.").into(),
        );
    }
    let already = exists(
        cash_session::Entity::find()
            .filter(cash_session::Column::OperatorId.eq(caller.user_id))
            .filter(cash_session::Column::StoreId.eq(store))
            .filter(cash_session::Column::Status.eq("open")),
        tx.db(),
    )
    .await?;
    if already {
        return Err(Problem::conflict(
            "cash_session_open",
            "Você já tem um caixa aberto nesta loja.",
        )
        .into());
    }
    let opening = scale(open.opening_amount.unwrap_or_default(), 2);
    let mut session = Record::empty(&CASH_SESSION);
    session.set("storeId", Val::Uuid(store));
    session.set("financialAccountId", Val::Uuid(account));
    session.set("operatorId", Val::Uuid(caller.user_id));
    session.set("openedAt", Val::Instant(tx.now));
    session.set("openingAmount", Val::Decimal(opening));
    resource::insert(&mut tx, &mut session).await?;
    if let Some(from) = open.from_account_id
        && opening > Decimal::ZERO
    {
        finance::require_account(&mut tx, Some(from), "fromAccountId").await?;
        if from == account {
            return Err(Problem::field("fromAccountId", "A origem deve ser outra conta.").into());
        }
        for (account, direction) in [(from, DEBIT), (account, CREDIT)] {
            let transaction = Transaction {
                cash_session_id: session.id,
                ..Transaction::new(
                    account,
                    direction,
                    opening,
                    "cash_opening",
                    "Abertura de caixa",
                )
            };
            finance::post(&mut tx, transaction).await?;
        }
    }
    tx.commit().await?;
    let id = session.id();
    let location = format!("{}/v1/cash-sessions/{id}", origin.base());
    let session = get_session(&state, &caller, id).await?;
    Ok(http::created(
        resource::present(&state, &caller, &session).await?,
        &location,
    ))
}

/// The user's own open session, locked (the operator closes their cash; read_all may close any)
async fn lock_own_open(
    state: &AppState,
    caller: &Caller,
    tx: &mut Tx,
    id: Uuid,
) -> ApiResult<Record> {
    let session = resource::find(tx.db(), &CASH_SESSION, id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    if session.uuid("operatorId") != Some(caller.user_id) && !caller.can(state, READ_ALL).await? {
        return Err(Problem::not_found().into());
    }
    if session.text("status") != Some("open") {
        return Err(Problem::conflict("invalid_status", "O caixa já está fechado.").into());
    }
    Ok(session)
}

#[derive(Deserialize, Default)]
#[serde(default)]
struct MoveRequest {
    amount: Option<Decimal>,
    description: Option<String>,
}

async fn move_cash(
    state: AppState,
    caller: Caller,
    id: String,
    body: JsonBody,
    (direction, kind, label): (&str, &str, &str),
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let request: MoveRequest = body.parse("move")?;
    let mut errors = Errors::new();
    check_money(
        &mut errors,
        "amount",
        request.amount,
        &[
            Rule::NotNull,
            Rule::DecimalMin("0", false),
            Rule::Digits(13, 2),
        ],
    );
    validation::text(
        &mut errors,
        "description",
        &request.description,
        &[max(255)],
    );
    errors.check()?;
    caller.require(&state, "cash_sessions.open").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let session = lock_own_open(&state, &caller, &mut tx, id).await?;
    let description = match request
        .description
        .as_deref()
        .map(str::trim)
        .filter(|d| !d.is_empty())
    {
        Some(text) => format!("{label}: {text}"),
        None => label.to_string(),
    };
    let account = session.uuid("financialAccountId").unwrap_or_default();
    let amount = request.amount.unwrap_or_default();
    let transaction = Transaction {
        cash_session_id: session.id,
        ..Transaction::new(account, direction, amount, kind, &description)
    };
    let posted = finance::post(&mut tx, transaction).await?;
    tx.commit().await?;
    Ok(http::ok(posted.to_json()))
}

/// expected = opening + cash sales + supplies − withdrawals (04 §11.6): the cash sales are
/// posted net of the change, and their reversals count against them
pub async fn summary_of(conn: &DbConn, session: &Record) -> ApiResult<Value> {
    let rows: Vec<(String, String, Decimal)> = financial_transaction::Entity::find()
        .select_only()
        .columns([
            financial_transaction::Column::Kind,
            financial_transaction::Column::Direction,
            financial_transaction::Column::Amount,
        ])
        .filter(financial_transaction::Column::CashSessionId.eq(session.id()))
        .filter(financial_transaction::Column::AccountId.eq(session.uuid("financialAccountId")))
        .filter(financial_transaction::Column::Kind.ne("cash_opening"))
        .into_tuple()
        .all(&*conn)
        .await?;
    let (mut sales, mut supplies, mut withdrawals) = (Decimal::ZERO, Decimal::ZERO, Decimal::ZERO);
    for (kind, direction, amount) in rows {
        match kind.as_str() {
            "cash_supply" => supplies += amount,
            "cash_withdrawal" => withdrawals += amount,
            "settlement" | "reversal" => {
                sales += if direction == CREDIT { amount } else { -amount }
            }
            _ => {}
        }
    }
    // The payments of the completed sales of the session, by method
    let methods: Vec<(Uuid, String, String, Decimal)> = payment_method::Entity::find()
        .select_only()
        .columns([
            payment_method::Column::Id,
            payment_method::Column::Name,
            payment_method::Column::Kind,
        ])
        .column_as(sales_order_payment::Column::Amount.sum(), "amount")
        .join(
            JoinType::InnerJoin,
            payment_method::Relation::SalesOrderPayment.def(),
        )
        .join(
            JoinType::InnerJoin,
            sales_order_payment::Relation::SalesOrder.def(),
        )
        .filter(sales_order::Column::CashSessionId.eq(session.id()))
        .filter(sales_order::Column::Status.eq("completed"))
        .group_by(payment_method::Column::Id)
        .group_by(payment_method::Column::Name)
        .group_by(payment_method::Column::Kind)
        .group_by(payment_method::Column::SortOrder)
        .order_by_asc(payment_method::Column::SortOrder)
        .order_by_asc(payment_method::Column::Name)
        .into_tuple()
        .all(&*conn)
        .await?;
    let methods: Vec<Value> = methods
        .iter()
        .map(|(id, name, kind, amount)| {
            json!({"paymentMethodId": id, "name": name, "kind": kind, "amount": decimal(&scale(*amount, 2), 2)})
        })
        .collect();
    let opening = session
        .get("openingAmount")
        .as_decimal()
        .unwrap_or_default();
    let expected = scale(opening + sales + supplies - withdrawals, 2);
    Ok(json!({
        "id": session.id(),
        "status": session.text("status"),
        "openingAmount": decimal(&opening, 2),
        "cashSales": decimal(&scale(sales, 2), 2),
        "supplies": decimal(&scale(supplies, 2), 2),
        "withdrawals": decimal(&scale(withdrawals, 2), 2),
        "expected": decimal(&expected, 2),
        "methods": methods,
    }))
}

// Totals by payment method and the cash expected
async fn summary(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "cash_sessions.open").await?;
    let session = get_session(&state, &caller, id).await?;
    let conn = state.db.read(caller.company()?).await?;
    Ok(http::ok(summary_of(&conn, &session).await?))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct CloseRequest {
    closing_amount_declared: Option<Decimal>,
    notes: Option<String>,
}

async fn close(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let request: CloseRequest = body.parse("close")?;
    let mut errors = Errors::new();
    let rules = [
        Rule::NotNull,
        Rule::DecimalMin("0", true),
        Rule::Digits(13, 2),
    ];
    check_money(
        &mut errors,
        "closingAmountDeclared",
        request.closing_amount_declared,
        &rules,
    );
    validation::text(&mut errors, "notes", &request.notes, &[max(5000)]);
    errors.check()?;
    caller.require(&state, "cash_sessions.close").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let stored = lock_own_open(&state, &caller, &mut tx, id).await?;
    let summary = summary_of(tx.db(), &stored).await?;
    let expected: Decimal = summary["expected"]
        .as_str()
        .and_then(|e| e.parse().ok())
        .unwrap_or_default();
    let declared = scale(request.closing_amount_declared.unwrap_or_default(), 2);
    let difference = scale(declared - expected, 2);
    let mut session = stored.clone();
    session.set("closingAmountExpected", Val::Decimal(expected));
    session.set("closingAmountDeclared", Val::Decimal(declared));
    session.set("difference", Val::Decimal(difference));
    session.set("closingSummary", Val::Json(summary["methods"].clone()));
    session.set("notes", request.notes.map(Val::Text).unwrap_or(Val::Null));
    if !difference.is_zero() {
        let surplus = difference > Decimal::ZERO;
        let account = session.uuid("financialAccountId").unwrap_or_default();
        let transaction = Transaction {
            cash_session_id: session.id,
            ..Transaction::new(
                account,
                if surplus { CREDIT } else { DEBIT },
                difference.abs(),
                "cash_closing_adjustment",
                if surplus {
                    "Sobra de caixa"
                } else {
                    "Falta de caixa"
                },
            )
        };
        finance::post(&mut tx, transaction).await?;
    }
    session.set("status", Val::Text("closed".into()));
    session.set("closedAt", Val::Instant(tx.now));
    resource::write(&mut tx, &stored, &mut session).await?;
    tx.commit().await?;
    let session = get_session(&state, &caller, id).await?;
    Ok(http::ok(
        resource::present(&state, &caller, &session).await?,
    ))
}

pub fn routes() -> Router<AppState> {
    let sessions = Router::new()
        .route("/", get(list))
        .route("/current", get(current))
        .route("/open", post(open))
        .route("/{id}", get(one))
        .route(
            "/{id}/withdrawal",
            post(
                |State(state): State<AppState>,
                 caller: Caller,
                 Path(id): Path<String>,
                 body: JsonBody| {
                    move_cash(
                        state,
                        caller,
                        id,
                        body,
                        (DEBIT, "cash_withdrawal", "Sangria"),
                    )
                },
            ),
        )
        .route(
            "/{id}/supply",
            post(
                |State(state): State<AppState>,
                 caller: Caller,
                 Path(id): Path<String>,
                 body: JsonBody| {
                    move_cash(
                        state,
                        caller,
                        id,
                        body,
                        (CREDIT, "cash_supply", "Suprimento"),
                    )
                },
            ),
        )
        .route("/{id}/summary", get(summary))
        .route("/{id}/close", post(close));
    Router::new().nest("/v1/cash-sessions", sessions)
}
