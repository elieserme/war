//! The dashboard (04 §12.1): the sales of the period against the previous one, the open
//! service orders, what is due today and overdue, the balances, the low stock and the top
//! products; and the sales over time. The same visibility as the screens: without
//! sales.view_all only the user's sales, without service_orders.view_all only their orders;
//! titles and balances only with their read permissions.

use std::collections::BTreeMap;

use chrono::{Datelike, Duration, NaiveDate};
use rust_decimal::Decimal;
use sea_orm::{ConnectionTrait, DatabaseConnection, DatabaseTransaction, Value};
use serde::Serialize;
use uuid::Uuid;

use crate::clock::{self, Instant};
use crate::crud::Actor;
use crate::error::{Error, Result};
use crate::filters;
use crate::json::scaled;
use crate::stock::{scale, stmt};
use crate::tenant;

const OPEN_ORDERS: [&str; 7] = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

#[derive(Debug, Clone, Copy)]
struct Period {
    from: NaiveDate,
    to: NaiveDate,
}

impl Period {
    /// The period of the same length right before
    fn previous(self) -> Period {
        let days = (self.to - self.from).num_days() + 1;
        Period { from: self.from - Duration::days(days), to: self.from - Duration::days(1) }
    }
}

fn param<'a>(params: &'a [(String, String)], name: &str) -> Option<&'a str> {
    params.iter().find(|(k, _)| k == name).map(|(_, v)| v.as_str())
}

fn period_of(params: &[(String, String)], fallback: &str) -> Result<Period> {
    let today = clock::today();
    let since = |days: i64| Period { from: today - Duration::days(days), to: today };
    match param(params, "period").unwrap_or(fallback) {
        "today" => Ok(since(0)),
        "7d" => Ok(since(6)),
        "30d" => Ok(since(29)),
        "month" => Ok(Period { from: today.with_day(1).expect("day 1"), to: today }),
        "custom" => {
            let date = |name: &str| param(params, name).and_then(|t| NaiveDate::parse_from_str(t, "%Y-%m-%d").ok())
                .ok_or_else(|| Error::invalid(name, "Informe a data (AAAA-MM-DD)."));
            let (from, to) = (date("dateFrom")?, date("dateTo")?);
            if to < from || (to - from).num_days() >= 366 {
                return Err(Error::invalid("dateTo", "Período inválido (até 366 dias)."));
            }
            Ok(Period { from, to })
        }
        _ => Err(Error::invalid("period", "Use today, 7d, 30d, month ou custom.")),
    }
}

/// The completed sales of the period: in the store; without sales.view_all, the user's
fn sales(actor: &Actor, select: &str, p: Period, store: Option<Uuid>) -> (String, Vec<Value>) {
    let mut sql = format!("{select} where o.tenant_id = $1 and o.status = 'completed' and o.completed_at >= $2 and o.completed_at < $3");
    let mut values: Vec<Value> = vec![actor.tenant.clone().into(), clock::start_of_day(p.from).into(),
        clock::start_of_day(p.to + Duration::days(1)).into()];
    if let Some(s) = store {
        values.push(s.into());
        sql.push_str(&format!(" and o.store_id = ${}", values.len()));
    }
    if !actor.access.can("sales.view_all") {
        values.push(actor.user.into());
        sql.push_str(&format!(" and o.seller_id = ${}", values.len()));
    }
    (sql, values)
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = DashboardFigures)]
#[serde(rename_all = "camelCase")]
pub struct Figures {
    pub count: i64,
    pub total: String,
    pub average_ticket: String,
    #[serde(skip)]
    amount: Decimal,
}

