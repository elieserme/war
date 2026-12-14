use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, Duration, NaiveDate, Utc};
use rust_decimal::{Decimal, RoundingStrategy};
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::{FromRow, PgConnection, PgPool, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, next_document_number,
        record_audit,
    },
    auth::Caller,
    company_settings::CompanySettings,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_v7, local_date_brt, new_id, now_utc, today_brt},
    jwt::JwtService,
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::contracts::{
    self, FilledContractView, KIND_SALE, Values, fill_company, fill_customer, fill_store,
    fill_today, filled_contract,
};
use crate::routes::finance::service::{SALES_CATEGORY, fmt_dec2, fmt_dec2_opt, scale2};
use crate::routes::sales::cash::apply_late_cash;
use crate::routes::sales::charges::{
    Charge, PaymentSpec, check_payments, collect_payments, undo_charges,
};
use crate::routes::sales::print::{
    PrintPartyView, company_party, customer_party, in_words, partner_contact, store_party,
};
use crate::routes::stock::service::{
    DIR_IN, DIR_OUT, StockLine, StockSource, move_lines, rebalance_reservation, release_lines,
    reserve_lines, resolve_store_warehouse,
};

pub const ENTITY_ORDER: &str = "SalesOrder";
pub const VIEW_ALL: &str = "sales.view_all";
pub const VIEW_COST: &str = "products.view_cost";
pub const OFFLINE_PERM: &str = "sales.offline";
pub const CANCEL_WINDOW_DAYS: i64 = 7;
pub const EXPIRY_LOCK: i64 = 1101;

const CHANNELS: &[&str] = &[
    "counter", "pos", "mobile", "phone", "online", "field", "desktop",
];
const EDITABLE: &[&str] = &["draft", "quote", "confirmed"];

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/sales-orders", get(list_orders).post(create_order))
        .route("/v1/sales-orders/calculate", post(calculate_order))
        .route("/v1/sales-orders/trash", get(trash_orders))
        .route(
            "/v1/sales-orders/{id}",
            get(get_order).put(update_order).delete(delete_order),
        )
        .route("/v1/sales-orders/{id}/quote", post(quote_order))
        .route("/v1/sales-orders/{id}/confirm", post(confirm_order))
        .route("/v1/sales-orders/{id}/complete", post(complete_order))
        .route("/v1/sales-orders/{id}/cancel", post(cancel_order))
        .route("/v1/sales-orders/{id}/review", post(review_order))
        .route("/v1/sales-orders/{id}/duplicate", post(duplicate_order))
        .route("/v1/sales-orders/{id}/print", get(print_order))
        .route("/v1/sales-orders/{id}/revisions", get(revisions_order))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn fmt_dec4(v: Decimal) -> String {
    format!("{:.4}", v.round_dp(4))
}

fn scale4(v: Decimal) -> Decimal {
    v.round_dp(4)
}

fn percent_of(value: Decimal, percent: Decimal) -> Decimal {
    scale2(value * percent / Decimal::from(100))
}

fn invalid_status(status: &str, action: &str) -> AppError {
    AppError::conflict(
        "invalid_status",
        format!("Não é possível {action} com status '{status}'."),
    )
}

fn require_editable(status: &str) -> AppResult<()> {
    if !EDITABLE.contains(&status) {
        return Err(AppError::conflict(
            "invalid_status",
            format!(
                "Só é possível alterar ou excluir registros em 'draft', 'quote' ou 'confirmed' (atual: '{status}')."
            ),
        ));
    }
    Ok(())
}

fn check_quote_expired(status: &str, valid_until: Option<NaiveDate>) -> AppResult<()> {
    if status == "quote" {
        if let Some(v) = valid_until {
            if v < today_brt() {
                return Err(AppError::conflict(
                    "quote_expired",
                    format!("O orçamento venceu em {}.", v.format("%Y-%m-%d")),
                ));
            }
        }
    }
    Ok(())
}

fn is_valid_customer_doc(s: &str) -> bool {
    (s.len() == 11 || s.len() == 14) && s.bytes().all(|b| b.is_ascii_digit())
}

// ============================================================================
// MODELS & VIEWS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct SalesOrderRow {
    id: Uuid,
    number: i64,
    code: String,
    channel: String,
    status: String,
    customer_id: Option<Uuid>,
    customer_name: Option<String>,
    customer_document: Option<String>,
    store_id: Uuid,
    warehouse_id: Uuid,
    seller_id: Option<Uuid>,
    cash_session_id: Option<Uuid>,
    service_order_id: Option<Uuid>,
    issue_date: NaiveDate,
    valid_until: Option<NaiveDate>,
    delivery_date: Option<NaiveDate>,
    payment_term_id: Option<Uuid>,
    subtotal: Decimal,
    discount_percent: Decimal,
    general_discount_amount: Decimal,
    discount_amount: Decimal,
    freight_amount: Decimal,
    other_amount: Decimal,
    total: Decimal,
    total_cost: Decimal,
    paid_amount: Decimal,
    change_amount: Decimal,
    shipping_address: Option<Value>,
    notes: Option<String>,
    internal_notes: Option<String>,
    approved_discount_by: Option<Uuid>,
    confirmed_at: Option<DateTime<Utc>>,
    completed_at: Option<DateTime<Utc>>,
    cancelled_at: Option<DateTime<Utc>>,
    cancel_reason: Option<String>,
    offline_at: Option<DateTime<Utc>>,
    stock_review: bool,
    late_entry: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
struct SalesOrderItemRow {
    id: Uuid,
    sales_order_id: Uuid,
    line: i16,
    product_id: Uuid,
    description: String,
    unit_code: Option<String>,
    quantity: Decimal,
    unit_price: Decimal,
    discount_percent: Decimal,
    discount_amount: Decimal,
    apportioned_discount: Decimal,
    total: Decimal,
    unit_cost: Decimal,
    commission_percent: Decimal,
    notes: Option<String>,
}

