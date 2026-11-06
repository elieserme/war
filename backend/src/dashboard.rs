//! The dashboard (04 §12.1): the sales of the period against the previous one, the open
//! service orders, what is due today and overdue, the balances, the low stock and the top
//! products; and the sales over time. The same visibility as the screens: without
//! sales.view_all only the user's sales, without service_orders.view_all only their
//! orders; titles and balances only with their read permissions.

use crate::core::db::DbConn;
use crate::core::db::sql::*;
use crate::entities::company::{
    financial_account, financial_installment, financial_title, product, sales_order,
    sales_order_item, service_order, stock_balance, warehouse,
};
use sea_orm::Select;
use sea_orm::sea_query::{Asterisk, Func};
use std::collections::{BTreeMap, HashMap};

use axum::Router;
use axum::extract::State;
use axum::response::Response;
use axum::routing::get;
use chrono::{Datelike, Days, Months, NaiveDate};
use rust_decimal::Decimal;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::access::Caller;
use crate::core::http::{self, Origin};
use crate::core::ids;
use crate::core::json::decimal;
use crate::core::problem::{ApiResult, Problem};
use crate::state::AppState;
use crate::stock::service::scale;

const OPEN_ORDERS: [&str; 7] = [
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
    "completed",
];

#[derive(Clone, Copy)]
struct Period {
    from: NaiveDate,
    to: NaiveDate,
}

impl Period {
    // The period of the same length right before
    fn previous(self) -> Period {
        let days = (self.to - self.from).num_days() as u64 + 1;
        Period {
            from: self.from - Days::new(days),
            to: self.from - Days::new(1),
        }
    }
}

fn period_of(origin: &Origin, fallback: &str) -> Result<Period, Problem> {
    let today = ids::today();
    let since = |days: u64| Period {
        from: today - Days::new(days),
        to: today,
    };
    match origin.param("period").unwrap_or(fallback) {
        "today" => Ok(since(0)),
        "7d" => Ok(since(6)),
        "30d" => Ok(since(29)),
        "month" => Ok(Period {
            from: today.with_day(1).unwrap_or(today),
            to: today,
        }),
        "custom" => {
            let date = |name: &str| {
                origin
                    .param(name)
                    .and_then(|v| NaiveDate::parse_from_str(v, "%Y-%m-%d").ok())
                    .ok_or_else(|| Problem::field(name, "Informe a data (AAAA-MM-DD)."))
            };
            let (from, to) = (date("dateFrom")?, date("dateTo")?);
            if to < from || (to - from).num_days() >= 366 {
                return Err(Problem::field("dateTo", "Período inválido (até 366 dias)."));
            }
            Ok(Period { from, to })
        }
        _ => Err(Problem::field(
            "period",
            "Use today, 7d, 30d, month ou custom.",
        )),
    }
}