async fn figures(txn: &DatabaseTransaction, actor: &Actor, p: Period, store: Option<Uuid>) -> Result<Figures> {
    let (sql, values) = sales(actor, "select count(*), coalesce(sum(o.total), 0) from sales_order o", p, store);
    let row = txn.query_one_raw(stmt(&sql, values)).await?.ok_or(Error::NotFound)?;
    let count: i64 = row.try_get_by_index(0)?;
    let total = scale(row.try_get_by_index(1)?, 2);
    let average = if count > 0 { scale(total / Decimal::from(count), 2) } else { Decimal::ZERO };
    Ok(Figures { count, total: scaled(total, 2), average_ticket: scaled(average, 2), amount: total })
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct StatusCount {
    pub status: &'static str,
    pub count: i64,
}

async fn service_orders(txn: &DatabaseTransaction, actor: &Actor, store: Option<Uuid>) -> Result<Option<Vec<StatusCount>>> {
    if !actor.access.can("service_orders.read") {
        return Ok(None);
    }
    let mut sql = "select status, count(*) from service_order where tenant_id = $1".to_string();
    let mut values: Vec<Value> = vec![actor.tenant.clone().into()];
    if let Some(s) = store {
        values.push(s.into());
        sql.push_str(&format!(" and store_id = ${}", values.len()));
    }
    if !actor.access.can("service_orders.view_all") {
        values.push(actor.user.into());
        sql.push_str(&format!(" and (technician_id = ${0} or attendant_id = ${0})", values.len()));
    }
    sql.push_str(" group by status");
    let mut counts = BTreeMap::new();
    for row in txn.query_all_raw(stmt(&sql, values)).await? {
        counts.insert(row.try_get_by_index::<String>(0)?, row.try_get_by_index::<i64>(1)?);
    }
    Ok(Some(OPEN_ORDERS.iter().map(|s| StatusCount { status: s, count: counts.get(*s).copied().unwrap_or(0) }).collect()))
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct Due {
    pub today: String,
    pub overdue: String,
}

/// What is due today and what is overdue, of the open installments of the kind
async fn due(txn: &DatabaseTransaction, tenant: &str, kind: &str) -> Result<Due> {
    let row = txn.query_one_raw(stmt("select coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date = $3), 0), \
        coalesce(sum(i.amount - i.paid_amount) filter (where i.due_date < $3), 0) \
        from financial_title t join financial_installment i on i.tenant_id = t.tenant_id and i.title_id = t.id \
        where t.tenant_id = $1 and t.kind = $2 and i.status in ('open', 'partial') and i.due_date <= $3",
        vec![tenant.into(), kind.into(), clock::today().into()])).await?.ok_or(Error::NotFound)?;
    Ok(Due { today: scaled(scale(row.try_get_by_index(0)?, 2), 2), overdue: scaled(scale(row.try_get_by_index(1)?, 2), 2) })
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct Balance {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub balance: String,
}

async fn accounts(txn: &DatabaseTransaction, tenant: &str, store: Option<Uuid>) -> Result<Vec<Balance>> {
    let rows = txn.query_all_raw(stmt("select id, name, kind, current_balance from financial_account where tenant_id = $1 \
        and active and ($2::uuid is null or store_id = $2 or store_id is null) order by name", vec![tenant.into(), store.into()])).await?;
    rows.iter().map(|r| Ok(Balance { id: r.try_get_by_index(0)?, name: r.try_get_by_index(1)?, kind: r.try_get_by_index(2)?,
        balance: scaled(r.try_get_by_index(3)?, 2) })).collect()
}

/// The products whose available quantity (of the store's warehouses) is below the minimum
async fn low_stock(txn: &DatabaseTransaction, tenant: &str, store: Option<Uuid>) -> Result<i64> {
    let row = txn.query_one_raw(stmt("select count(*) from product p where p.tenant_id = $1 and p.active and p.controls_stock \
        and p.kind = 'product' and p.min_stock > 0 and p.min_stock > coalesce((select sum(b.quantity - b.reserved_quantity) \
        from stock_balance b join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id \
        where b.tenant_id = p.tenant_id and b.product_id = p.id and ($2::uuid is null or w.store_id = $2)), 0)",
        vec![tenant.into(), store.into()])).await?.ok_or(Error::NotFound)?;
    Ok(row.try_get_by_index(0)?)
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TopProduct {
    pub product_id: Uuid,
    pub sku: String,
    pub name: String,
    pub quantity: String,
    pub total: String,
}

async fn top(txn: &DatabaseTransaction, actor: &Actor, p: Period, store: Option<Uuid>) -> Result<Vec<TopProduct>> {
    let (mut sql, values) = sales(actor, "select p.id, p.sku, p.name, sum(i.quantity), sum(i.total - i.apportioned_discount) \
        from sales_order o join sales_order_item i on i.tenant_id = o.tenant_id and i.sales_order_id = o.id \
        join product p on p.tenant_id = i.tenant_id and p.id = i.product_id", p, store);
    sql.push_str(" group by p.id, p.sku, p.name order by 5 desc, p.name limit 5");
    let rows = txn.query_all_raw(stmt(&sql, values)).await?;
    rows.iter().map(|r| Ok(TopProduct { product_id: r.try_get_by_index(0)?, sku: r.try_get_by_index(1)?, name: r.try_get_by_index(2)?,
        quantity: scaled(r.try_get_by_index(3)?, 4), total: scaled(r.try_get_by_index(4)?, 2) })).collect()
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesFigures {
    pub current: Figures,
    pub previous: Figures,
    pub total_change_percent: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = DashboardSummary)]
#[serde(rename_all = "camelCase")]
pub struct Summary {
    pub date_from: NaiveDate,
    pub date_to: NaiveDate,
    pub sales: SalesFigures,
    pub service_orders: Option<Vec<StatusCount>>,
    pub receivable: Option<Due>,
    pub payable: Option<Due>,
    pub accounts: Option<Vec<Balance>>,
    pub low_stock: i64,
    pub top_products: Vec<TopProduct>,
}

/// dashboard.read and the store of ?storeId=
fn start(actor: &Actor, params: &[(String, String)]) -> Result<Option<Uuid>> {
    actor.require("dashboard.read")?;
    filters::uuid_param(params, "storeId")
}

/// The figures of the period (?period=today, 7d, 30d, month or custom with dateFrom and
/// dateTo; today by default)
pub async fn summary(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Summary> {
    let store = start(actor, params)?;
    let current = period_of(params, "today")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let tenant = actor.tenant.as_str();
    let now = figures(&txn, actor, current, store).await?;
    let before = figures(&txn, actor, current.previous(), store).await?;
    let change = (!before.amount.is_zero()).then(|| scaled(scale((now.amount - before.amount) * Decimal::ONE_HUNDRED / before.amount, 2), 2));
    let titles = actor.access.can("financial_titles.read");
    let receivable = if titles { Some(due(&txn, tenant, "receivable").await?) } else { None };
    let payable = if titles { Some(due(&txn, tenant, "payable").await?) } else { None };
    let accounts = if actor.access.can("financial_accounts.read") { Some(accounts(&txn, tenant, store).await?) } else { None };
    let summary = Summary {
        date_from: current.from, date_to: current.to,
        service_orders: service_orders(&txn, actor, store).await?, receivable, payable, accounts,
        low_stock: low_stock(&txn, tenant, store).await?, top_products: top(&txn, actor, current, store).await?,
        sales: SalesFigures { current: now, previous: before, total_change_percent: change },
    };
    Ok(summary)
}

fn bucket(day: NaiveDate, by: &str) -> NaiveDate {
    match by {
        "week" => day - Duration::days(day.weekday().num_days_from_monday() as i64),
        "month" => day.with_day(1).expect("day 1"),
        _ => day,
    }
}

fn next(day: NaiveDate, by: &str) -> NaiveDate {
    match by {
        "week" => day + Duration::days(7),
        "month" => crate::ledger::add_months(day, 1),
        _ => day + Duration::days(1),
    }
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesChartPoint)]
pub struct Point {
    pub date: NaiveDate,
    pub count: i64,
    pub total: String,
}

/// The completed sales by day, week or month of the period (30d by default), every bucket
/// also without sales
pub async fn sales_chart(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Vec<Point>> {
    let store = start(actor, params)?;
    let current = period_of(params, "30d")?;
    let by = param(params, "groupBy").unwrap_or("day");
    if !["day", "week", "month"].contains(&by) {
        return Err(Error::invalid("groupBy", "Use day, week ou month."));
    }
    let mut buckets: BTreeMap<NaiveDate, (i64, Decimal)> = BTreeMap::new();
    let mut day = bucket(current.from, by);
    while day <= current.to {
        buckets.insert(day, (0, Decimal::ZERO));
        day = next(day, by);
    }
    let (sql, values) = sales(actor, "select o.completed_at, o.total from sales_order o", current, store);
    let txn = tenant::read(db, &actor.tenant).await?;
    let rows = txn.query_all_raw(stmt(&sql, values)).await?;
    for row in rows {
        let at: Instant = row.try_get_by_index(0)?;
        let local = (at.with_timezone(&chrono::Utc) - Duration::hours(3)).date_naive();
        if let Some(b) = buckets.get_mut(&bucket(local, by)) {
            b.0 += 1;
            b.1 += row.try_get_by_index::<Decimal>(1)?;
        }
    }
    Ok(buckets.into_iter().map(|(date, (count, total))| Point { date, count, total: scaled(scale(total, 2), 2) }).collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_previous_period_has_the_same_length() {
        let d = |s: &str| NaiveDate::parse_from_str(s, "%Y-%m-%d").unwrap();
        let p = Period { from: d("2026-11-01"), to: d("2026-11-07") }.previous();
        assert_eq!((p.from, p.to), (d("2026-10-25"), d("2026-10-31")));
        assert_eq!(bucket(d("2026-11-08"), "week"), d("2026-11-02"));
        assert_eq!(bucket(d("2026-11-08"), "month"), d("2026-11-01"));
    }
}