#[derive(Debug, Clone, FromRow)]
struct SalesOrderPaymentRow {
    id: Uuid,
    sales_order_id: Uuid,
    payment_method_id: Uuid,
    amount: Decimal,
    installments: i16,
    received_amount: Option<Decimal>,
    authorization_code: Option<String>,
    card_brand: Option<String>,
    pix_txid: Option<String>,
    first_due_date: Option<NaiveDate>,
    notes: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderItemView {
    pub id: Option<Uuid>,
    pub line: i16,
    pub product_id: Uuid,
    pub description: String,
    pub unit_code: Option<String>,
    pub quantity: String,
    pub unit_price: String,
    pub discount_percent: String,
    pub discount_amount: String,
    pub apportioned_discount: String,
    pub total: String,
    pub unit_cost: Option<String>,
    pub commission_percent: String,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderPaymentView {
    pub id: Option<Uuid>,
    pub payment_method_id: Uuid,
    pub amount: String,
    pub installments: i16,
    pub received_amount: Option<String>,
    pub authorization_code: Option<String>,
    pub card_brand: Option<String>,
    pub pix_txid: Option<String>,
    pub first_due_date: Option<NaiveDate>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderView {
    pub id: Option<Uuid>,
    pub number: Option<i64>,
    pub code: Option<String>,
    pub channel: String,
    pub status: String,
    pub customer_id: Option<Uuid>,
    pub customer_name: Option<String>,
    pub customer_document: Option<String>,
    pub store_id: Uuid,
    pub warehouse_id: Option<Uuid>,
    pub seller_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub service_order_id: Option<Uuid>,
    pub issue_date: NaiveDate,
    pub valid_until: Option<NaiveDate>,
    pub delivery_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    pub subtotal: String,
    pub discount_percent: String,
    pub general_discount_amount: String,
    pub discount_amount: String,
    pub freight_amount: String,
    pub other_amount: String,
    pub total: String,
    pub total_cost: Option<String>,
    pub paid_amount: String,
    pub change_amount: String,
    pub shipping_address: Option<Value>,
    pub notes: Option<String>,
    pub internal_notes: Option<String>,
    pub approved_discount_by: Option<Uuid>,
    pub confirmed_at: Option<DateTime<Utc>>,
    pub completed_at: Option<DateTime<Utc>>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub offline_at: Option<DateTime<Utc>>,
    pub stock_review: bool,
    pub late_entry: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
    pub items: Vec<SalesOrderItemView>,
    pub payments: Vec<SalesOrderPaymentView>,
}

impl SalesOrderView {
    fn from_rows(
        o: SalesOrderRow,
        items: &[SalesOrderItemRow],
        payments: &[SalesOrderPaymentRow],
        can_view_cost: bool,
    ) -> Self {
        Self {
            id: Some(o.id),
            number: Some(o.number),
            code: Some(o.code),
            channel: o.channel,
            status: o.status,
            customer_id: o.customer_id,
            customer_name: o.customer_name,
            customer_document: o.customer_document,
            store_id: o.store_id,
            warehouse_id: Some(o.warehouse_id),
            seller_id: o.seller_id,
            cash_session_id: o.cash_session_id,
            service_order_id: o.service_order_id,
            issue_date: o.issue_date,
            valid_until: o.valid_until,
            delivery_date: o.delivery_date,
            payment_term_id: o.payment_term_id,
            subtotal: fmt_dec2(o.subtotal),
            discount_percent: fmt_dec4(o.discount_percent),
            general_discount_amount: fmt_dec2(o.general_discount_amount),
            discount_amount: fmt_dec2(o.discount_amount),
            freight_amount: fmt_dec2(o.freight_amount),
            other_amount: fmt_dec2(o.other_amount),
            total: fmt_dec2(o.total),
            total_cost: if can_view_cost {
                Some(fmt_dec2(o.total_cost))
            } else {
                None
            },
            paid_amount: fmt_dec2(o.paid_amount),
            change_amount: fmt_dec2(o.change_amount),
            shipping_address: o.shipping_address,
            notes: o.notes,
            internal_notes: o.internal_notes,
            approved_discount_by: o.approved_discount_by,
            confirmed_at: o.confirmed_at,
            completed_at: o.completed_at,
            cancelled_at: o.cancelled_at,
            cancel_reason: o.cancel_reason,
            offline_at: o.offline_at,
            stock_review: o.stock_review,
            late_entry: o.late_entry,
            created_at: o.created_at,
            updated_at: o.updated_at,
            items: items
                .iter()
                .map(|r| SalesOrderItemView {
                    id: Some(r.id),
                    line: r.line,
                    product_id: r.product_id,
                    description: r.description.clone(),
                    unit_code: r.unit_code.clone(),
                    quantity: fmt_dec4(r.quantity),
                    unit_price: fmt_dec2(r.unit_price),
                    discount_percent: fmt_dec4(r.discount_percent),
                    discount_amount: fmt_dec2(r.discount_amount),
                    apportioned_discount: fmt_dec2(r.apportioned_discount),
                    total: fmt_dec2(r.total),
                    unit_cost: if can_view_cost {
                        Some(fmt_dec4(r.unit_cost))
                    } else {
                        None
                    },
                    commission_percent: fmt_dec4(r.commission_percent),
                    notes: r.notes.clone(),
                })
                .collect(),
            payments: payments
                .iter()
                .map(|p| SalesOrderPaymentView {
                    id: Some(p.id),
                    payment_method_id: p.payment_method_id,
                    amount: fmt_dec2(p.amount),
                    installments: p.installments,
                    received_amount: fmt_dec2_opt(p.received_amount),
                    authorization_code: p.authorization_code.clone(),
                    card_brand: p.card_brand.clone(),
                    pix_txid: p.pix_txid.clone(),
                    first_due_date: p.first_due_date,
                    notes: p.notes.clone(),
                })
                .collect(),
        }
    }
}

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderItemInput {
    pub product_id: Option<Uuid>,
    pub description: Option<String>,
    pub quantity: Option<Decimal>,
    pub unit_price: Option<Decimal>,
    pub discount_percent: Option<Decimal>,
    pub discount_amount: Option<Decimal>,
    pub commission_percent: Option<Decimal>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderPaymentInput {
    pub payment_method_id: Option<Uuid>,
    pub amount: Option<Decimal>,
    pub installments: Option<i16>,
    pub received_amount: Option<Decimal>,
    pub authorization_code: Option<String>,
    pub card_brand: Option<String>,
    pub pix_txid: Option<String>,
    pub first_due_date: Option<NaiveDate>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderInput {
    pub id: Option<Uuid>,
    pub channel: Option<String>,
    pub status: Option<String>,
    pub customer_id: Option<Uuid>,
    pub customer_name: Option<String>,
    pub customer_document: Option<String>,
    pub store_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub seller_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    pub valid_until: Option<NaiveDate>,
    pub delivery_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    pub discount_percent: Option<Decimal>,
    pub general_discount_amount: Option<Decimal>,
    pub freight_amount: Option<Decimal>,
    pub other_amount: Option<Decimal>,
    pub shipping_address: Option<Value>,
    pub notes: Option<String>,
    pub internal_notes: Option<String>,
    pub offline_at: Option<DateTime<Utc>>,
    pub complete: Option<bool>,
    pub approval_token: Option<String>,
    pub items: Option<Vec<SalesOrderItemInput>>,
    pub payments: Option<Vec<SalesOrderPaymentInput>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderQuery {
    pub q: Option<String>,
    pub status: Option<String>,
    pub channel: Option<String>,
    pub customer_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub seller_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    pub stock_review: Option<bool>,
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompleteOrderInput {
    pub payments: Option<Vec<SalesOrderPaymentInput>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CancelSalesOrderInput {
    pub reason: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderPrintPaymentView {
    pub method: Option<String>,
    pub amount: String,
    pub installments: i16,
    pub received_amount: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SalesOrderPrintView {
    pub company: Option<PrintPartyView>,
    pub store: Option<PrintPartyView>,
    pub customer: PrintPartyView,
    pub order: SalesOrderView,
    pub payments: Vec<SalesOrderPrintPaymentView>,
    pub total_in_words: String,
    pub contract: FilledContractView,
}

const ORDER_COLS: &str = "id, number, code, channel, status, customer_id, customer_name, \
    customer_document, store_id, warehouse_id, seller_id, cash_session_id, service_order_id, \
    issue_date, valid_until, delivery_date, payment_term_id, subtotal, discount_percent, \
    general_discount_amount, discount_amount, freight_amount, other_amount, total, total_cost, \
    paid_amount, change_amount, shipping_address, notes, internal_notes, approved_discount_by, \
    confirmed_at, completed_at, cancelled_at, cancel_reason, offline_at, stock_review, late_entry, \
    created_at, updated_at";

async fn load_order(
    conn: &mut PgConnection,
    tenant: &str,
    id: Uuid,
    for_update: bool,
) -> AppResult<Option<(SalesOrderRow, Vec<SalesOrderItemRow>, Vec<SalesOrderPaymentRow>)>> {
    let suffix = if for_update { " FOR UPDATE" } else { "" };
    let sql = format!(
        "SELECT {ORDER_COLS} FROM public.sales_order WHERE tenant_id = $1 AND id = $2{suffix}"
    );
    let Some(order) = sqlx::query_as::<_, SalesOrderRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };
    let items: Vec<SalesOrderItemRow> = sqlx::query_as(
        r#"
        SELECT id, sales_order_id, line, product_id, description, unit_code, quantity, unit_price,
               discount_percent, discount_amount, apportioned_discount, total, unit_cost,
               commission_percent, notes
        FROM public.sales_order_item
        WHERE tenant_id = $1 AND sales_order_id = $2
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *conn)
    .await?;

    let payments: Vec<SalesOrderPaymentRow> = sqlx::query_as(
        r#"
        SELECT id, sales_order_id, payment_method_id, amount, installments, received_amount,
               authorization_code, card_brand, pix_txid, first_due_date, notes
        FROM public.sales_order_payment
        WHERE tenant_id = $1 AND sales_order_id = $2
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *conn)
    .await?;

    Ok(Some((order, items, payments)))
}

fn check_visible(caller: &Caller, order: &SalesOrderRow) -> AppResult<()> {
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    if !caller.can(VIEW_ALL) && order.seller_id != Some(caller.user_id) {
        return Err(AppError::not_found());
    }
    Ok(())
}

fn stock_lines_of(items: &[SalesOrderItemRow]) -> Vec<StockLine> {
    items
        .iter()
        .map(|i| StockLine::simple(i.product_id, i.quantity))
        .collect()
}

fn payment_specs_of(payments: &[SalesOrderPaymentRow]) -> Vec<PaymentSpec> {
    payments
        .iter()
        .map(|p| PaymentSpec {
            payment_method_id: p.payment_method_id,
            amount: p.amount,
            installments: p.installments,
            received_amount: p.received_amount,
            first_due_date: p.first_due_date,
        })
        .collect()
}

fn validate_payments_input(
    list: &[SalesOrderPaymentInput],
    errs: &mut ValidationErrors,
) -> Vec<SalesOrderPaymentRow> {
    if list.len() > 20 {
        errs.add("payments", "tamanho deve ser no máximo 20");
    }
    let mut rows = Vec::with_capacity(list.len());
    for (i, p) in list.iter().enumerate() {
        let prefix = format!("payments[{i}].");
        if p.payment_method_id.is_none() {
            errs.add(format!("{prefix}paymentMethodId"), "não deve ser nulo");
        }
        match p.amount {
            None => errs.add(format!("{prefix}amount"), "não deve ser nulo"),
            Some(a) if a <= Decimal::ZERO => {
                errs.add(format!("{prefix}amount"), "deve ser maior que zero")
            }
            _ => {}
        }
        let inst = p.installments.unwrap_or(1);
        if !(1..=48).contains(&inst) {
            errs.add(format!("{prefix}installments"), "deve estar entre 1 e 48");
        }
        if let Some(r) = p.received_amount {
            if r < Decimal::ZERO {
                errs.add(
                    format!("{prefix}receivedAmount"),
                    "deve ser maior ou igual a zero",
                );
            }
        }
        if let Some(ref v) = p.authorization_code {
            if v.trim().chars().count() > 60 {
                errs.add(
                    format!("{prefix}authorizationCode"),
                    "tamanho deve ser no máximo 60",
                );
            }
        }
        if let Some(ref v) = p.card_brand {
            if v.trim().chars().count() > 30 {
                errs.add(format!("{prefix}cardBrand"), "tamanho deve ser no máximo 30");
            }
        }
        if let Some(ref v) = p.pix_txid {
            if v.trim().chars().count() > 100 {
                errs.add(format!("{prefix}pixTxid"), "tamanho deve ser no máximo 100");
            }
        }
        if let Some(ref v) = p.notes {
            if v.trim().chars().count() > 1000 {
                errs.add(format!("{prefix}notes"), "tamanho deve ser no máximo 1000");
            }
        }
        if let (Some(pm), Some(amt)) = (p.payment_method_id, p.amount) {
            rows.push(SalesOrderPaymentRow {
                id: new_id(),
                sales_order_id: Uuid::nil(),
                payment_method_id: pm,
                amount: scale2(amt),
                installments: inst,
                received_amount: p.received_amount.map(scale2),
                authorization_code: trim_opt(p.authorization_code.as_deref()),
                card_brand: trim_opt(p.card_brand.as_deref()),
                pix_txid: trim_opt(p.pix_txid.as_deref()),
                first_due_date: p.first_due_date,
                notes: trim_opt(p.notes.as_deref()),
            });
        }
    }
    rows
}

#[derive(FromRow)]
struct SoldProductRow {
    id: Uuid,
    sku: String,
    name: String,
    active: bool,
    allow_fraction: bool,
    unit_code: Option<String>,
    sale_price: Decimal,
    promo_price: Option<Decimal>,
    promo_starts_at: Option<DateTime<Utc>>,
    promo_ends_at: Option<DateTime<Utc>>,
}

struct SoldProduct {
    row: SoldProductRow,
    lowest_since: Option<Decimal>,
}

impl SoldProduct {
    fn current_price(&self, now: DateTime<Utc>) -> Decimal {
        if let Some(promo) = self.row.promo_price {
            let started = self.row.promo_starts_at.is_none_or(|s| s <= now);
            let not_ended = self.row.promo_ends_at.is_none_or(|e| e > now);
            if started && not_ended {
                return promo;
            }
        }
        self.row.sale_price
    }
}

struct ComputedTotals {
    items: Vec<SalesOrderItemRow>,
    subtotal: Decimal,
    discount_percent: Decimal,
    general_discount_amount: Decimal,
    discount_amount: Decimal,
    total: Decimal,
    markdown: Decimal,
}

async fn compute_totals(
    conn: &mut PgConnection,
    tenant: &str,
    now: DateTime<Utc>,
    offline_at: Option<DateTime<Utc>>,
    items_input: &[SalesOrderItemInput],
    order_discount_percent: Decimal,
    order_general_discount: Decimal,
    freight: Decimal,
    other: Decimal,
    previous_prices: Option<&HashMap<Uuid, Decimal>>,
) -> AppResult<ComputedTotals> {
    let product_ids: Vec<Uuid> = items_input.iter().filter_map(|i| i.product_id).collect();
    let mut by_id: HashMap<Uuid, SoldProduct> = HashMap::new();
    if !product_ids.is_empty() {
        let rows: Vec<SoldProductRow> = sqlx::query_as(
            r#"
            SELECT p.id, p.sku, p.name, p.active, p.allow_fraction, u.code AS unit_code,
                   p.sale_price, p.promo_price, p.promo_starts_at, p.promo_ends_at
            FROM public.product p
            LEFT JOIN public.unit u ON u.tenant_id = p.tenant_id AND u.id = p.unit_id
            WHERE p.tenant_id = $1 AND p.id = ANY($2)
            "#,
        )
        .bind(tenant)
        .bind(&product_ids)
        .fetch_all(&mut *conn)
        .await?;
        for r in rows {
            by_id.insert(
                r.id,
                SoldProduct {
                    row: r,
                    lowest_since: None,
                },
            );
        }

        if let Some(at) = offline_at {
            let lowest_rows: Vec<(Uuid, Option<Decimal>)> = sqlx::query_as(
                r#"
                SELECT r.entity_id,
                       MIN(LEAST((r.data->>'salePrice')::numeric,
                           COALESCE((r.data->>'promoPrice')::numeric, (r.data->>'salePrice')::numeric)))
                FROM public.audit_record r
                JOIN public.audit_revision v ON v.tenant_id = r.tenant_id AND v.id = r.revision_id
                WHERE r.tenant_id = $1 AND r.entity_type = 'Product' AND r.entity_id = ANY($2)
                  AND r.rev_type <> 2
                  AND (v."timestamp" >= $3 OR r.revision_id = (
                      SELECT MAX(r2.revision_id) FROM public.audit_record r2
                      JOIN public.audit_revision v2 ON v2.tenant_id = r2.tenant_id AND v2.id = r2.revision_id
                      WHERE r2.tenant_id = $1 AND r2.entity_type = 'Product'
                        AND r2.entity_id = r.entity_id AND v2."timestamp" < $3
                  ))
                GROUP BY r.entity_id
                "#,
            )
            .bind(tenant)
            .bind(&product_ids)
            .bind(at.timestamp_millis())
            .fetch_all(&mut *conn)
            .await?;
            for (pid, lowest) in lowest_rows {
                if let Some(p) = by_id.get_mut(&pid) {
                    p.lowest_since = lowest;
                }
            }
        }
    }

    let mut subtotal = Decimal::ZERO;
    let mut items_discount = Decimal::ZERO;
    let mut items_total = Decimal::ZERO;
    let mut markdown = Decimal::ZERO;
    let mut out_items = Vec::with_capacity(items_input.len());

    for (i, item) in items_input.iter().enumerate() {
        let field = format!("items[{i}]");
        let Some(pid) = item.product_id else {
            return Err(AppError::invalid(
                format!("{field}.productId"),
                "Produto não encontrado.",
            ));
        };
        let Some(p) = by_id.get(&pid) else {
            return Err(AppError::invalid(
                format!("{field}.productId"),
                "Produto não encontrado.",
            ));
        };
        if !p.row.active {
            return Err(AppError::invalid(
                format!("{field}.productId"),
                format!("{} está inativo.", p.row.sku),
            ));
        }
        let qty = scale4(item.quantity.unwrap_or(Decimal::ZERO));
        if !p.row.allow_fraction && qty != qty.trunc() {
            return Err(AppError::invalid(
                format!("{field}.quantity"),
                format!("{} não é vendido fracionado.", p.row.sku),
            ));
        }
        let desc = trim_opt(item.description.as_deref()).unwrap_or_else(|| p.row.name.clone());
        let unit_price = scale2(item.unit_price.unwrap_or_else(|| p.current_price(now)));
        let gross = scale2(qty * unit_price);

        let mut reference = p.current_price(now);
        if let Some(low) = p.lowest_since {
            if low < reference {
                reference = low;
            }
        }
        if let Some(prev) = previous_prices.and_then(|m| m.get(&pid)) {
            if *prev < reference {
                reference = *prev;
            }
        }
        if unit_price < reference {
            markdown += scale2(qty * (reference - unit_price));
        }

        let item_disc_pct = item.discount_percent.unwrap_or(Decimal::ZERO);
        let (final_pct, disc_amt) = if item_disc_pct > Decimal::ZERO {
            (scale4(item_disc_pct), percent_of(gross, item_disc_pct))
        } else {
            (
                Decimal::ZERO,
                scale2(item.discount_amount.unwrap_or(Decimal::ZERO)),
            )
        };
        if disc_amt > gross {
            return Err(AppError::invalid(
                format!("{field}.discountAmount"),
                "O desconto não pode ser maior que o valor do item.",
            ));
        }
        let item_total = scale2(gross - disc_amt);
        subtotal += gross;
        items_discount += disc_amt;
        items_total += item_total;

        out_items.push(SalesOrderItemRow {
            id: new_id(),
            sales_order_id: Uuid::nil(),
            line: (i + 1) as i16,
            product_id: pid,
            description: desc,
            unit_code: p.row.unit_code.clone(),
            quantity: qty,
            unit_price,
            discount_percent: final_pct,
            discount_amount: disc_amt,
            apportioned_discount: Decimal::ZERO,
            total: item_total,
            unit_cost: Decimal::ZERO,
            commission_percent: scale4(item.commission_percent.unwrap_or(Decimal::ZERO)),
            notes: trim_opt(item.notes.as_deref()),
        });
    }

    let (general_pct, general_disc) = if order_discount_percent > Decimal::ZERO {
        (
            scale4(order_discount_percent),
            percent_of(items_total, order_discount_percent),
        )
    } else {
        (Decimal::ZERO, scale2(order_general_discount))
    };
    if general_disc > items_total {
        return Err(AppError::invalid(
            "generalDiscountAmount",
            "O desconto não pode ser maior que os itens.",
        ));
    }

    let count = out_items.len();
    let mut given = Decimal::ZERO;
    for (i, row) in out_items.iter_mut().enumerate() {
        let share = if i + 1 == count {
            scale2(general_disc - given)
        } else if items_total.is_zero() {
            Decimal::ZERO
        } else {
            scale2(general_disc * row.total / items_total)
        };
        given += share;
        row.apportioned_discount = share;
    }

    let discount_amount = scale2(items_discount + general_disc);
    let subtotal = scale2(subtotal);
    let total = scale2(subtotal - discount_amount + freight + other);

    Ok(ComputedTotals {
        items: out_items,
        subtotal,
        discount_percent: general_pct,
        general_discount_amount: general_disc,
        discount_amount,
        total,
        markdown,
    })
}

fn approve_discount(
    jwt: &JwtService,
    caller: &Caller,
    tenant: &str,
    subtotal: Decimal,
    discount_amount: Decimal,
    markdown: Decimal,
    limit: Decimal,
    approval_token: Option<&str>,
) -> AppResult<Option<Uuid>> {
    let base = subtotal + markdown;
    let percent = if base.is_zero() {
        Decimal::ZERO
    } else {
        ((discount_amount + markdown) * Decimal::from(100) / base)
            .round_dp_with_strategy(4, RoundingStrategy::MidpointNearestEven)
    };
    if percent <= limit {
        return Ok(None);
    }
    if caller.can("sales.discount_override") {
        return Ok(Some(caller.user_id));
    }
    if let Some(tok) = approval_token.filter(|s| !s.is_empty()) {
        match jwt.validate_approval(tok) {
            Ok(claims) if claims.tenant == tenant && claims.seller == caller.user_id => {
                return Ok(Some(claims.manager));
            }
            Ok(_) => {}
            Err(code) => {
                let suffix = code.strip_prefix("token_").unwrap_or(code);
                return Err(AppError::forbidden(
                    format!("approval_{suffix}"),
                    "A aprovação do gerente expirou ou é inválida. Peça de novo.",
                ));
            }
        }
    }
    Err(AppError::forbidden(
        "discount_requires_approval",
        format!(
            "Desconto acima de {}% exige aprovação.",
            limit.normalize()
        ),
    ))
}

fn validate_basic_order_input(
    input: &SalesOrderInput,
) -> AppResult<(String, Vec<SalesOrderPaymentRow>)> {
    let mut errs = ValidationErrors::new();
    let channel = trim_opt(input.channel.as_deref()).unwrap_or_else(|| "counter".to_string());
    if !CHANNELS.contains(&channel.as_str()) {
        errs.add("channel", "valor inválido");
    }
    if let Some(ref st) = trim_opt(input.status.as_deref()) {
        if !matches!(
            st.as_str(),
            "draft" | "quote" | "confirmed" | "completed" | "cancelled" | "expired"
        ) {
            errs.add("status", "valor inválido");
        }
    }
    if let Some(ref name) = input.customer_name {
        if name.trim().chars().count() > 255 {
            errs.add("customerName", "tamanho deve ser no máximo 255");
        }
    }
    if let Some(ref doc) = trim_opt(input.customer_document.as_deref()) {
        if !is_valid_customer_doc(doc) {
            errs.add(
                "customerDocument",
                "Informe o CPF ou o CNPJ com 11 ou 14 dígitos.",
            );
        }
    }
    if input.store_id.is_none() {
        errs.add("storeId", "não deve ser nulo");
    }
    if let Some(p) = input.discount_percent {
        if p < Decimal::ZERO || p > Decimal::from(100) {
            errs.add("discountPercent", "deve estar entre 0 e 100");
        }
    }
    if let Some(g) = input.general_discount_amount {
        if g < Decimal::ZERO {
            errs.add(
                "generalDiscountAmount",
                "deve ser maior ou igual a zero",
            );
        }
    }
    if let Some(f) = input.freight_amount {
        if f < Decimal::ZERO {
            errs.add("freightAmount", "deve ser maior ou igual a zero");
        }
    }
    if let Some(o) = input.other_amount {
        if o < Decimal::ZERO {
            errs.add("otherAmount", "deve ser maior ou igual a zero");
        }
    }
    if let Some(ref n) = input.notes {
        if n.trim().chars().count() > 5000 {
            errs.add("notes", "tamanho deve ser no máximo 5000");
        }
    }
    if let Some(ref n) = input.internal_notes {
        if n.trim().chars().count() > 5000 {
            errs.add("internalNotes", "tamanho deve ser no máximo 5000");
        }
    }
    match input.items.as_ref() {
        None => errs.add("items", "não deve estar vazio"),
        Some(list) if list.is_empty() => errs.add("items", "não deve estar vazio"),
        Some(list) if list.len() > 500 => errs.add("items", "tamanho deve ser no máximo 500"),
        Some(list) => {
            for (i, item) in list.iter().enumerate() {
                if item.product_id.is_none() {
                    errs.add(format!("items[{i}].productId"), "não deve ser nulo");
                }
                match item.quantity {
                    None => errs.add(format!("items[{i}].quantity"), "não deve ser nulo"),
                    Some(q) if q <= Decimal::ZERO => {
                        errs.add(format!("items[{i}].quantity"), "deve ser maior que zero")
                    }
                    _ => {}
                }
                if let Some(p) = item.unit_price {
                    if p < Decimal::ZERO {
                        errs.add(
                            format!("items[{i}].unitPrice"),
                            "deve ser maior ou igual a zero",
                        );
                    }
                }
                if let Some(p) = item.discount_percent {
                    if p < Decimal::ZERO || p > Decimal::from(100) {
                        errs.add(
                            format!("items[{i}].discountPercent"),
                            "deve estar entre 0 e 100",
                        );
                    }
                }
                if let Some(d) = item.discount_amount {
                    if d < Decimal::ZERO {
                        errs.add(
                            format!("items[{i}].discountAmount"),
                            "deve ser maior ou igual a zero",
                        );
                    }
                }
                if let Some(c) = item.commission_percent {
                    if c < Decimal::ZERO || c > Decimal::from(100) {
                        errs.add(
                            format!("items[{i}].commissionPercent"),
                            "deve estar entre 0 e 100",
                        );
                    }
                }
            }
        }
    }
    let payments = match input.payments.as_ref() {
        Some(list) => validate_payments_input(list, &mut errs),
        None => Vec::new(),
    };
    errs.check()?;
    Ok((channel, payments))
}

async fn complete_order_tx(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order: &mut SalesOrderRow,
    items: &mut [SalesOrderItemRow],
    payments: &[SalesOrderPaymentRow],
    was_confirmed: bool,
) -> AppResult<()> {
    check_quote_expired(&order.status, order.valid_until)?;
    let charge = Charge {
        source_type: "sales_order".to_string(),
        source_id: order.id,
        label: format!("Venda {}", order.code),
        customer_id: order.customer_id,
        store_id: order.store_id,
        issue_date: order.issue_date,
        payment_term_id: order.payment_term_id,
        total: order.total,
        category_code: SALES_CATEGORY.to_string(),
        offline_at: order.offline_at,
    };
    let specs = payment_specs_of(payments);
    let checked = check_payments(tx, tenant, actor, &charge, &specs).await?;

    order.change_amount = checked.change;
    order.cash_session_id = checked.session.as_ref().map(|s| s.id);

    let lines = stock_lines_of(items);
    if was_confirmed {
        release_lines(tx, tenant, now, order.warehouse_id, &lines).await?;
    }

    let offline = order.offline_at.is_some();
    let moved = move_lines(
        tx,
        tenant,
        Some(actor),
        now,
        order.warehouse_id,
        DIR_OUT,
        &StockSource::of("sale", "sales_order", order.id),
        &lines,
        offline,
    )
    .await?;

    if offline {
        let pids: Vec<Uuid> = items.iter().map(|i| i.product_id).collect();
        let short: bool = sqlx::query_scalar(
            r#"
            SELECT EXISTS (
                SELECT 1 FROM public.stock_balance
                WHERE tenant_id = $1 AND warehouse_id = $2 AND product_id = ANY($3)
                  AND quantity - reserved_quantity < 0
            )
            "#,
        )
        .bind(tenant)
        .bind(order.warehouse_id)
        .bind(&pids)
        .fetch_one(&mut **tx)
        .await?;
        order.stock_review = short;
    }

    let mut total_cost = Decimal::ZERO;
    for (row, m) in items.iter_mut().zip(moved.into_iter()) {
        let unit_cost = match m {
            Some(ml) => ml.unit_cost,
            None => {
                let avg: Option<Decimal> = sqlx::query_scalar(
                    "SELECT average_cost FROM public.product WHERE tenant_id = $1 AND id = $2",
                )
                .bind(tenant)
                .bind(row.product_id)
                .fetch_optional(&mut **tx)
                .await?;
                avg.unwrap_or(Decimal::ZERO)
            }
        };
        row.unit_cost = scale4(unit_cost);
        total_cost += row.quantity * unit_cost;
    }
    order.total_cost = scale2(total_cost);

    collect_payments(tx, rev_id, tenant, actor, now, &charge, &specs, &checked).await?;

    let late = checked.session.as_ref().is_some_and(|s| s.closed);
    order.late_entry = late;
    if late {
        if let Some(ref s) = checked.session {
            apply_late_cash(tx, rev_id, tenant, actor, now, s.id).await?;
        }
    }

    order.paid_amount = scale2(order.total);
    order.status = "completed".to_string();
    order.completed_at = Some(now);
    Ok(())
}

async fn insert_items_and_payments(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    items: &mut [SalesOrderItemRow],
    payments: &mut [SalesOrderPaymentRow],
) -> AppResult<()> {
    for row in items.iter_mut() {
        row.sales_order_id = order_id;
        sqlx::query(
            r#"
            INSERT INTO public.sales_order_item (
                tenant_id, id, sales_order_id, line, product_id, description, unit_code,
                quantity, unit_price, discount_percent, discount_amount, apportioned_discount,
                total, unit_cost, commission_percent, notes, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6, $7,
                $8, $9, $10, $11, $12,
                $13, $14, $15, $16, $17, $18, $17, $18
            )
            "#,
        )
        .bind(tenant)
        .bind(row.id)
        .bind(order_id)
        .bind(row.line)
        .bind(row.product_id)
        .bind(&row.description)
        .bind(&row.unit_code)
        .bind(row.quantity)
        .bind(row.unit_price)
        .bind(row.discount_percent)
        .bind(row.discount_amount)
        .bind(row.apportioned_discount)
        .bind(row.total)
        .bind(row.unit_cost)
        .bind(row.commission_percent)
        .bind(&row.notes)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }
    for p in payments.iter_mut() {
        p.sales_order_id = order_id;
        sqlx::query(
            r#"
            INSERT INTO public.sales_order_payment (
                tenant_id, id, sales_order_id, payment_method_id, amount, installments,
                received_amount, authorization_code, card_brand, pix_txid, first_due_date, notes,
                created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6,
                $7, $8, $9, $10, $11, $12,
                $13, $14, $13, $14
            )
            "#,
        )
        .bind(tenant)
        .bind(p.id)
        .bind(order_id)
        .bind(p.payment_method_id)
        .bind(p.amount)
        .bind(p.installments)
        .bind(p.received_amount)
        .bind(&p.authorization_code)
        .bind(&p.card_brand)
        .bind(&p.pix_txid)
        .bind(p.first_due_date)
        .bind(&p.notes)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

// ============================================================================
// HANDLERS
// ============================================================================

#[utoipa::path(
    get,
    path = "/v1/sales-orders",
    tag = "SalesOrder",
    params(SalesOrderQuery),
    responses((status = 200, body = [SalesOrderView])),
    security(("Bearer" = []))
)]
pub async fn list_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<SalesOrderQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("sales.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;
    let scope = caller.store_scope();
    let view_all = caller.can(VIEW_ALL);
    let view_cost = caller.can(VIEW_COST);

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(scope) = scope {
            if !scope.is_empty() {
                qb.push(" AND store_id = ANY(")
                    .push_bind(scope.to_vec())
                    .push(")");
            }
        }
        if !view_all {
            qb.push(" AND seller_id = ").push_bind(caller.user_id);
        } else if let Some(sid) = q.seller_id {
            qb.push(" AND seller_id = ").push_bind(sid);
        }
        if let Some(ref st) = trim_opt(q.status.as_deref()) {
            qb.push(" AND status = ").push_bind(st.clone());
        }
        if let Some(ref ch) = trim_opt(q.channel.as_deref()) {
            qb.push(" AND channel = ").push_bind(ch.clone());
        }
        if let Some(cid) = q.customer_id {
            qb.push(" AND customer_id = ").push_bind(cid);
        }
        if let Some(st) = q.store_id {
            qb.push(" AND store_id = ").push_bind(st);
        }
        if let Some(wh) = q.warehouse_id {
            qb.push(" AND warehouse_id = ").push_bind(wh);
        }
        if let Some(cs) = q.cash_session_id {
            qb.push(" AND cash_session_id = ").push_bind(cs);
        }
        if let Some(sr) = q.stock_review {
            qb.push(" AND stock_review = ").push_bind(sr);
        }
        if let Some(from) = q.date_from {
            qb.push(" AND issue_date >= ").push_bind(from);
        }
        if let Some(to) = q.date_to {
            qb.push(" AND issue_date <= ").push_bind(to);
        }
        if let Some(ref text) = trim_opt(q.q.as_deref()) {
            let pat = search_pattern(text);
            qb.push(" AND (unaccent(code) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(customer_name,'')) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(customer_document,'')) ILIKE unaccent(")
                .push_bind(pat)
                .push(") ESCAPE '\\')");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.sales_order WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {ORDER_COLS} FROM public.sales_order WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let orders: Vec<SalesOrderRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let ids: Vec<Uuid> = orders.iter().map(|o| o.id).collect();
    let mut items_map: HashMap<Uuid, Vec<SalesOrderItemRow>> = HashMap::new();
    let mut payments_map: HashMap<Uuid, Vec<SalesOrderPaymentRow>> = HashMap::new();
    if !ids.is_empty() {
        let i_rows: Vec<SalesOrderItemRow> = sqlx::query_as(
            r#"
            SELECT id, sales_order_id, line, product_id, description, unit_code, quantity, unit_price,
                   discount_percent, discount_amount, apportioned_discount, total, unit_cost,
                   commission_percent, notes
            FROM public.sales_order_item
            WHERE tenant_id = $1 AND sales_order_id = ANY($2)
            ORDER BY line, id
            "#,
        )
        .bind(tenant)
        .bind(&ids)
        .fetch_all(&state.db)
        .await?;
        for r in i_rows {
            items_map.entry(r.sales_order_id).or_default().push(r);
        }
        let p_rows: Vec<SalesOrderPaymentRow> = sqlx::query_as(
            r#"
            SELECT id, sales_order_id, payment_method_id, amount, installments, received_amount,
                   authorization_code, card_brand, pix_txid, first_due_date, notes
            FROM public.sales_order_payment
            WHERE tenant_id = $1 AND sales_order_id = ANY($2)
            ORDER BY id
            "#,
        )
        .bind(tenant)
        .bind(&ids)
        .fetch_all(&state.db)
        .await?;
        for r in p_rows {
            payments_map.entry(r.sales_order_id).or_default().push(r);
        }
    }

    let items: Vec<SalesOrderView> = orders
        .into_iter()
        .map(|o| {
            let its = items_map.remove(&o.id).unwrap_or_default();
            let pays = payments_map.remove(&o.id).unwrap_or_default();
            SalesOrderView::from_rows(o, &its, &pays, view_cost)
        })
        .collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/sales-orders").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/sales-orders/{id}",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SalesOrderView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.read")?;
    let mut conn = state.db.acquire().await?;
    let Some((order, items, payments)) = load_order(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/calculate",
    tag = "SalesOrder",
    request_body = SalesOrderInput,
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn calculate_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<SalesOrderInput>,
) -> AppResult<Json<SalesOrderView>> {
    let (channel, payments) = validate_basic_order_input(&input)?;
    let tenant = caller.allow("sales.create")?;
    let now = now_utc();
    let freight = scale2(input.freight_amount.unwrap_or(Decimal::ZERO));
    let other = scale2(input.other_amount.unwrap_or(Decimal::ZERO));

    let mut conn = state.db.acquire().await?;
    let computed = compute_totals(
        &mut conn,
        tenant,
        now,
        input.offline_at,
        input.items.as_deref().unwrap_or(&[]),
        input.discount_percent.unwrap_or(Decimal::ZERO),
        input.general_discount_amount.unwrap_or(Decimal::ZERO),
        freight,
        other,
        None,
    )
    .await?;

    let can_view_cost = caller.can(VIEW_COST);
    let view = SalesOrderView {
        id: None,
        number: None,
        code: None,
        channel,
        status: trim_opt(input.status.as_deref()).unwrap_or_else(|| "draft".to_string()),
        customer_id: input.customer_id,
        customer_name: trim_opt(input.customer_name.as_deref()),
        customer_document: trim_opt(input.customer_document.as_deref()),
        store_id: input.store_id.unwrap(),
        warehouse_id: input.warehouse_id,
        seller_id: input.seller_id,
        cash_session_id: None,
        service_order_id: None,
        issue_date: input.issue_date.unwrap_or_else(today_brt),
        valid_until: input.valid_until,
        delivery_date: input.delivery_date,
        payment_term_id: input.payment_term_id,
        subtotal: fmt_dec2(computed.subtotal),
        discount_percent: fmt_dec4(computed.discount_percent),
        general_discount_amount: fmt_dec2(computed.general_discount_amount),
        discount_amount: fmt_dec2(computed.discount_amount),
        freight_amount: fmt_dec2(freight),
        other_amount: fmt_dec2(other),
        total: fmt_dec2(computed.total),
        total_cost: if can_view_cost {
            Some(fmt_dec2(Decimal::ZERO))
        } else {
            None
        },
        paid_amount: fmt_dec2(Decimal::ZERO),
        change_amount: fmt_dec2(Decimal::ZERO),
        shipping_address: input.shipping_address,
        notes: trim_opt(input.notes.as_deref()),
        internal_notes: trim_opt(input.internal_notes.as_deref()),
        approved_discount_by: None,
        confirmed_at: None,
        completed_at: None,
        cancelled_at: None,
        cancel_reason: None,
        offline_at: input.offline_at,
        stock_review: false,
        late_entry: false,
        created_at: None,
        updated_at: None,
        items: computed
            .items
            .iter()
            .map(|r| SalesOrderItemView {
                id: None,
                line: r.line,
                product_id: r.product_id,
                description: r.description.clone(),
                unit_code: r.unit_code.clone(),
                quantity: fmt_dec4(r.quantity),
                unit_price: fmt_dec2(r.unit_price),
                discount_percent: fmt_dec4(r.discount_percent),
                discount_amount: fmt_dec2(r.discount_amount),
                apportioned_discount: fmt_dec2(r.apportioned_discount),
                total: fmt_dec2(r.total),
                unit_cost: if can_view_cost {
                    Some(fmt_dec4(r.unit_cost))
                } else {
                    None
                },
                commission_percent: fmt_dec4(r.commission_percent),
                notes: r.notes.clone(),
            })
            .collect(),
        payments: payments
            .iter()
            .map(|p| SalesOrderPaymentView {
                id: None,
                payment_method_id: p.payment_method_id,
                amount: fmt_dec2(p.amount),
                installments: p.installments,
                received_amount: fmt_dec2_opt(p.received_amount),
                authorization_code: p.authorization_code.clone(),
                card_brand: p.card_brand.clone(),
                pix_txid: p.pix_txid.clone(),
                first_due_date: p.first_due_date,
                notes: p.notes.clone(),
            })
            .collect(),
    };
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders",
    tag = "SalesOrder",
    request_body = SalesOrderInput,
    responses((status = 201, body = SalesOrderView), (status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn create_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<SalesOrderInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("sales.create")?;
    let (channel, mut payments) = validate_basic_order_input(&input)?;
    let now = now_utc();

    // Client UUIDv7 idempotency for offline POS/desktop retries.
    let id = match input.id {
        Some(client_id) => {
            if !is_v7(client_id) {
                return Err(AppError::invalid(
                    "id",
                    "O identificador deve ser um UUID v7.",
                ));
            }
            let mut conn = state.db.acquire().await?;
            if let Some((existing, e_items, e_pays)) =
                load_order(&mut conn, tenant, client_id, false).await?
            {
                let view =
                    SalesOrderView::from_rows(existing, &e_items, &e_pays, caller.can(VIEW_COST));
                return Ok((StatusCode::OK, Json(view)).into_response());
            }
            client_id
        }
        None => new_id(),
    };

    let store_id = input.store_id.unwrap();
    if !caller.allowed_store(store_id) {
        return Err(AppError::forbidden(
            "store_forbidden",
            "Você não tem acesso a esta loja.",
        ));
    }

    let mut offline_at = input.offline_at;
    let mut issue_date = input.issue_date.unwrap_or_else(today_brt);
    if let Some(at) = offline_at {
        caller.allow(OFFLINE_PERM)?;
        let clamped = if at > now { now } else { at };
        offline_at = Some(clamped);
        issue_date = local_date_brt(clamped);
    }

    let initial_status = if input.status.as_deref() == Some("quote") {
        "quote".to_string()
    } else {
        "draft".to_string()
    };
    let seller_id = if caller.can(VIEW_ALL) {
        input.seller_id.unwrap_or(caller.user_id)
    } else {
        caller.user_id
    };

    let completing = input.complete.unwrap_or(false);
    if completing {
        caller.allow("sales.complete")?;
    }

    let mut tx = state.db.begin().await?;
    let (store_id, warehouse_id) = resolve_store_warehouse(
        &mut tx,
        tenant,
        Some(store_id),
        input.warehouse_id,
        true,
        "O depósito deve ser da loja da venda.",
    )
    .await?;

    let mut customer_name = trim_opt(input.customer_name.as_deref());
    let mut customer_document = trim_opt(input.customer_document.as_deref());
    if let Some(cid) = input.customer_id {
        let row: Option<(String, Option<String>, bool, bool)> = sqlx::query_as(
            "SELECT name, document, is_customer, active FROM public.partner WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(cid)
        .fetch_optional(&mut *tx)
        .await?;
        let Some((name, doc, is_customer, active)) = row else {
            return Err(AppError::invalid(
                "customerId",
                "O parceiro não é um cliente ativo.",
            ));
        };
        if !is_customer || !active {
            return Err(AppError::invalid(
                "customerId",
                "O parceiro não é um cliente ativo.",
            ));
        }
        if customer_name.is_none() {
            customer_name = Some(name);
        }
        if customer_document.is_none() {
            customer_document = doc;
        }
    }

    if let Some(tid) = input.payment_term_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.payment_term WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(tid)
        .fetch_one(&mut *tx)
        .await?;
        if !ok {
            return Err(AppError::invalid(
                "paymentTermId",
                "Condição de pagamento não encontrada.",
            ));
        }
    }

    let settings = CompanySettings::load(&mut *tx, tenant).await?;
    let valid_until = if initial_status == "quote" && input.valid_until.is_none() {
        Some(issue_date + Duration::days(settings.quote_validity_days as i64))
    } else {
        input.valid_until
    };

    let freight = scale2(input.freight_amount.unwrap_or(Decimal::ZERO));
    let other = scale2(input.other_amount.unwrap_or(Decimal::ZERO));
    let mut computed = compute_totals(
        &mut *tx,
        tenant,
        now,
        offline_at,
        input.items.as_deref().unwrap_or(&[]),
        input.discount_percent.unwrap_or(Decimal::ZERO),
        input.general_discount_amount.unwrap_or(Decimal::ZERO),
        freight,
        other,
        None,
    )
    .await?;

    let approved_by = approve_discount(
        &state.jwt,
        &caller,
        tenant,
        computed.subtotal,
        computed.discount_amount,
        computed.markdown,
        settings.max_discount_percent_without_approval,
        input.approval_token.as_deref(),
    )?;

    // Number taken right before stock & money so the sequence lock is held minimally.
    let (number, code) = next_document_number(&mut tx, tenant, "sales_order").await?;

    let mut order = SalesOrderRow {
        id,
        number,
        code,
        channel,
        status: initial_status,
        customer_id: input.customer_id,
        customer_name,
        customer_document,
        store_id,
        warehouse_id,
        seller_id: Some(seller_id),
        cash_session_id: None,
        service_order_id: None,
        issue_date,
        valid_until,
        delivery_date: input.delivery_date,
        payment_term_id: input.payment_term_id,
        subtotal: computed.subtotal,
        discount_percent: computed.discount_percent,
        general_discount_amount: computed.general_discount_amount,
        discount_amount: computed.discount_amount,
        freight_amount: freight,
        other_amount: other,
        total: computed.total,
        total_cost: Decimal::ZERO,
        paid_amount: Decimal::ZERO,
        change_amount: Decimal::ZERO,
        shipping_address: input.shipping_address,
        notes: trim_opt(input.notes.as_deref()),
        internal_notes: trim_opt(input.internal_notes.as_deref()),
        approved_discount_by: approved_by,
        confirmed_at: None,
        completed_at: None,
        cancelled_at: None,
        cancel_reason: None,
        offline_at,
        stock_review: false,
        late_entry: false,
        created_at: Some(now),
        updated_at: Some(now),
    };

    let mut rev_id = None;
    if completing {
        complete_order_tx(
            &mut tx,
            &mut rev_id,
            tenant,
            caller.user_id,
            now,
            &mut order,
            &mut computed.items,
            &payments,
            false,
        )
        .await?;
    }

    sqlx::query(
        r#"
        INSERT INTO public.sales_order (
            tenant_id, id, number, code, channel, status, customer_id, customer_name,
            customer_document, store_id, warehouse_id, seller_id, cash_session_id,
            service_order_id, issue_date, valid_until, delivery_date, payment_term_id,
            subtotal, discount_percent, general_discount_amount, discount_amount,
            freight_amount, other_amount, total, total_cost, paid_amount, change_amount,
            shipping_address, notes, internal_notes, approved_discount_by,
            confirmed_at, completed_at, cancelled_at, cancel_reason,
            offline_at, stock_review, late_entry, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, $8,
            $9, $10, $11, $12, $13,
            $14, $15, $16, $17, $18,
            $19, $20, $21, $22,
            $23, $24, $25, $26, $27, $28,
            $29, $30, $31, $32,
            $33, $34, $35, $36,
            $37, $38, $39, $40, $41, $40, $41
        )
        "#,
    )
    .bind(tenant)
    .bind(order.id)
    .bind(order.number)
    .bind(&order.code)
    .bind(&order.channel)
    .bind(&order.status)
    .bind(order.customer_id)
    .bind(&order.customer_name)
    .bind(&order.customer_document)
    .bind(order.store_id)
    .bind(order.warehouse_id)
    .bind(order.seller_id)
    .bind(order.cash_session_id)
    .bind(order.service_order_id)
    .bind(order.issue_date)
    .bind(order.valid_until)
    .bind(order.delivery_date)
    .bind(order.payment_term_id)
    .bind(order.subtotal)
    .bind(order.discount_percent)
    .bind(order.general_discount_amount)
    .bind(order.discount_amount)
    .bind(order.freight_amount)
    .bind(order.other_amount)
    .bind(order.total)
    .bind(order.total_cost)
    .bind(order.paid_amount)
    .bind(order.change_amount)
    .bind(&order.shipping_address)
    .bind(&order.notes)
    .bind(&order.internal_notes)
    .bind(order.approved_discount_by)
    .bind(order.confirmed_at)
    .bind(order.completed_at)
    .bind(order.cancelled_at)
    .bind(&order.cancel_reason)
    .bind(order.offline_at)
    .bind(order.stock_review)
    .bind(order.late_entry)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    insert_items_and_payments(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        order.id,
        &mut computed.items,
        &mut payments,
    )
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &computed.items, &payments, true);
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        order.id,
        REV_ADD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    let resp_view = SalesOrderView::from_rows(order, &computed.items, &payments, caller.can(VIEW_COST));
    let mut resp = (StatusCode::CREATED, Json(resp_view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/sales-orders/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/sales-orders/{id}",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    request_body = SalesOrderInput,
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn update_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<SalesOrderInput>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.update")?;
    let (channel, mut payments) = validate_basic_order_input(&input)?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let Some((existing, existing_items, _)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &existing)?;
    require_editable(&existing.status)?;

    let store_id = input.store_id.unwrap();
    if !caller.allowed_store(store_id) {
        return Err(AppError::forbidden(
            "store_forbidden",
            "Você não tem acesso a esta loja.",
        ));
    }

    let (store_id, warehouse_id) = resolve_store_warehouse(
        &mut tx,
        tenant,
        Some(store_id),
        input.warehouse_id,
        true,
        "O depósito deve ser da loja da venda.",
    )
    .await?;

    let mut customer_name = trim_opt(input.customer_name.as_deref());
    let mut customer_document = trim_opt(input.customer_document.as_deref());
    if let Some(cid) = input.customer_id {
        let row: Option<(String, Option<String>, bool, bool)> = sqlx::query_as(
            "SELECT name, document, is_customer, active FROM public.partner WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(cid)
        .fetch_optional(&mut *tx)
        .await?;
        let Some((name, doc, is_customer, active)) = row else {
            return Err(AppError::invalid(
                "customerId",
                "O parceiro não é um cliente ativo.",
            ));
        };
        if !is_customer || !active {
            return Err(AppError::invalid(
                "customerId",
                "O parceiro não é um cliente ativo.",
            ));
        }
        if customer_name.is_none() {
            customer_name = Some(name);
        }
        if customer_document.is_none() {
            customer_document = doc;
        }
    }

    if let Some(tid) = input.payment_term_id {
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.payment_term WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(tid)
        .fetch_one(&mut *tx)
        .await?;
        if !ok {
            return Err(AppError::invalid(
                "paymentTermId",
                "Condição de pagamento não encontrada.",
            ));
        }
    }

    let settings = CompanySettings::load(&mut *tx, tenant).await?;
    let issue_date = input.issue_date.unwrap_or(existing.issue_date);
    let valid_until = if existing.status == "quote" && input.valid_until.is_none() {
        Some(issue_date + Duration::days(settings.quote_validity_days as i64))
    } else {
        input.valid_until
    };

    let mut prev_prices: HashMap<Uuid, Decimal> = HashMap::new();
    for item in &existing_items {
        prev_prices
            .entry(item.product_id)
            .and_modify(|p| {
                if item.unit_price < *p {
                    *p = item.unit_price;
                }
            })
            .or_insert(item.unit_price);
    }

    let freight = scale2(input.freight_amount.unwrap_or(Decimal::ZERO));
    let other = scale2(input.other_amount.unwrap_or(Decimal::ZERO));
    let mut computed = compute_totals(
        &mut *tx,
        tenant,
        now,
        existing.offline_at,
        input.items.as_deref().unwrap_or(&[]),
        input.discount_percent.unwrap_or(Decimal::ZERO),
        input.general_discount_amount.unwrap_or(Decimal::ZERO),
        freight,
        other,
        Some(&prev_prices),
    )
    .await?;

    let approved_by = approve_discount(
        &state.jwt,
        &caller,
        tenant,
        computed.subtotal,
        computed.discount_amount,
        computed.markdown,
        settings.max_discount_percent_without_approval,
        input.approval_token.as_deref(),
    )?;

    if existing.status == "confirmed" {
        let old_lines = stock_lines_of(&existing_items);
        let new_lines = stock_lines_of(&computed.items);
        rebalance_reservation(
            &mut tx,
            tenant,
            now,
            existing.warehouse_id,
            &old_lines,
            warehouse_id,
            &new_lines,
        )
        .await?;
    }

    let seller_id = if caller.can(VIEW_ALL) {
        input.seller_id.or(existing.seller_id)
    } else {
        existing.seller_id
    };

    let updated = SalesOrderRow {
        id,
        number: existing.number,
        code: existing.code,
        channel,
        status: existing.status,
        customer_id: input.customer_id,
        customer_name,
        customer_document,
        store_id,
        warehouse_id,
        seller_id,
        cash_session_id: existing.cash_session_id,
        service_order_id: existing.service_order_id,
        issue_date,
        valid_until,
        delivery_date: input.delivery_date,
        payment_term_id: input.payment_term_id,
        subtotal: computed.subtotal,
        discount_percent: computed.discount_percent,
        general_discount_amount: computed.general_discount_amount,
        discount_amount: computed.discount_amount,
        freight_amount: freight,
        other_amount: other,
        total: computed.total,
        total_cost: Decimal::ZERO,
        paid_amount: Decimal::ZERO,
        change_amount: Decimal::ZERO,
        shipping_address: input.shipping_address,
        notes: trim_opt(input.notes.as_deref()),
        internal_notes: trim_opt(input.internal_notes.as_deref()),
        approved_discount_by: approved_by,
        confirmed_at: existing.confirmed_at,
        completed_at: None,
        cancelled_at: None,
        cancel_reason: None,
        offline_at: existing.offline_at,
        stock_review: existing.stock_review,
        late_entry: existing.late_entry,
        created_at: existing.created_at,
        updated_at: Some(now),
    };

    sqlx::query(
        r#"
        UPDATE public.sales_order
        SET channel = $3, customer_id = $4, customer_name = $5, customer_document = $6,
            store_id = $7, warehouse_id = $8, seller_id = $9, issue_date = $10,
            valid_until = $11, delivery_date = $12, payment_term_id = $13,
            subtotal = $14, discount_percent = $15, general_discount_amount = $16,
            discount_amount = $17, freight_amount = $18, other_amount = $19, total = $20,
            shipping_address = $21, notes = $22, internal_notes = $23,
            approved_discount_by = $24, updated_at = $25, updated_by = $26
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&updated.channel)
    .bind(updated.customer_id)
    .bind(&updated.customer_name)
    .bind(&updated.customer_document)
    .bind(updated.store_id)
    .bind(updated.warehouse_id)
    .bind(updated.seller_id)
    .bind(updated.issue_date)
    .bind(updated.valid_until)
    .bind(updated.delivery_date)
    .bind(updated.payment_term_id)
    .bind(updated.subtotal)
    .bind(updated.discount_percent)
    .bind(updated.general_discount_amount)
    .bind(updated.discount_amount)
    .bind(updated.freight_amount)
    .bind(updated.other_amount)
    .bind(updated.total)
    .bind(&updated.shipping_address)
    .bind(&updated.notes)
    .bind(&updated.internal_notes)
    .bind(updated.approved_discount_by)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    sqlx::query("DELETE FROM public.sales_order_item WHERE tenant_id = $1 AND sales_order_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query(
        "DELETE FROM public.sales_order_payment WHERE tenant_id = $1 AND sales_order_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;

    insert_items_and_payments(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        &mut computed.items,
        &mut payments,
    )
    .await?;

    let audit_view = SalesOrderView::from_rows(updated.clone(), &computed.items, &payments, true);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    Ok(Json(SalesOrderView::from_rows(
        updated,
        &computed.items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    delete,
    path = "/v1/sales-orders/{id}",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("sales.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((existing, items, payments)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &existing)?;
    require_editable(&existing.status)?;

    if existing.status == "confirmed" {
        let lines = stock_lines_of(&items);
        release_lines(&mut tx, tenant, now, existing.warehouse_id, &lines).await?;
    }

    let snap = serde_json::to_value(SalesOrderView::from_rows(existing, &items, &payments, true))
        .unwrap_or_default();
    sqlx::query("DELETE FROM public.sales_order_item WHERE tenant_id = $1 AND sales_order_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query(
        "DELETE FROM public.sales_order_payment WHERE tenant_id = $1 AND sales_order_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;
    sqlx::query("DELETE FROM public.sales_order WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_DEL,
        &snap,
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/quote",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn quote_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items, payments)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;
    if order.status != "draft" {
        return Err(invalid_status(&order.status, "orçar"));
    }
    order.status = "quote".to_string();
    if order.valid_until.is_none() {
        let settings = CompanySettings::load(&mut *tx, tenant).await?;
        order.valid_until = Some(today_brt() + Duration::days(settings.quote_validity_days as i64));
    }
    order.updated_at = Some(now);
    sqlx::query(
        "UPDATE public.sales_order SET status = 'quote', valid_until = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(order.valid_until)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &items, &payments, true);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/confirm",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn confirm_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items, payments)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;
    if order.status != "draft" && order.status != "quote" {
        return Err(invalid_status(&order.status, "confirmar"));
    }
    check_quote_expired(&order.status, order.valid_until)?;
    let lines = stock_lines_of(&items);
    reserve_lines(&mut tx, tenant, now, order.warehouse_id, &lines).await?;

    order.status = "confirmed".to_string();
    order.confirmed_at = Some(now);
    order.updated_at = Some(now);
    sqlx::query(
        "UPDATE public.sales_order SET status = 'confirmed', confirmed_at = $3, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &items, &payments, true);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/complete",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    request_body = Option<CompleteOrderInput>,
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn complete_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    body: Option<Json<CompleteOrderInput>>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.complete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, mut items, mut payments)) = load_order(&mut *tx, tenant, id, true).await?
    else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;
    if !EDITABLE.contains(&order.status.as_str()) {
        return Err(invalid_status(&order.status, "concluir"));
    }

    let mut replaced_payments = false;
    if let Some(Json(input)) = body {
        let Some(list) = input.payments else {
            return Err(AppError::invalid("payments", "não deve ser nulo"));
        };
        let mut errs = ValidationErrors::new();
        let parsed = validate_payments_input(&list, &mut errs);
        errs.check()?;
        payments = parsed;
        replaced_payments = true;
    }

    let was_confirmed = order.status == "confirmed";
    let mut rev_id = None;
    complete_order_tx(
        &mut tx,
        &mut rev_id,
        tenant,
        caller.user_id,
        now,
        &mut order,
        &mut items,
        &payments,
        was_confirmed,
    )
    .await?;

    order.updated_at = Some(now);
    sqlx::query(
        r#"
        UPDATE public.sales_order
        SET status = 'completed', cash_session_id = $3, total_cost = $4, paid_amount = $5,
            change_amount = $6, completed_at = $7, stock_review = $8, late_entry = $9,
            updated_at = $7, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(order.cash_session_id)
    .bind(order.total_cost)
    .bind(order.paid_amount)
    .bind(order.change_amount)
    .bind(now)
    .bind(order.stock_review)
    .bind(order.late_entry)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    for row in &items {
        sqlx::query(
            "UPDATE public.sales_order_item SET unit_cost = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(row.id)
        .bind(row.unit_cost)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
    }

    if replaced_payments {
        sqlx::query(
            "DELETE FROM public.sales_order_payment WHERE tenant_id = $1 AND sales_order_id = $2",
        )
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
        for p in &mut payments {
            p.sales_order_id = id;
            sqlx::query(
                r#"
                INSERT INTO public.sales_order_payment (
                    tenant_id, id, sales_order_id, payment_method_id, amount, installments,
                    received_amount, authorization_code, card_brand, pix_txid, first_due_date, notes,
                    created_at, created_by, updated_at, updated_by
                )
                VALUES (
                    $1, $2, $3, $4, $5, $6,
                    $7, $8, $9, $10, $11, $12,
                    $13, $14, $13, $14
                )
                "#,
            )
            .bind(tenant)
            .bind(p.id)
            .bind(id)
            .bind(p.payment_method_id)
            .bind(p.amount)
            .bind(p.installments)
            .bind(p.received_amount)
            .bind(&p.authorization_code)
            .bind(&p.card_brand)
            .bind(&p.pix_txid)
            .bind(p.first_due_date)
            .bind(&p.notes)
            .bind(now)
            .bind(caller.user_id)
            .execute(&mut *tx)
            .await?;
        }
    }

    let audit_view = SalesOrderView::from_rows(order.clone(), &items, &payments, true);
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/cancel",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    request_body = CancelSalesOrderInput,
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn cancel_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CancelSalesOrderInput>,
) -> AppResult<Json<SalesOrderView>> {
    let reason = trim_opt(input.reason.as_deref()).unwrap_or_default();
    let mut errs = ValidationErrors::new();
    if reason.is_empty() {
        errs.add("reason", "não deve estar em branco");
    } else if reason.chars().count() > 1000 {
        errs.add("reason", "tamanho deve ser no máximo 1000");
    }
    errs.check()?;

    let tenant = caller.allow("sales.cancel")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items, payments)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;

    let mut rev_id = None;
    match order.status.as_str() {
        "draft" | "quote" | "expired" => {}
        "confirmed" => {
            let lines = stock_lines_of(&items);
            release_lines(&mut tx, tenant, now, order.warehouse_id, &lines).await?;
        }
        "completed" => {
            if let Some(completed_at) = order.completed_at {
                if completed_at + Duration::days(CANCEL_WINDOW_DAYS) < now {
                    return Err(AppError::conflict(
                        "cancel_window",
                        format!(
                            "A venda só pode ser cancelada até {CANCEL_WINDOW_DAYS} dias depois de concluída."
                        ),
                    ));
                }
            }
            let back: Vec<StockLine> = items
                .iter()
                .map(|i| {
                    let mut l = StockLine::simple(i.product_id, i.quantity);
                    l.unit_cost = Some(i.unit_cost);
                    l
                })
                .collect();
            // Return stock first so lock order matches Complete (stock_balance -> financial_*).
            move_lines(
                &mut tx,
                tenant,
                Some(caller.user_id),
                now,
                order.warehouse_id,
                DIR_IN,
                &StockSource::of("sale_return", "sales_order", order.id),
                &back,
                false,
            )
            .await?;

            let undo_reason = format!("Cancelamento da venda {}", order.code);
            undo_charges(
                &mut tx,
                &mut rev_id,
                tenant,
                caller.user_id,
                now,
                "sales_order",
                order.id,
                &undo_reason,
            )
            .await?;
        }
        other => return Err(invalid_status(other, "cancelar")),
    }

    order.status = "cancelled".to_string();
    order.cancelled_at = Some(now);
    order.cancel_reason = Some(reason.clone());
    order.updated_at = Some(now);

    sqlx::query(
        r#"
        UPDATE public.sales_order
        SET status = 'cancelled', cancelled_at = $3, cancel_reason = $4, updated_at = $3, updated_by = $5
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(&reason)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &items, &payments, true);
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/review",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn review_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SalesOrderView>> {
    let tenant = caller.allow("sales.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items, payments)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;
    order.stock_review = false;
    order.updated_at = Some(now);
    sqlx::query(
        "UPDATE public.sales_order SET stock_review = false, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &items, &payments, true);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_MOD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(SalesOrderView::from_rows(
        order,
        &items,
        &payments,
        caller.can(VIEW_COST),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/sales-orders/{id}/duplicate",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 201, body = SalesOrderView)),
    security(("Bearer" = []))
)]
pub async fn duplicate_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("sales.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((orig, orig_items, _)) = load_order(&mut *tx, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &orig)?;

    let (store_id, warehouse_id) = resolve_store_warehouse(
        &mut tx,
        tenant,
        Some(orig.store_id),
        Some(orig.warehouse_id),
        true,
        "O depósito deve ser da loja da venda.",
    )
    .await?;

    let items_in: Vec<SalesOrderItemInput> = orig_items
        .iter()
        .map(|i| SalesOrderItemInput {
            product_id: Some(i.product_id),
            description: None,
            quantity: Some(i.quantity),
            unit_price: None, // Reprice at current product prices!
            discount_percent: Some(i.discount_percent),
            discount_amount: if i.discount_percent > Decimal::ZERO {
                None
            } else {
                Some(i.discount_amount)
            },
            commission_percent: Some(i.commission_percent),
            notes: i.notes.clone(),
        })
        .collect();

    let gen_disc = if orig.discount_percent > Decimal::ZERO {
        Decimal::ZERO
    } else {
        orig.general_discount_amount
    };

    let settings = CompanySettings::load(&mut *tx, tenant).await?;
    let mut computed = compute_totals(
        &mut *tx,
        tenant,
        now,
        None,
        &items_in,
        orig.discount_percent,
        gen_disc,
        orig.freight_amount,
        orig.other_amount,
        None,
    )
    .await?;

    let approved_by = approve_discount(
        &state.jwt,
        &caller,
        tenant,
        computed.subtotal,
        computed.discount_amount,
        computed.markdown,
        settings.max_discount_percent_without_approval,
        None,
    )?;

    let (number, code) = next_document_number(&mut tx, tenant, "sales_order").await?;
    let new_order_id = new_id();
    let order = SalesOrderRow {
        id: new_order_id,
        number,
        code,
        channel: orig.channel,
        status: "draft".to_string(),
        customer_id: orig.customer_id,
        customer_name: orig.customer_name,
        customer_document: orig.customer_document,
        store_id,
        warehouse_id,
        seller_id: Some(caller.user_id),
        cash_session_id: None,
        service_order_id: None,
        issue_date: today_brt(),
        valid_until: None,
        delivery_date: None,
        payment_term_id: orig.payment_term_id,
        subtotal: computed.subtotal,
        discount_percent: computed.discount_percent,
        general_discount_amount: computed.general_discount_amount,
        discount_amount: computed.discount_amount,
        freight_amount: orig.freight_amount,
        other_amount: orig.other_amount,
        total: computed.total,
        total_cost: Decimal::ZERO,
        paid_amount: Decimal::ZERO,
        change_amount: Decimal::ZERO,
        shipping_address: orig.shipping_address,
        notes: orig.notes,
        internal_notes: orig.internal_notes,
        approved_discount_by: approved_by,
        confirmed_at: None,
        completed_at: None,
        cancelled_at: None,
        cancel_reason: None,
        offline_at: None,
        stock_review: false,
        late_entry: false,
        created_at: Some(now),
        updated_at: Some(now),
    };

    sqlx::query(
        r#"
        INSERT INTO public.sales_order (
            tenant_id, id, number, code, channel, status, customer_id, customer_name,
            customer_document, store_id, warehouse_id, seller_id, issue_date, payment_term_id,
            subtotal, discount_percent, general_discount_amount, discount_amount,
            freight_amount, other_amount, total, total_cost, paid_amount, change_amount,
            shipping_address, notes, internal_notes, approved_discount_by,
            stock_review, late_entry, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, 'draft', $6, $7,
            $8, $9, $10, $11, $12, $13,
            $14, $15, $16, $17,
            $18, $19, $20, 0, 0, 0,
            $21, $22, $23, $24,
            false, false, $25, $26, $25, $26
        )
        "#,
    )
    .bind(tenant)
    .bind(order.id)
    .bind(order.number)
    .bind(&order.code)
    .bind(&order.channel)
    .bind(order.customer_id)
    .bind(&order.customer_name)
    .bind(&order.customer_document)
    .bind(order.store_id)
    .bind(order.warehouse_id)
    .bind(order.seller_id)
    .bind(order.issue_date)
    .bind(order.payment_term_id)
    .bind(order.subtotal)
    .bind(order.discount_percent)
    .bind(order.general_discount_amount)
    .bind(order.discount_amount)
    .bind(order.freight_amount)
    .bind(order.other_amount)
    .bind(order.total)
    .bind(&order.shipping_address)
    .bind(&order.notes)
    .bind(&order.internal_notes)
    .bind(order.approved_discount_by)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let mut empty_pays = Vec::new();
    insert_items_and_payments(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        order.id,
        &mut computed.items,
        &mut empty_pays,
    )
    .await?;

    let audit_view = SalesOrderView::from_rows(order.clone(), &computed.items, &empty_pays, true);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        order.id,
        REV_ADD,
        &serde_json::to_value(&audit_view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;

    let resp_view =
        SalesOrderView::from_rows(order, &computed.items, &empty_pays, caller.can(VIEW_COST));
    let mut resp = (StatusCode::CREATED, Json(resp_view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/sales-orders/{new_order_id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    get,
    path = "/v1/sales-orders/{id}/print",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = SalesOrderPrintView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn print_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<SalesOrderPrintView>> {
    let tenant = caller.allow("sales.read")?;
    let mut conn = state.db.acquire().await?;
    let Some((order, items, payments)) = load_order(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    check_visible(&caller, &order)?;

    let company = company_party(&mut conn, tenant).await?;
    let store = store_party(&mut conn, tenant, Some(order.store_id)).await?;
    let (email, phone) = partner_contact(&mut conn, tenant, order.customer_id).await?;
    let customer = customer_party(
        order.customer_name.as_deref(),
        order.customer_document.as_deref(),
        email,
        phone,
    );

    let mut print_payments = Vec::with_capacity(payments.len());
    let mut payment_labels = Vec::with_capacity(payments.len());
    for p in &payments {
        let method: Option<String> = sqlx::query_scalar(
            "SELECT name FROM public.payment_method WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(p.payment_method_id)
        .fetch_optional(&mut *conn)
        .await?;

        let mut label = method.clone().unwrap_or_default();
        if p.installments > 1 {
            label.push_str(&format!(" em {}x", p.installments));
        }
        payment_labels.push(format!(
            "{}: {}",
            label.trim(),
            contracts::format_money(p.amount)
        ));

        print_payments.push(SalesOrderPrintPaymentView {
            method,
            amount: fmt_dec2(p.amount),
            installments: p.installments,
            received_amount: fmt_dec2_opt(p.received_amount),
        });
    }

    let mut values = Values::new();
    fill_today(now_utc(), &mut values);
    fill_company(&mut conn, tenant, &mut values).await?;
    fill_store(&mut conn, tenant, Some(order.store_id), &mut values).await?;
    fill_customer(&mut conn, tenant, order.customer_id, &mut values).await?;

    if let Some(ref cname) = order.customer_name {
        if !cname.trim().is_empty() {
            values.insert("cliente.nome".to_string(), cname.clone());
        }
    }
    if values
        .get("cliente.nome")
        .is_none_or(|v| v.trim().is_empty())
    {
        values.insert("cliente.nome".to_string(), "Consumidor final".to_string());
    }
    if let Some(ref doc) = order.customer_document {
        if !doc.trim().is_empty() {
            values.insert(
                "cliente.documento".to_string(),
                contracts::format_document(doc),
            );
        }
    }
    values.insert("venda.numero".to_string(), order.code.clone());
    values.insert(
        "venda.data".to_string(),
        contracts::format_day(Some(order.issue_date)),
    );
    values.insert(
        "venda.entrega".to_string(),
        contracts::format_day(order.delivery_date),
    );
    let item_texts: Vec<String> = items
        .iter()
        .map(|i| {
            let qty = i.quantity.normalize().to_string().replace('.', ",");
            let unit = i.unit_code.as_deref().unwrap_or("");
            let combined = format!("{qty} {unit} {}", i.description);
            combined.split_whitespace().collect::<Vec<_>>().join(" ")
        })
        .collect();
    values.insert("venda.itens".to_string(), item_texts.join("; "));
    values.insert("venda.pagamento".to_string(), payment_labels.join("; "));
    values.insert(
        "venda.total".to_string(),
        contracts::format_money(order.total),
    );
    let total_words = in_words(order.total);
    values.insert("venda.total_extenso".to_string(), total_words.clone());

    let contract = filled_contract(&mut conn, tenant, KIND_SALE, &values).await?;
    let order_view =
        SalesOrderView::from_rows(order, &items, &payments, caller.can(VIEW_COST));

    Ok(Json(SalesOrderPrintView {
        company,
        store,
        customer,
        order: order_view,
        payments: print_payments,
        total_in_words: total_words,
        contract,
    }))
}

#[utoipa::path(
    get,
    path = "/v1/sales-orders/trash",
    tag = "SalesOrder",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("sales.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_ORDER, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/sales-orders/trash").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/sales-orders/{id}/revisions",
    tag = "SalesOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("sales.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_ORDER, id).await?;
    Ok(Json(list))
}

/// Hourly background job: expires quotes whose `valid_until` passed in São Paulo time.
pub async fn expire_quotes(pool: &PgPool) -> AppResult<u64> {
    let mut tx = pool.begin().await?;
    let locked: bool = sqlx::query_scalar("SELECT pg_try_advisory_xact_lock($1)")
        .bind(EXPIRY_LOCK)
        .fetch_one(&mut *tx)
        .await?;
    if !locked {
        return Ok(0);
    }
    let companies: Vec<String> = sqlx::query_scalar("SELECT id FROM public.company ORDER BY id")
        .fetch_all(&mut *tx)
        .await?;
    let mut expired = 0u64;
    for company in companies {
        let res = sqlx::query(
            r#"
            UPDATE public.sales_order
            SET status = 'expired', updated_at = now()
            WHERE tenant_id = $1 AND status = 'quote'
              AND valid_until < (now() AT TIME ZONE 'America/Sao_Paulo')::date
            "#,
        )
        .bind(&company)
        .execute(&mut *tx)
        .await?;
        let count = res.rows_affected();
        if count > 0 {
            let payload = format!("{company}|sales_order");
            sqlx::query("SELECT pg_notify('decisao_changes', $1)")
                .bind(&payload)
                .execute(&mut *tx)
                .await?;
            expired += count;
        }
    }
    tx.commit().await?;
    Ok(expired)
}
