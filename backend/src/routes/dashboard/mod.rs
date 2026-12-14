use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Query, State},
    routing::get,
};
use chrono::{Datelike, Duration, NaiveDate};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, Postgres, QueryBuilder};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult},
    ids::{start_of_day_brt, today_brt},
};
use crate::routes::finance::service::{add_months, scale2};

const OPEN_SERVICE_ORDERS: &[&str] = &[
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
    "completed",
];

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/dashboard/summary", get(dashboard_summary))
        .route("/v1/dashboard/sales-chart", get(dashboard_sales_chart))
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct DatePeriod {
    pub from: NaiveDate,
    pub to: NaiveDate,
}

impl DatePeriod {
    pub fn previous(self) -> Self {
        let days = (self.to - self.from).num_days() + 1;
        Self {
            from: self.from - Duration::days(days),
            to: self.from - Duration::days(1),
        }
    }
}

pub fn resolve_period(
    period: Option<&str>,
    date_from: Option<NaiveDate>,
    date_to: Option<NaiveDate>,
    fallback: &str,
    today: NaiveDate,
) -> AppResult<DatePeriod> {
    let name = period
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or(fallback);
    match name {
        "today" => Ok(DatePeriod {
            from: today,
            to: today,
        }),
        "7d" => Ok(DatePeriod {
            from: today - Duration::days(6),
            to: today,
        }),
        "30d" => Ok(DatePeriod {
            from: today - Duration::days(29),
            to: today,
        }),
        "month" => Ok(DatePeriod {
            from: NaiveDate::from_ymd_opt(today.year(), today.month(), 1).unwrap_or(today),
            to: today,
        }),
        "custom" => {
            let from = date_from
                .ok_or_else(|| AppError::invalid("dateFrom", "Informe a data (AAAA-MM-DD)."))?;
            let to = date_to
                .ok_or_else(|| AppError::invalid("dateTo", "Informe a data (AAAA-MM-DD)."))?;
            if to < from || (to - from).num_days() >= 366 {
                return Err(AppError::invalid(
                    "dateTo",
                    "Período inválido (até 366 dias).",
                ));
            }
            Ok(DatePeriod { from, to })
        }
        _ => Err(AppError::invalid(
            "period",
            "Use today, 7d, 30d, month ou custom.",
        )),
    }
}

pub fn bucket_date(day: NaiveDate, group_by: &str) -> NaiveDate {
    match group_by {
        "week" => {
            let days_from_monday = day.weekday().num_days_from_monday() as i64;
            day - Duration::days(days_from_monday)
        }
        "month" => NaiveDate::from_ymd_opt(day.year(), day.month(), 1).unwrap_or(day),
        _ => day,
    }
}

pub fn next_bucket(day: NaiveDate, group_by: &str) -> NaiveDate {
    match group_by {
        "week" => day + Duration::days(7),
        "month" => add_months(day, 1),
        _ => day + Duration::days(1),
    }
}

