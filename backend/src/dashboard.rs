//! The dashboard (04 §12.1): the sales of the period against the previous one, the open
//! service orders, what is due today and overdue, the balances, the low stock and the top
//! products; and the sales over time. The same visibility as the screens: without
//! sales.view_all only the user's sales, without service_orders.view_all only their
//! orders; titles and balances only with their read permissions.

use std::collections::{BTreeMap, HashMap};

use axum::Router;
use axum::extract::State;
use axum::response::Response;
use axum::routing::get;
use chrono::{Datelike, Days, Months, NaiveDate};
use rust_decimal::Decimal;
use serde_json::{Value, json};
use sqlx::{PgConnection, Postgres, QueryBuilder};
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
    select: &str,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<QueryBuilder<Postgres>> {
    let mut query = QueryBuilder::new(format!("{select} where o.tenant_id = "));
    query
        .push_bind(caller.company()?.to_string())
        .push(" and o.status = 'completed' and o.completed_at >= ")
        .push_bind(ids::start_of_day(period.from))
        .push(" and o.completed_at < ")
        .push_bind(ids::start_of_day(period.to + Days::new(1)));
    if let Some(store) = store {
        query.push(" and o.store_id = ").push_bind(store);
    }
    if !caller.can(state, "sales.view_all").await? {
        query.push(" and o.seller_id = ").push_bind(caller.user_id);
    }
    Ok(query)
}

async fn figures(
    state: &AppState,
    caller: &Caller,
    conn: &mut PgConnection,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<(i64, Decimal)> {
    let select = "select count(*), coalesce(sum(o.total), 0) from sales_order o";
    let mut query = sales(state, caller, select, period, store).await?;
    let (count, total): (i64, Decimal) = query.build_query_as().fetch_one(conn).await?;
    Ok((count, scale(total, 2)))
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
    conn: &mut PgConnection,
    store: Option<Uuid>,
) -> ApiResult<Value> {
    if !caller.can(state, "service_orders.read").await? {
        return Ok(Value::Null);
    }
    let mut query = QueryBuilder::<Postgres>::new(
        "select status, count(*) from service_order where tenant_id = ",
    );
    query
        .push_bind(caller.company()?.to_string())
        .push(" and status = any(")
        .push_bind(OPEN_ORDERS.to_vec())
        .push(")");
    if let Some(store) = store {
        query.push(" and store_id = ").push_bind(store);
    }
    if !caller.can(state, "service_orders.view_all").await? {
        query
            .push(" and (technician_id = ")
            .push_bind(caller.user_id)
            .push(" or attendant_id = ")
            .push_bind(caller.user_id)
            .push(")");
    }
    query.push(" group by status");
    let counts: HashMap<String, i64> = query
        .build_query_as::<(String, i64)>()
        .fetch_all(conn)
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
async fn due(conn: &mut PgConnection, tenant: &str, kind: &str) -> ApiResult<Value> {
    let today = ids::today();
    let (today_amount, overdue): (Decimal, Decimal) = sqlx::query_as(
        "select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = $3), 0),
                coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < $3), 0)
         from financial_title t join financial_installment i on i.title_id = t.id
         where t.tenant_id = $1 and t.kind = $2 and i.status in ('open', 'partial') and i.due_date <= $3",
    )
    .bind(tenant)
    .bind(kind)
    .bind(today)
    .fetch_one(conn)
    .await?;
    Ok(json!({
        "today": decimal(&scale(today_amount, 2), 2),
        "overdue": decimal(&scale(overdue, 2), 2),
    }))
}

async fn accounts(conn: &mut PgConnection, tenant: &str, store: Option<Uuid>) -> ApiResult<Value> {
    let rows: Vec<(Uuid, String, String, Decimal)> = sqlx::query_as(
        "select id, name, kind, current_balance from financial_account
         where tenant_id = $1 and active and ($2::uuid is null or store_id = $2 or store_id is null) order by name",
    )
    .bind(tenant)
    .bind(store)
    .fetch_all(conn)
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
async fn low_stock(conn: &mut PgConnection, tenant: &str, store: Option<Uuid>) -> ApiResult<i64> {
    Ok(sqlx::query_scalar(
        "select count(*) from product p where p.tenant_id = $1 and p.active and p.controls_stock
         and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity)
         from stock_balance b join warehouse w on w.id = b.warehouse_id
         where b.tenant_id = $1 and b.product_id = p.id and ($2::uuid is null or w.store_id = $2)), 0)",
    )
    .bind(tenant)
    .bind(store)
    .fetch_one(conn)
    .await?)
}

async fn top(
    state: &AppState,
    caller: &Caller,
    conn: &mut PgConnection,
    period: Period,
    store: Option<Uuid>,
) -> ApiResult<Value> {
    let select = "select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount)
         from sales_order o join sales_order_item i on i.sales_order_id = o.id join product p on p.id = i.product_id";
    let mut query = sales(state, caller, select, period, store).await?;
    query.push(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5");
    let rows: Vec<(Uuid, String, String, Decimal, Decimal)> =
        query.build_query_as().fetch_all(conn).await?;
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
    let tenant = caller.company()?.to_string();
    let mut conn = state.db.acquire().await?;
    let now = figures(&state, &caller, &mut conn, current, store).await?;
    let before = figures(&state, &caller, &mut conn, current.previous(), store).await?;
    let change = (!before.1.is_zero()).then(|| {
        decimal(
            &scale((now.1 - before.1) * Decimal::from(100) / before.1, 2),
            2,
        )
    });
    let titles = caller.can(&state, "financial_titles.read").await?;
    let (receivable, payable) = if titles {
        (
            due(&mut conn, &tenant, "receivable").await?,
            due(&mut conn, &tenant, "payable").await?,
        )
    } else {
        (Value::Null, Value::Null)
    };
    let balances = if caller.can(&state, "financial_accounts.read").await? {
        accounts(&mut conn, &tenant, store).await?
    } else {
        Value::Null
    };
    Ok(http::ok(json!({
        "dateFrom": current.from,
        "dateTo": current.to,
        "sales": {"current": figures_json(now), "previous": figures_json(before), "totalChangePercent": change},
        "serviceOrders": service_orders(&state, &caller, &mut conn, store).await?,
        "receivable": receivable,
        "payable": payable,
        "accounts": balances,
        "lowStock": low_stock(&mut conn, &tenant, store).await?,
        "topProducts": top(&state, &caller, &mut conn, current, store).await?,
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
    let select = "select o.completed_at, o.total from sales_order o";
    let mut query = sales(&state, &caller, select, current, store).await?;
    let rows: Vec<(chrono::DateTime<chrono::Utc>, Decimal)> =
        query.build_query_as().fetch_all(&state.db).await?;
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