/// The completed sales of the period: in the store; without sales.view_all, the user's
async fn sales(
    state: &AppState,
    caller: &Caller,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<Select<sales_order::Entity>> {
    let mut query = sales_order::Entity::find()
        .filter(sales_order::Column::Status.eq("completed"))
        .filter(sales_order::Column::CompletedAt.gte(ids::start_of_day(period.from)))
        .filter(sales_order::Column::CompletedAt.lt(ids::start_of_day(period.to + Days::new(1))));
    if let Some(store) = store {
        query = query.filter(sales_order::Column::StoreId.eq(store));
    }
    if !caller.can(state, "sales.view_all").await? {
        query = query.filter(sales_order::Column::SellerId.eq(caller.user_id));
    }
    Ok(query)
}

async fn figures(
    state: &AppState,
    caller: &Caller,
    conn: &DbConn,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<(i64, Decimal)> {
    let (count, total): (i64, Option<Decimal>) = sales(state, caller, period, store)
        .await?
        .select_only()
        .expr(Expr::col(Asterisk).count())
        .expr(sales_order::Column::Total.sum())
        .into_tuple()
        .one(conn)
        .await?
        .unwrap_or_default();
    Ok((count, scale(total.unwrap_or_default(), 2)))
}

fn figures_json((count, total): (i64, Decimal)) -> Value {
    let average = if count == 0 {
        Decimal::ZERO
    } else {
        total / Decimal::from(count)
    };
    json!({"count": count, "total": decimal(&total, 2), "averageTicket": decimal(&scale(average, 2), 2)})
}

async fn service_orders(
    state: &AppState,
    caller: &Caller,
    conn: &DbConn,
    store: Option<Uuid>,
) -> ApiResult<Value> {
    if !caller.can(state, "service_orders.read").await? {
        return Ok(Value::Null);
    }
    let mut query = service_order::Entity::find()
        .select_only()
        .column(service_order::Column::Status)
        .expr(Expr::col(Asterisk).count())
        .filter(service_order::Column::Status.is_in(OPEN_ORDERS));
    if let Some(store) = store {
        query = query.filter(service_order::Column::StoreId.eq(store));
    }
    if !caller.can(state, "service_orders.view_all").await? {
        query = query.filter(
            Condition::any()
                .add(service_order::Column::TechnicianId.eq(caller.user_id))
                .add(service_order::Column::AttendantId.eq(caller.user_id)),
        );
    }
    let counts: HashMap<String, i64> = query
        .group_by(service_order::Column::Status)
        .into_tuple::<(String, i64)>()
        .all(conn)
        .await?
        .into_iter()
        .collect();
    Ok(json!(
        OPEN_ORDERS
            .iter()
            .map(|status| json!({"status": status, "count": counts.get(*status).copied().unwrap_or(0)}))
            .collect::<Vec<_>>()
    ))
}

// What is due today and what is overdue, of the open installments of the kind
async fn due(conn: &DbConn, kind: &str) -> ApiResult<Value> {
    let today = ids::today();
    // What is still open of the installments, summed where the condition holds
    let open = |condition: Expr| {
        Expr::case(
            condition,
            Expr::col((
                financial_installment::Entity,
                financial_installment::Column::Amount,
            ))
            .sub(Expr::col((
                financial_installment::Entity,
                financial_installment::Column::PaidAmount,
            ))),
        )
        .sum()
    };
    let (today_amount, overdue): (Option<Decimal>, Option<Decimal>) =
        financial_installment::Entity::find()
            .select_only()
            .expr(open(financial_installment::Column::DueDate.eq(today)))
            .expr(open(financial_installment::Column::DueDate.lt(today)))
            .join(
                JoinType::InnerJoin,
                financial_installment::Relation::FinancialTitle.def(),
            )
            .filter(financial_title::Column::Kind.eq(kind))
            .filter(financial_installment::Column::Status.is_in(["open", "partial"]))
            .filter(financial_installment::Column::DueDate.lte(today))
            .into_tuple()
            .one(conn)
            .await?
            .unwrap_or_default();
    let (today_amount, overdue) = (
        today_amount.unwrap_or_default(),
        overdue.unwrap_or_default(),
    );
    Ok(json!({
        "today": decimal(&scale(today_amount, 2), 2),
        "overdue": decimal(&scale(overdue, 2), 2),
    }))
}

async fn accounts(conn: &DbConn, store: Option<Uuid>) -> ApiResult<Value> {
    let mut query = financial_account::Entity::find()
        .select_only()
        .columns([
            financial_account::Column::Id,
            financial_account::Column::Name,
            financial_account::Column::Kind,
            financial_account::Column::CurrentBalance,
        ])
        .filter(financial_account::Column::Active.eq(true));
    if let Some(store) = store {
        query = query.filter(
            Condition::any()
                .add(financial_account::Column::StoreId.eq(store))
                .add(financial_account::Column::StoreId.is_null()),
        );
    }
    let rows: Vec<(Uuid, String, String, Decimal)> = query
        .order_by_asc(financial_account::Column::Name)
        .into_tuple()
        .all(conn)
        .await?;
    Ok(json!(
        rows.iter()
            .map(|(id, name, kind, balance)| {
                json!({"id": id, "name": name, "kind": kind, "balance": decimal(balance, 2)})
            })
            .collect::<Vec<_>>()
    ))
}

// The products whose available quantity (of the store's warehouses) is below the minimum
async fn low_stock(conn: &DbConn, store: Option<Uuid>) -> ApiResult<i64> {
    // The available quantity of the product in the warehouses (of the store)
    let mut available = Query::select()
        .expr(
            Expr::col((stock_balance::Entity, stock_balance::Column::Quantity))
                .sub(Expr::col((
                    stock_balance::Entity,
                    stock_balance::Column::ReservedQuantity,
                )))
                .sum(),
        )
        .from(stock_balance::Entity)
        .inner_join(
            warehouse::Entity,
            Expr::col((warehouse::Entity, warehouse::Column::Id))
                .equals((stock_balance::Entity, stock_balance::Column::WarehouseId)),
        )
        .and_where(
            Expr::col((stock_balance::Entity, stock_balance::Column::ProductId))
                .equals((product::Entity, product::Column::Id)),
        )
        .to_owned();
    if let Some(store) = store {
        available.and_where(warehouse::Column::StoreId.eq(store));
    }
    let count = product::Entity::find()
        .filter(product::Column::Active.eq(true))
        .filter(product::Column::ControlsStock.eq(true))
        .filter(product::Column::Kind.eq("product"))
        .filter(product::Column::MinStock.gt(Decimal::ZERO))
        .filter(
            Expr::col((product::Entity, product::Column::MinStock))
                .gt(Func::coalesce([available.into(), Expr::val(Decimal::ZERO)])),
        )
        .count(conn)
        .await?;
    Ok(count as i64)
}

async fn top(
    state: &AppState,
    caller: &Caller,
    conn: &DbConn,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<Value> {
    let item = |column| Expr::col((sales_order_item::Entity, column));
    let total = item(sales_order_item::Column::Total)
        .sub(item(sales_order_item::Column::ApportionedDiscount))
        .sum();
    let rows: Vec<(Uuid, String, String, Decimal, Decimal)> = sales(state, caller, period, store)
        .await?
        .select_only()
        .columns([
            product::Column::Id,
            product::Column::Sku,
            product::Column::Name,
        ])
        .expr(sales_order_item::Column::Quantity.sum())
        .expr_as(total.clone(), "total")
        .join(
            JoinType::InnerJoin,
            sales_order::Relation::SalesOrderItem.def(),
        )
        .join(
            JoinType::InnerJoin,
            sales_order_item::Relation::Product.def(),
        )
        .group_by(product::Column::Id)
        .group_by(product::Column::Sku)
        .group_by(product::Column::Name)
        .order_by(total, Order::Desc)
        .order_by_asc(product::Column::Name)
        .limit(5)
        .into_tuple()
        .all(conn)
        .await?;
    Ok(json!(
        rows.iter()
            .map(|(id, sku, name, quantity, total)| {
                json!({"productId": id, "sku": sku, "name": name, "quantity": decimal(quantity, 4),
                    "total": decimal(total, 2)})
            })
            .collect::<Vec<_>>()
    ))
}

async fn summary(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "dashboard.read").await?;
    let store = origin.uuid("storeId")?;
    let current = period_of(&origin, "today")?;
    let conn = state.db.read(caller.company()?).await?;
    let now = figures(&state, &caller, &conn, current, store).await?;
    let before = figures(&state, &caller, &conn, current.previous(), store).await?;
    let change = (!before.1.is_zero()).then(|| {
        decimal(
            &scale((now.1 - before.1) * Decimal::from(100) / before.1, 2),
            2,
        )
    });
    let titles = caller.can(&state, "financial_titles.read").await?;
    let (receivable, payable) = if titles {
        (
            due(&conn, "receivable").await?,
            due(&conn, "payable").await?,
        )
    } else {
        (Value::Null, Value::Null)
    };
    let balances = if caller.can(&state, "financial_accounts.read").await? {
        accounts(&conn, store).await?
    } else {
        Value::Null
    };
    Ok(http::ok(json!({
        "dateFrom": current.from,
        "dateTo": current.to,
        "sales": {"current": figures_json(now), "previous": figures_json(before), "totalChangePercent": change},
        "serviceOrders": service_orders(&state, &caller, &conn, store).await?,
        "receivable": receivable,
        "payable": payable,
        "accounts": balances,
        "lowStock": low_stock(&conn, store).await?,
        "topProducts": top(&state, &caller, &conn, current, store).await?,
    })))
}

fn bucket(day: NaiveDate, by: &str) -> NaiveDate {
    match by {
        "week" => day - Days::new(u64::from(day.weekday().num_days_from_monday())),
        "month" => day.with_day(1).unwrap_or(day),
        _ => day,
    }
}

fn next(day: NaiveDate, by: &str) -> NaiveDate {
    match by {
        "week" => day + Days::new(7),
        "month" => day + Months::new(1),
        _ => day + Days::new(1),
    }
}

async fn sales_chart(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "dashboard.read").await?;
    let store = origin.uuid("storeId")?;
    let current = period_of(&origin, "30d")?;
    let by = origin.param("groupBy").unwrap_or("day");
    if !["day", "week", "month"].contains(&by) {
        return Err(Problem::field("groupBy", "Use day, week ou month.").into());
    }
    // Every bucket of the period, also the ones without sales
    let mut points: BTreeMap<NaiveDate, (i64, Decimal)> = BTreeMap::new();
    let mut day = bucket(current.from, by);
    while day <= current.to {
        points.insert(day, (0, Decimal::ZERO));
        day = next(day, by);
    }
    let rows: Vec<(chrono::DateTime<chrono::Utc>, Decimal)> =
        sales(&state, &caller, current, store)
            .await?
            .select_only()
            .columns([sales_order::Column::CompletedAt, sales_order::Column::Total])
            .into_tuple()
            .all(&*state.db.read(caller.company()?).await?)
            .await?;
    for (at, total) in rows {
        if let Some(point) = points.get_mut(&bucket(ids::local(at).date(), by)) {
            point.0 += 1;
            point.1 += total;
        }
    }
    Ok(http::ok(json!(
        points
            .iter()
            .map(|(date, (count, total))| {
                json!({"date": date, "count": count, "total": decimal(&scale(*total, 2), 2)})
            })
            .collect::<Vec<_>>()
    )))
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/v1/dashboard/summary", get(summary))
        .route("/v1/dashboard/sales-chart", get(sales_chart))
}