// ---------------------------------------------------------------------------
// DTOs
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct SummaryQuery {
    pub period: Option<String>,
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
    pub store_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct SalesChartQuery {
    pub period: Option<String>,
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
    pub store_id: Option<Uuid>,
    pub group_by: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesFiguresView {
    pub count: i64,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub average_ticket: Decimal,
}

impl SalesFiguresView {
    fn from_raw(count: i64, total: Decimal) -> Self {
        let total = scale2(total);
        let average_ticket = if count > 0 {
            scale2(total / Decimal::from(count))
        } else {
            scale2(Decimal::ZERO)
        };
        Self {
            count,
            total,
            average_ticket,
        }
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct DashboardSalesView {
    pub current: SalesFiguresView,
    pub previous: SalesFiguresView,
    #[serde(with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub total_change_percent: Option<Decimal>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderCountView {
    pub status: String,
    pub count: i64,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct DueSummaryView {
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub today: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub overdue: Decimal,
}

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct DashboardAccountView {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub balance: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TopProductView {
    pub product_id: Uuid,
    pub sku: String,
    pub name: String,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub quantity: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct DashboardSummaryResponse {
    pub date_from: NaiveDate,
    pub date_to: NaiveDate,
    pub sales: DashboardSalesView,
    pub service_orders: Option<Vec<ServiceOrderCountView>>,
    pub receivable: Option<DueSummaryView>,
    pub payable: Option<DueSummaryView>,
    pub accounts: Option<Vec<DashboardAccountView>>,
    pub low_stock: i64,
    pub sales_to_review: i64,
    pub top_products: Vec<TopProductView>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesChartPointView {
    pub date: NaiveDate,
    pub count: i64,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
}

// ---------------------------------------------------------------------------
// Queries
// ---------------------------------------------------------------------------

fn push_sales_where<'a>(
    qb: &mut QueryBuilder<'a, Postgres>,
    tenant: &'a str,
    caller: &'a Caller,
    period: DatePeriod,
    store: Option<Uuid>,
) {
    qb.push(" WHERE o.tenant_id = ");
    qb.push_bind(tenant);
    qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
    qb.push_bind(start_of_day_brt(period.from));
    qb.push(" AND o.completed_at < ");
    qb.push_bind(start_of_day_brt(period.to + Duration::days(1)));
    if let Some(sid) = store {
        qb.push(" AND o.store_id = ");
        qb.push_bind(sid);
    } else if let Some(scope) = caller.store_scope() {
        if !scope.is_empty() {
            qb.push(" AND o.store_id = ANY(");
            qb.push_bind(scope.to_vec());
            qb.push(")");
        }
    }
    if !caller.can("sales.view_all") {
        qb.push(" AND o.seller_id = ");
        qb.push_bind(caller.user_id);
    }
}

#[derive(Debug, FromRow)]
struct DashboardSummaryDbRow {
    cur_count: i64,
    cur_total: Decimal,
    prev_count: i64,
    prev_total: Decimal,
    rec_today: Decimal,
    rec_overdue: Decimal,
    pay_today: Decimal,
    pay_overdue: Decimal,
    low_stock: i64,
    sales_to_review: i64,
    service_orders_json: serde_json::Value,
    accounts_json: serde_json::Value,
    top_products_json: serde_json::Value,
}

#[derive(Debug, Deserialize)]
struct RawSoCount {
    status: String,
    count: i64,
}

#[derive(Debug, Deserialize)]
struct RawAccount {
    id: Uuid,
    name: String,
    kind: String,
    balance: Decimal,
}

#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase")]
struct RawTopProduct {
    product_id: Uuid,
    sku: String,
    name: String,
    quantity: Decimal,
    total: Decimal,
}

#[utoipa::path(
    get,
    path = "/v1/dashboard/summary",
    tag = "Dashboard",
    params(SummaryQuery),
    responses((status = 200, body = DashboardSummaryResponse)),
    security(("Bearer" = []))
)]
pub async fn dashboard_summary(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<SummaryQuery>,
) -> AppResult<Json<DashboardSummaryResponse>> {
    let tenant = caller.allow("dashboard.read")?;
    if let Some(sid) = query.store_id {
        if !caller.allowed_store(sid) {
            return Err(AppError::forbidden(
                "store_forbidden",
                "Você não tem acesso a esta loja.",
            ));
        }
    }
    let today = today_brt();
    let current = resolve_period(
        query.period.as_deref(),
        query.date_from,
        query.date_to,
        "today",
        today,
    )?;
    let previous = current.previous();

    let can_sales = caller.can("sales.read");
    let can_so = caller.can("service_orders.read");
    let can_titles = caller.can("financial_titles.read");
    let can_accounts = caller.can("financial_accounts.read");
    let can_low_stock = caller.can("stock.read") || caller.can("products.read");

    let cur_from = start_of_day_brt(current.from);
    let cur_to = start_of_day_brt(current.to + Duration::days(1));
    let prev_from = start_of_day_brt(previous.from);
    let prev_to = start_of_day_brt(previous.to + Duration::days(1));

    // Consolidate all dashboard widgets into a single PostgreSQL round-trip (1 pool conn).
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new("WITH ");

    // 1. Sales current & previous in a single scan over [prev_from, cur_to)
    if can_sales {
        qb.push("sales_agg AS (SELECT ");
        qb.push("COUNT(*) FILTER (WHERE o.completed_at >= ");
        qb.push_bind(cur_from);
        qb.push(") AS cur_count, COALESCE(SUM(o.total) FILTER (WHERE o.completed_at >= ");
        qb.push_bind(cur_from);
        qb.push("), 0) AS cur_total, COUNT(*) FILTER (WHERE o.completed_at < ");
        qb.push_bind(prev_to);
        qb.push(") AS prev_count, COALESCE(SUM(o.total) FILTER (WHERE o.completed_at < ");
        qb.push_bind(prev_to);
        qb.push("), 0) AS prev_total FROM public.sales_order o WHERE o.tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND o.status = 'completed' AND o.completed_at >= ");
        qb.push_bind(prev_from);
        qb.push(" AND o.completed_at < ");
        qb.push_bind(cur_to);
        if let Some(sid) = query.store_id {
            qb.push(" AND o.store_id = ");
            qb.push_bind(sid);
        } else if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND o.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
        if !caller.can("sales.view_all") {
            qb.push(" AND o.seller_id = ");
            qb.push_bind(caller.user_id);
        }
        qb.push("), ");
    } else {
        qb.push("sales_agg AS (SELECT 0::bigint AS cur_count, 0::numeric AS cur_total, 0::bigint AS prev_count, 0::numeric AS prev_total), ");
    }

    // 2. Receivable & Payable due today / overdue in a single scan
    if can_titles {
        qb.push("due_agg AS (SELECT ");
        qb.push("COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'receivable' AND i.due_date = ");
        qb.push_bind(today);
        qb.push("), 0) AS rec_today, COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'receivable' AND i.due_date < ");
        qb.push_bind(today);
        qb.push("), 0) AS rec_overdue, COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'payable' AND i.due_date = ");
        qb.push_bind(today);
        qb.push("), 0) AS pay_today, COALESCE(SUM(i.amount - i.paid_amount) FILTER (WHERE t.kind = 'payable' AND i.due_date < ");
        qb.push_bind(today);
        qb.push("), 0) AS pay_overdue FROM public.financial_title t JOIN public.financial_installment i ON i.tenant_id = t.tenant_id AND i.title_id = t.id WHERE t.tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND t.kind IN ('receivable', 'payable') AND i.status IN ('open', 'partial') AND i.due_date <= ");
        qb.push_bind(today);
        qb.push(") ");
    } else {
        qb.push("due_agg AS (SELECT 0::numeric AS rec_today, 0::numeric AS rec_overdue, 0::numeric AS pay_today, 0::numeric AS pay_overdue) ");
    }

    qb.push(
        "SELECT s.cur_count, s.cur_total, s.prev_count, s.prev_total, \
         d.rec_today, d.rec_overdue, d.pay_today, d.pay_overdue, ",
    );

    // 3. Low stock
    if can_low_stock {
        qb.push(
            "(SELECT COUNT(*) FROM public.product p WHERE p.tenant_id = ",
        );
        qb.push_bind(tenant);
        qb.push(
            " AND p.active AND p.controls_stock AND p.kind = 'product' AND p.min_stock > 0 \
             AND p.min_stock > COALESCE((SELECT SUM(b.quantity - b.reserved_quantity) \
             FROM public.stock_balance b JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id \
             WHERE b.tenant_id = p.tenant_id AND b.product_id = p.id",
        );
        if let Some(sid) = query.store_id {
            qb.push(" AND w.store_id = ");
            qb.push_bind(sid);
        } else if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND w.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
        qb.push("), 0)) AS low_stock, ");
    } else {
        qb.push("0::bigint AS low_stock, ");
    }

    // 4. Sales to review
    if can_sales {
        qb.push("(SELECT COUNT(*) FROM public.sales_order o WHERE o.tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND o.stock_review AND o.status <> 'cancelled'");
        if let Some(sid) = query.store_id {
            qb.push(" AND o.store_id = ");
            qb.push_bind(sid);
        } else if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND o.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
        if !caller.can("sales.view_all") {
            qb.push(" AND o.seller_id = ");
            qb.push_bind(caller.user_id);
        }
        qb.push(") AS sales_to_review, ");
    } else {
        qb.push("0::bigint AS sales_to_review, ");
    }

    // 5. Open service orders grouped by status
    if can_so {
        let open_list: Vec<String> = OPEN_SERVICE_ORDERS.iter().map(|s| s.to_string()).collect();
        qb.push("COALESCE((SELECT jsonb_agg(jsonb_build_object('status', t.status, 'count', t.cnt)) FROM (SELECT status, COUNT(*) AS cnt FROM public.service_order WHERE tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND status = ANY(");
        qb.push_bind(open_list);
        qb.push(")");
        if let Some(sid) = query.store_id {
            qb.push(" AND store_id = ");
            qb.push_bind(sid);
        } else if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
        if !caller.can("service_orders.view_all") {
            qb.push(" AND (technician_id = ");
            qb.push_bind(caller.user_id);
            qb.push(" OR attendant_id = ");
            qb.push_bind(caller.user_id);
            qb.push(")");
        }
        qb.push(" GROUP BY status) t), '[]'::jsonb) AS service_orders_json, ");
    } else {
        qb.push("'[]'::jsonb AS service_orders_json, ");
    }

    // 6. Active financial accounts
    if can_accounts {
        qb.push("COALESCE((SELECT jsonb_agg(jsonb_build_object('id', a.id, 'name', a.name, 'kind', a.kind, 'balance', a.current_balance::text) ORDER BY a.name) FROM public.financial_account a WHERE a.tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND a.active");
        if let Some(sid) = query.store_id {
            qb.push(" AND (a.store_id = ");
            qb.push_bind(sid);
            qb.push(" OR a.store_id IS NULL)");
        } else if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND (a.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(") OR a.store_id IS NULL)");
            }
        }
        qb.push("), '[]'::jsonb) AS accounts_json, ");
    } else {
        qb.push("'[]'::jsonb AS accounts_json, ");
    }

    // 7. Top 5 products
    if can_sales {
        qb.push("COALESCE((SELECT jsonb_agg(jsonb_build_object('productId', tp.id, 'sku', tp.sku, 'name', tp.name, 'quantity', tp.qty::text, 'total', tp.tot::text)) FROM (SELECT p.id, p.sku, p.name, SUM(i.quantity) AS qty, SUM(i.total - i.apportioned_discount) AS tot FROM public.sales_order o JOIN public.sales_order_item i ON i.tenant_id = o.tenant_id AND i.sales_order_id = o.id JOIN public.product p ON p.tenant_id = i.tenant_id AND p.id = i.product_id");
        push_sales_where(&mut qb, tenant, &caller, current, query.store_id);
        qb.push(" GROUP BY p.id, p.sku, p.name ORDER BY 5 DESC, p.name LIMIT 5) tp), '[]'::jsonb) AS top_products_json ");
    } else {
        qb.push("'[]'::jsonb AS top_products_json ");
    }

    qb.push("FROM sales_agg s CROSS JOIN due_agg d");

    let row: DashboardSummaryDbRow = qb.build_query_as().fetch_one(&state.db).await?;

    let cur_total = scale2(row.cur_total);
    let prev_total = scale2(row.prev_total);
    let total_change_percent = if !prev_total.is_zero() {
        Some(scale2(
            (cur_total - prev_total) * Decimal::from(100) / prev_total,
        ))
    } else {
        None
    };

    let service_orders = if can_so {
        let parsed: Vec<RawSoCount> =
            serde_json::from_value(row.service_orders_json).unwrap_or_default();
        let map: HashMap<String, i64> = parsed.into_iter().map(|r| (r.status, r.count)).collect();
        Some(
            OPEN_SERVICE_ORDERS
                .iter()
                .map(|s| ServiceOrderCountView {
                    status: (*s).to_string(),
                    count: map.get(*s).copied().unwrap_or(0),
                })
                .collect(),
        )
    } else {
        None
    };

    let (receivable, payable) = if can_titles {
        (
            Some(DueSummaryView {
                today: scale2(row.rec_today),
                overdue: scale2(row.rec_overdue),
            }),
            Some(DueSummaryView {
                today: scale2(row.pay_today),
                overdue: scale2(row.pay_overdue),
            }),
        )
    } else {
        (None, None)
    };

    let accounts = if can_accounts {
        let parsed: Vec<RawAccount> =
            serde_json::from_value(row.accounts_json).unwrap_or_default();
        Some(
            parsed
                .into_iter()
                .map(|a| DashboardAccountView {
                    id: a.id,
                    name: a.name,
                    kind: a.kind,
                    balance: scale2(a.balance),
                })
                .collect(),
        )
    } else {
        None
    };

    let top_products = if can_sales {
        let parsed: Vec<RawTopProduct> =
            serde_json::from_value(row.top_products_json).unwrap_or_default();
        parsed
            .into_iter()
            .map(|tp| TopProductView {
                product_id: tp.product_id,
                sku: tp.sku,
                name: tp.name,
                quantity: tp.quantity.round_dp(4),
                total: scale2(tp.total),
            })
            .collect()
    } else {
        Vec::new()
    };

    Ok(Json(DashboardSummaryResponse {
        date_from: current.from,
        date_to: current.to,
        sales: DashboardSalesView {
            current: SalesFiguresView::from_raw(row.cur_count, cur_total),
            previous: SalesFiguresView::from_raw(row.prev_count, prev_total),
            total_change_percent,
        },
        service_orders,
        receivable,
        payable,
        accounts,
        low_stock: row.low_stock,
        sales_to_review: row.sales_to_review,
        top_products,
    }))
}

#[utoipa::path(
    get,
    path = "/v1/dashboard/sales-chart",
    tag = "Dashboard",
    params(SalesChartQuery),
    responses((status = 200, body = Vec<SalesChartPointView>)),
    security(("Bearer" = []))
)]
pub async fn dashboard_sales_chart(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<SalesChartQuery>,
) -> AppResult<Json<Vec<SalesChartPointView>>> {
    let tenant = caller.allow("dashboard.read")?;
    if let Some(sid) = query.store_id {
        if !caller.allowed_store(sid) {
            return Err(AppError::forbidden(
                "store_forbidden",
                "Você não tem acesso a esta loja.",
            ));
        }
    }
    let current = resolve_period(
        query.period.as_deref(),
        query.date_from,
        query.date_to,
        "30d",
        today_brt(),
    )?;
    let by = query
        .group_by
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or("day");
    if !matches!(by, "day" | "week" | "month") {
        return Err(AppError::invalid("groupBy", "Use day, week ou month."));
    }

    let mut buckets = Vec::new();
    let mut counts: HashMap<NaiveDate, i64> = HashMap::new();
    let mut totals: HashMap<NaiveDate, Decimal> = HashMap::new();
    let mut day = bucket_date(current.from, by);
    while day <= current.to {
        buckets.push(day);
        counts.insert(day, 0);
        totals.insert(day, Decimal::ZERO);
        day = next_bucket(day, by);
    }

    if caller.can("sales.read") {
        let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
            "SELECT ((o.completed_at AT TIME ZONE 'UTC') - INTERVAL '3 hours')::date, COUNT(*), COALESCE(SUM(o.total), 0) FROM public.sales_order o",
        );
        push_sales_where(&mut qb, tenant, &caller, current, query.store_id);
        qb.push(" GROUP BY 1");
        let rows: Vec<(NaiveDate, i64, Decimal)> = qb.build_query_as().fetch_all(&state.db).await?;
        for (d, cnt, tot) in rows {
            let b = bucket_date(d, by);
            if let Some(entry) = totals.get_mut(&b) {
                *entry += tot;
                *counts.entry(b).or_insert(0) += cnt;
            }
        }
    }

    let points = buckets
        .into_iter()
        .map(|d| SalesChartPointView {
            date: d,
            count: counts.get(&d).copied().unwrap_or(0),
            total: scale2(totals.get(&d).copied().unwrap_or(Decimal::ZERO)),
        })
        .collect();

    Ok(Json(points))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn period_and_bucketing() {
        let today = NaiveDate::from_ymd_opt(2026, 12, 14).unwrap();
        let p = resolve_period(Some("7d"), None, None, "today", today).unwrap();
        assert_eq!(p.from, NaiveDate::from_ymd_opt(2026, 12, 8).unwrap());
        assert_eq!(p.to, today);
        let prev = p.previous();
        assert_eq!(prev.from, NaiveDate::from_ymd_opt(2026, 12, 1).unwrap());
        assert_eq!(prev.to, NaiveDate::from_ymd_opt(2026, 12, 7).unwrap());

        // 2026-12-14 is Monday -> week bucket is 2026-12-14; 2026-12-16 (Wed) -> 2026-12-14
        let wed = NaiveDate::from_ymd_opt(2026, 12, 16).unwrap();
        assert_eq!(bucket_date(wed, "week"), today);
        assert_eq!(
            bucket_date(wed, "month"),
            NaiveDate::from_ymd_opt(2026, 12, 1).unwrap()
        );
    }
}
