pub mod attachments;
pub mod questions;

use std::collections::{HashMap, HashSet};
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Multipart, Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use base64::{Engine as _, engine::general_purpose::STANDARD as BASE64_STD};
use chrono::{DateTime, Duration, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgPool, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, next_document_number,
        notify_changes, record_audit,
    },
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_v7, new_id, now_utc, today_brt},
    pagination::{PageQuery, PageResponse, search_pattern},
    storage::read_multipart_with_fields,
};
use crate::routes::{
    contracts::{
        FilledContractView, KIND_SERVICE_ORDER, Values, fill_company, fill_customer,
        fill_store, fill_today, filled_contract, format_day, format_moment, format_money,
        format_phone,
    },
    finance::service::{SALES_CATEGORY, SERVICES_CATEGORY, scale2, term_installments},
    sales::{
        charges::{Charge, PaymentSpec, check_payments, collect_payments, create_term_receivable},
        orders::{CancelSalesOrderInput, SalesOrderPaymentInput, SalesOrderPaymentView},
        print::{PrintPartyView, company_party, in_words, store_party},
    },
    stock::service::{
        DIR_IN, DIR_OUT, StockLine, StockSource, move_lines, rebalance_reservation, release_lines,
        reserve_lines, resolve_store_warehouse,
    },
};

use self::questions::{
    ServiceOrderAnswerInput, ServiceOrderAnswerView, check_answers,
};

pub const ENTITY: &str = "ServiceOrder";
const VIEW_ALL: &str = "service_orders.view_all";
const VIEW_COST: &str = "products.view_cost";

const EDITABLE_STATUSES: &[&str] = &[
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
];

const BOARD_STATUSES: &[&str] = &[
    "open",
    "diagnosing",
    "awaiting_approval",
    "approved",
    "in_progress",
    "awaiting_parts",
    "completed",
];

fn valid_transitions(from: &str) -> &'static [&'static str] {
    match from {
        "open" => &["diagnosing", "awaiting_approval", "in_progress", "awaiting_parts"],
        "diagnosing" => &["awaiting_approval", "in_progress", "awaiting_parts"],
        "awaiting_approval" => &["diagnosing", "in_progress", "awaiting_parts"],
        "approved" => &["in_progress", "awaiting_parts"],
        "in_progress" => &["awaiting_parts", "awaiting_approval"],
        "awaiting_parts" => &["in_progress", "awaiting_approval"],
        "completed" => &["in_progress"],
        _ => &[],
    }
}

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/service-orders", get(list_orders).post(create_order))
        .route("/v1/service-orders/board", get(board_orders))
        .route("/v1/service-orders/trash", get(trash_orders))
        .route(
            "/v1/service-orders/{id}",
            get(get_order).put(update_order).delete(delete_order),
        )
        .route("/v1/service-orders/{id}/restore", post(restore_order))
        .route("/v1/service-orders/{id}/revisions", get(order_revisions))
        .route("/v1/service-orders/{id}/items", put(replace_items))
        .route(
            "/v1/service-orders/{id}/equipments",
            put(replace_equipments),
        )
        .route("/v1/service-orders/{id}/assign", post(assign_order))
        .route("/v1/service-orders/{id}/status", post(move_status))
        .route("/v1/service-orders/{id}/approval", post(approve_order))
        .route("/v1/service-orders/{id}/complete", post(complete_order))
        .route("/v1/service-orders/{id}/deliver", post(deliver_order))
        .route("/v1/service-orders/{id}/cancel", post(cancel_order))
        .route("/v1/service-orders/{id}/signature", put(upload_signature))
        .route("/v1/service-orders/{id}/print", get(print_order))
        .merge(attachments::router())
        .merge(questions::router())
}

// ---------------------------------------------------------------------------
// Data types (DB rows, Views, Inputs)
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, FromRow)]
pub struct ServiceOrderRow {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub status: String,
    pub priority: String,
    pub customer_id: Uuid,
    pub contact_name: Option<String>,
    pub contact_phone: Option<String>,
    pub store_id: Uuid,
    pub warehouse_id: Uuid,
    pub technician_id: Option<Uuid>,
    pub attendant_id: Option<Uuid>,
    pub service_location: String,
    pub service_address: Option<serde_json::Value>,
    pub opened_at: DateTime<Utc>,
    pub promised_at: Option<DateTime<Utc>>,
    pub started_at: Option<DateTime<Utc>>,
    pub completed_at: Option<DateTime<Utc>>,
    pub delivered_at: Option<DateTime<Utc>>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub reported_issue: String,
    pub diagnosis: Option<String>,
    pub solution: Option<String>,
    pub internal_notes: Option<String>,
    pub customer_notes: Option<String>,
    pub approval_status: Option<String>,
    pub approved_at: Option<DateTime<Utc>>,
    pub approved_by_name: Option<String>,
    pub approval_channel: Option<String>,
    pub warranty_days: i32,
    pub warranty_until: Option<NaiveDate>,
    pub subtotal_products: Decimal,
    pub subtotal_services: Decimal,
    pub discount_amount: Decimal,
    pub other_amount: Decimal,
    pub total: Decimal,
    pub paid_amount: Decimal,
    pub stock_reserved: bool,
    pub customer_signature_path: Option<String>,
    pub technician_signature_path: Option<String>,
    pub sales_order_id: Option<Uuid>,
    pub payment_term_id: Option<Uuid>,
    pub offline_at: Option<DateTime<Utc>>,
    pub created_at: Option<DateTime<Utc>>,
    pub created_by: Option<Uuid>,
    pub updated_at: Option<DateTime<Utc>>,
    pub updated_by: Option<Uuid>,
}

const ORDER_COLUMNS: &str = r#"
    id, number, code, status, priority, customer_id, contact_name, contact_phone,
    store_id, warehouse_id, technician_id, attendant_id, service_location, service_address,
    opened_at, promised_at, started_at, completed_at, delivered_at, cancelled_at, cancel_reason,
    reported_issue, diagnosis, solution, internal_notes, customer_notes,
    approval_status, approved_at, approved_by_name, approval_channel,
    warranty_days, warranty_until, subtotal_products, subtotal_services,
    discount_amount, other_amount, total, paid_amount, stock_reserved,
    customer_signature_path, technician_signature_path, sales_order_id, payment_term_id,
    offline_at, created_at, created_by, updated_at, updated_by
"#;

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderEquipmentView {
    pub id: Uuid,
    pub equipment_type: String,
    pub brand: Option<String>,
    pub model: Option<String>,
    pub serial_number: Option<String>,
    pub imei: Option<String>,
    pub accessories: Option<String>,
    pub condition: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub password_hint: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderEquipmentInput {
    pub equipment_type: String,
    pub brand: Option<String>,
    pub model: Option<String>,
    pub serial_number: Option<String>,
    pub imei: Option<String>,
    pub accessories: Option<String>,
    pub condition: Option<String>,
    pub password_hint: Option<String>,
    pub notes: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderItemView {
    pub id: Uuid,
    pub line: i16,
    pub kind: String,
    pub product_id: Uuid,
    pub description: String,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub quantity: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub unit_price: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub discount_amount: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
    #[serde(
        default,
        skip_serializing_if = "Option::is_none",
        with = "rust_decimal::serde::str_option"
    )]
    #[schema(value_type = Option<String>)]
    pub unit_cost: Option<Decimal>,
    pub technician_id: Option<Uuid>,
    pub stock_applied: bool,
    pub service_code: Option<String>,
}

#[derive(Debug, Clone, FromRow)]
struct ServiceOrderItemRow {
    id: Uuid,
    kind: String,
    product_id: Uuid,
    quantity: Decimal,
    unit_cost: Decimal,
    stock_applied: bool,
}

#[derive(Debug, Clone, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderItemInput {
    pub product_id: Uuid,
    pub description: Option<String>,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub quantity: Decimal,
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub unit_price: Option<Decimal>,
    #[serde(default, with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub discount_amount: Decimal,
    pub technician_id: Option<Uuid>,
    pub service_code: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderStatusHistoryView {
    pub id: Uuid,
    pub from_status: Option<String>,
    pub to_status: String,
    pub notes: Option<String>,
    pub changed_at: DateTime<Utc>,
    pub created_by: Option<Uuid>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub status: String,
    pub priority: String,
    pub customer_id: Uuid,
    pub contact_name: Option<String>,
    pub contact_phone: Option<String>,
    pub store_id: Uuid,
    pub warehouse_id: Uuid,
    pub technician_id: Option<Uuid>,
    pub attendant_id: Option<Uuid>,
    pub service_location: String,
    pub service_address: Option<serde_json::Value>,
    pub opened_at: DateTime<Utc>,
    pub promised_at: Option<DateTime<Utc>>,
    pub started_at: Option<DateTime<Utc>>,
    pub completed_at: Option<DateTime<Utc>>,
    pub delivered_at: Option<DateTime<Utc>>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub reported_issue: String,
    pub diagnosis: Option<String>,
    pub solution: Option<String>,
    pub internal_notes: Option<String>,
    pub customer_notes: Option<String>,
    pub approval_status: Option<String>,
    pub approved_at: Option<DateTime<Utc>>,
    pub approved_by_name: Option<String>,
    pub approval_channel: Option<String>,
    pub warranty_days: i32,
    pub warranty_until: Option<NaiveDate>,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub subtotal_products: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub subtotal_services: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub discount_amount: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub other_amount: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub paid_amount: Decimal,
    pub stock_reserved: bool,
    pub customer_signature_url: Option<String>,
    pub technician_signature_url: Option<String>,
    pub sales_order_id: Option<Uuid>,
    pub payment_term_id: Option<Uuid>,
    pub offline_at: Option<DateTime<Utc>>,
    pub overdue: bool,
    pub equipments: Vec<ServiceOrderEquipmentView>,
    pub items: Vec<ServiceOrderItemView>,
    pub answers: Vec<ServiceOrderAnswerView>,
    pub history: Vec<ServiceOrderStatusHistoryView>,
    pub payments: Vec<SalesOrderPaymentView>,
    pub created_at: Option<DateTime<Utc>>,
    pub created_by: Option<Uuid>,
    pub updated_at: Option<DateTime<Utc>>,
    pub updated_by: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderInput {
    pub id: Option<Uuid>,
    #[serde(default = "default_priority")]
    pub priority: String,
    pub customer_id: Uuid,
    pub contact_name: Option<String>,
    pub contact_phone: Option<String>,
    pub store_id: Uuid,
    pub warehouse_id: Option<Uuid>,
    pub technician_id: Option<Uuid>,
    pub attendant_id: Option<Uuid>,
    #[serde(default = "default_service_location")]
    pub service_location: String,
    pub service_address: Option<serde_json::Value>,
    pub promised_at: Option<DateTime<Utc>>,
    pub reported_issue: String,
    pub diagnosis: Option<String>,
    pub solution: Option<String>,
    pub internal_notes: Option<String>,
    pub customer_notes: Option<String>,
    pub warranty_days: Option<i32>,
    #[serde(default, with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub discount_amount: Decimal,
    #[serde(default, with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub other_amount: Decimal,
    pub payment_term_id: Option<Uuid>,
    pub offline_at: Option<DateTime<Utc>>,
    #[serde(default)]
    pub equipments: Vec<ServiceOrderEquipmentInput>,
    #[serde(default)]
    pub items: Vec<ServiceOrderItemInput>,
    #[serde(default)]
    pub answers: Vec<ServiceOrderAnswerInput>,
}

fn default_priority() -> String {
    "normal".to_string()
}

fn default_service_location() -> String {
    "in_store".to_string()
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderListQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub status: Option<String>,
    pub priority: Option<String>,
    pub store_id: Option<Uuid>,
    pub customer_id: Option<Uuid>,
    pub technician_id: Option<Uuid>,
    pub overdue: Option<bool>,
    pub opened_from: Option<NaiveDate>,
    pub opened_to: Option<NaiveDate>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReplaceItemsInput {
    pub items: Vec<ServiceOrderItemInput>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReplaceEquipmentsInput {
    pub equipments: Vec<ServiceOrderEquipmentInput>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AssignOrderInput {
    pub technician_id: Uuid,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MoveStatusInput {
    pub status: String,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ApprovalInput {
    pub approved: bool,
    pub approved_by_name: Option<String>,
    pub channel: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompleteServiceOrderInput {
    pub diagnosis: Option<String>,
    pub solution: Option<String>,
    pub warranty_days: Option<i32>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct DeliverServiceOrderInput {
    pub payment_term_id: Option<Uuid>,
    pub signature: Option<String>,
    #[serde(default)]
    pub payments: Vec<SalesOrderPaymentInput>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BoardCardView {
    pub id: Uuid,
    pub code: String,
    pub priority: String,
    pub customer_id: Uuid,
    pub customer_name: Option<String>,
    pub technician_id: Option<Uuid>,
    pub promised_at: Option<DateTime<Utc>>,
    pub overdue: bool,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub total: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BoardColumnView {
    pub status: String,
    pub count: i64,
    pub orders: Vec<BoardCardView>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ServiceOrderPrintView {
    pub company: Option<PrintPartyView>,
    pub store: Option<PrintPartyView>,
    pub customer: Option<PrintPartyView>,
    pub order: ServiceOrderView,
    pub total_in_words: String,
    pub contract: FilledContractView,
}

// ---------------------------------------------------------------------------
// Visibility & helper functions
// ---------------------------------------------------------------------------

pub fn is_overdue(promised_at: Option<DateTime<Utc>>, status: &str) -> bool {
    if matches!(status, "completed" | "delivered" | "cancelled") {
        return false;
    }
    promised_at.is_some_and(|p| p < Utc::now())
}

fn check_visibility(caller: &Caller, order: &ServiceOrderRow) -> AppResult<()> {
    if let Some(scope) = caller.store_scope() {
        if !scope.is_empty() && !scope.contains(&order.store_id) {
            return Err(AppError::not_found());
        }
    }
    if !caller.can(VIEW_ALL)
        && order.technician_id != Some(caller.user_id)
        && order.attendant_id != Some(caller.user_id)
    {
        return Err(AppError::not_found());
    }
    Ok(())
}

pub async fn ensure_order_visible_read(
    pool: &PgPool,
    tenant: &str,
    caller: &Caller,
    id: Uuid,
) -> AppResult<ServiceOrderRow> {
    let sql = format!(
        "SELECT {ORDER_COLUMNS} FROM public.service_order WHERE tenant_id = $1 AND id = $2"
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(pool)
        .await?
        .ok_or_else(AppError::not_found)?;
    check_visibility(caller, &row)?;
    Ok(row)
}

pub async fn lock_order_visible(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    caller: &Caller,
    id: Uuid,
) -> AppResult<ServiceOrderRow> {
    let sql = format!(
        "SELECT {ORDER_COLUMNS} FROM public.service_order WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut **tx)
        .await?
        .ok_or_else(AppError::not_found)?;
    check_visibility(caller, &row)?;
    Ok(row)
}

async fn require_member(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    user_id: Uuid,
    field: &str,
) -> AppResult<()> {
    let ok: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.user_company WHERE company_id = $1 AND user_id = $2 AND status = 'active')",
    )
    .bind(tenant)
    .bind(user_id)
    .fetch_one(&mut **tx)
    .await?;
    if !ok {
        return Err(AppError::invalid(
            field,
            "Usuário não encontrado ou inativo nesta empresa.",
        ));
    }
    Ok(())
}

async fn require_customer(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    customer_id: Uuid,
) -> AppResult<()> {
    let ok: bool = sqlx::query_scalar(
        "SELECT EXISTS(SELECT 1 FROM public.partner WHERE tenant_id = $1 AND id = $2 AND is_customer AND active)",
    )
    .bind(tenant)
    .bind(customer_id)
    .fetch_one(&mut **tx)
    .await?;
    if !ok {
        return Err(AppError::invalid(
            "customerId",
            "Cliente não encontrado ou inativo.",
        ));
    }
    Ok(())
}

struct PreparedItem {
    line: i16,
    kind: String,
    product_id: Uuid,
    description: String,
    quantity: Decimal,
    unit_price: Decimal,
    discount_amount: Decimal,
    total: Decimal,
    unit_cost: Decimal,
    technician_id: Option<Uuid>,
    service_code: Option<String>,
}

#[derive(FromRow)]
struct ProductLookup {
    id: Uuid,
    kind: String,
    name: String,
    sale_price: Decimal,
    average_cost: Decimal,
    cost_price: Decimal,
    service_code: Option<String>,
    active: bool,
}

async fn prepare_items(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    inputs: &[ServiceOrderItemInput],
) -> AppResult<(Vec<PreparedItem>, Decimal, Decimal)> {
    let mut errs = ValidationErrors::default();
    let ids: Vec<Uuid> = inputs.iter().map(|i| i.product_id).collect();
    let products: HashMap<Uuid, ProductLookup> = if ids.is_empty() {
        HashMap::new()
    } else {
        let rows: Vec<ProductLookup> = sqlx::query_as(
            r#"
            SELECT id, kind, name, sale_price, average_cost, cost_price, service_code, active
            FROM public.product
            WHERE tenant_id = $1 AND id = ANY($2)
            "#,
        )
        .bind(tenant)
        .bind(&ids)
        .fetch_all(&mut **tx)
        .await?;
        rows.into_iter().map(|r| (r.id, r)).collect()
    };

    let mut tech_ids: HashSet<Uuid> = HashSet::new();
    for item in inputs {
        if let Some(tid) = item.technician_id {
            tech_ids.insert(tid);
        }
    }
    for tid in tech_ids {
        require_member(tx, tenant, tid, "items").await?;
    }

    let mut out = Vec::with_capacity(inputs.len());
    let mut sub_products = Decimal::ZERO;
    let mut sub_services = Decimal::ZERO;

    for (idx, item) in inputs.iter().enumerate() {
        let field = format!("items[{idx}]");
        let Some(p) = products.get(&item.product_id) else {
            errs.add(
                format!("{field}.productId"),
                "Produto ou serviço não encontrado.",
            );
            continue;
        };
        if !p.active {
            errs.add(
                format!("{field}.productId"),
                "Produto ou serviço inativo.",
            );
            continue;
        }
        if item.quantity <= Decimal::ZERO {
            errs.add(format!("{field}.quantity"), "A quantidade deve ser maior que zero.");
        }
        let unit_price = scale2(item.unit_price.unwrap_or(p.sale_price));
        if unit_price < Decimal::ZERO {
            errs.add(format!("{field}.unitPrice"), "O preço unitário não pode ser negativo.");
        }
        let discount = scale2(item.discount_amount);
        let gross = scale2(item.quantity * unit_price);
        if discount < Decimal::ZERO || discount > gross {
            errs.add(
                format!("{field}.discountAmount"),
                "O desconto deve ficar entre 0 e o total do item.",
            );
        }
        let line_total = scale2(gross - discount);
        let desc = item
            .description
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(ToOwned::to_owned)
            .unwrap_or_else(|| p.name.clone());
        let unit_cost = if p.average_cost > Decimal::ZERO {
            p.average_cost
        } else {
            p.cost_price
        };
        let service_code = item
            .service_code
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(ToOwned::to_owned)
            .or_else(|| p.service_code.clone());

        if p.kind == "service" {
            sub_services += line_total;
        } else {
            sub_products += line_total;
        }

        out.push(PreparedItem {
            line: (idx + 1) as i16,
            kind: p.kind.clone(),
            product_id: p.id,
            description: desc,
            quantity: item.quantity.round_dp(4),
            unit_price,
            discount_amount: discount,
            total: line_total,
            unit_cost: unit_cost.round_dp(4),
            technician_id: item.technician_id,
            service_code,
        });
    }

    errs.check()?;
    Ok((out, scale2(sub_products), scale2(sub_services)))
}

fn validate_equipments(inputs: &[ServiceOrderEquipmentInput]) -> AppResult<()> {
    let mut errs = ValidationErrors::default();
    for (idx, eq) in inputs.iter().enumerate() {
        let f = format!("equipments[{idx}]");
        let et = eq.equipment_type.trim();
        if et.is_empty() {
            errs.add(format!("{f}.equipmentType"), "Informe o tipo de equipamento.");
        } else if et.chars().count() > 100 {
            errs.add(
                format!("{f}.equipmentType"),
                "O tipo de equipamento pode ter no máximo 100 caracteres.",
            );
        }
    }
    errs.check()
}

fn parts_from_rows(items: &[ServiceOrderItemRow]) -> Vec<StockLine> {
    items
        .iter()
        .filter(|i| i.kind == "product" && !i.stock_applied)
        .map(|i| StockLine::simple(i.product_id, i.quantity))
        .collect()
}

fn parts_from_prepared(items: &[PreparedItem]) -> Vec<StockLine> {
    items
        .iter()
        .filter(|i| i.kind == "product")
        .map(|i| StockLine::simple(i.product_id, i.quantity))
        .collect()
}

async fn load_items_tx(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    order_id: Uuid,
) -> AppResult<Vec<ServiceOrderItemRow>> {
    let rows: Vec<ServiceOrderItemRow> = sqlx::query_as(
        r#"
        SELECT id, kind, product_id, quantity, unit_cost, stock_applied
        FROM public.service_order_item
        WHERE tenant_id = $1 AND service_order_id = $2
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(order_id)
    .fetch_all(&mut **tx)
    .await?;
    Ok(rows)
}

async fn write_equipments_tx(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    equipments: &[ServiceOrderEquipmentInput],
) -> AppResult<()> {
    sqlx::query("DELETE FROM public.service_order_equipment WHERE tenant_id = $1 AND service_order_id = $2")
        .bind(tenant)
        .bind(order_id)
        .execute(&mut **tx)
        .await?;
    for eq in equipments {
        sqlx::query(
            r#"
            INSERT INTO public.service_order_equipment (
                tenant_id, id, service_order_id, equipment_type, brand, model,
                serial_number, imei, accessories, condition, password_hint, notes,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $13, $14)
            "#,
        )
        .bind(tenant)
        .bind(new_id())
        .bind(order_id)
        .bind(eq.equipment_type.trim())
        .bind(opt_trim(eq.brand.as_deref()))
        .bind(opt_trim(eq.model.as_deref()))
        .bind(opt_trim(eq.serial_number.as_deref()))
        .bind(opt_trim(eq.imei.as_deref()))
        .bind(opt_trim(eq.accessories.as_deref()))
        .bind(opt_trim(eq.condition.as_deref()))
        .bind(opt_trim(eq.password_hint.as_deref()))
        .bind(opt_trim(eq.notes.as_deref()))
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

async fn write_items_tx(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    items: &[PreparedItem],
) -> AppResult<()> {
    sqlx::query("DELETE FROM public.service_order_item WHERE tenant_id = $1 AND service_order_id = $2")
        .bind(tenant)
        .bind(order_id)
        .execute(&mut **tx)
        .await?;
    for item in items {
        sqlx::query(
            r#"
            INSERT INTO public.service_order_item (
                tenant_id, id, service_order_id, line, kind, product_id, description,
                quantity, unit_price, discount_amount, total, unit_cost,
                technician_id, stock_applied, service_code,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, false, $14, $15, $16, $15, $16)
            "#,
        )
        .bind(tenant)
        .bind(new_id())
        .bind(order_id)
        .bind(item.line)
        .bind(&item.kind)
        .bind(item.product_id)
        .bind(&item.description)
        .bind(item.quantity)
        .bind(item.unit_price)
        .bind(item.discount_amount)
        .bind(item.total)
        .bind(item.unit_cost)
        .bind(item.technician_id)
        .bind(&item.service_code)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

async fn write_answers_tx(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    answers: &[questions::ResolvedAnswer],
) -> AppResult<()> {
    sqlx::query("DELETE FROM public.service_order_answer WHERE tenant_id = $1 AND service_order_id = $2")
        .bind(tenant)
        .bind(order_id)
        .execute(&mut **tx)
        .await?;
    for a in answers {
        sqlx::query(
            r#"
            INSERT INTO public.service_order_answer (
                tenant_id, id, service_order_id, line, question_id, question, answer_type, answer,
                created_at, created_by, updated_at, updated_by
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $9, $10)
            "#,
        )
        .bind(tenant)
        .bind(new_id())
        .bind(order_id)
        .bind(a.line)
        .bind(a.question_id)
        .bind(&a.question)
        .bind(&a.answer_type)
        .bind(&a.answer)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

async fn add_history(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    from_status: Option<&str>,
    to_status: &str,
    notes: Option<&str>,
) -> AppResult<()> {
    sqlx::query(
        r#"
        INSERT INTO public.service_order_status_history (
            tenant_id, id, created_at, created_by, service_order_id,
            from_status, to_status, notes, changed_at
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $3)
        "#,
    )
    .bind(tenant)
    .bind(new_id())
    .bind(now)
    .bind(actor)
    .bind(order_id)
    .bind(from_status)
    .bind(to_status)
    .bind(opt_trim(notes))
    .execute(&mut **tx)
    .await?;
    Ok(())
}

async fn return_applied_parts(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order_id: Uuid,
    warehouse_id: Uuid,
) -> AppResult<()> {
    let items = load_items_tx(tx, tenant, order_id).await?;
    let applied: Vec<StockLine> = items
        .iter()
        .filter(|i| i.stock_applied)
        .map(|i| StockLine {
            product_id: i.product_id,
            quantity: Some(i.quantity),
            unit_cost: Some(i.unit_cost),
            notes: None,
        })
        .collect();
    if applied.is_empty() {
        return Ok(());
    }
    let source = StockSource::of("service_order_return", "service_order", order_id);
    move_lines(
        tx,
        tenant,
        Some(actor),
        now,
        warehouse_id,
        DIR_IN,
        &source,
        &applied,
        false,
    )
    .await?;
    sqlx::query(
        "UPDATE public.service_order_item SET stock_applied = false, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND service_order_id = $2",
    )
    .bind(tenant)
    .bind(order_id)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

fn opt_trim(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

async fn hydrate_order_view(
    state: &AppState,
    tenant: &str,
    caller: &Caller,
    row: ServiceOrderRow,
) -> AppResult<ServiceOrderView> {
    let mut list = hydrate_order_views(state, tenant, caller, vec![row]).await?;
    Ok(list.remove(0))
}

async fn hydrate_order_views(
    state: &AppState,
    tenant: &str,
    caller: &Caller,
    rows: Vec<ServiceOrderRow>,
) -> AppResult<Vec<ServiceOrderView>> {
    if rows.is_empty() {
        return Ok(Vec::new());
    }
    let ids: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let can_view_cost = caller.can(VIEW_COST);
    let can_view_all = caller.can(VIEW_ALL);

    #[derive(FromRow)]
    struct EqRow {
        service_order_id: Uuid,
        id: Uuid,
        equipment_type: String,
        brand: Option<String>,
        model: Option<String>,
        serial_number: Option<String>,
        imei: Option<String>,
        accessories: Option<String>,
        condition: Option<String>,
        password_hint: Option<String>,
        notes: Option<String>,
    }

    let eq_rows: Vec<EqRow> = sqlx::query_as(
        r#"
        SELECT service_order_id, id, equipment_type, brand, model, serial_number, imei,
               accessories, condition, password_hint, notes
        FROM public.service_order_equipment
        WHERE tenant_id = $1 AND service_order_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&state.db)
    .await?;

    #[derive(FromRow)]
    struct ItemRow {
        service_order_id: Uuid,
        id: Uuid,
        line: i16,
        kind: String,
        product_id: Uuid,
        description: String,
        quantity: Decimal,
        unit_price: Decimal,
        discount_amount: Decimal,
        total: Decimal,
        unit_cost: Decimal,
        technician_id: Option<Uuid>,
        stock_applied: bool,
        service_code: Option<String>,
    }

    let item_rows: Vec<ItemRow> = sqlx::query_as(
        r#"
        SELECT service_order_id, id, line, kind, product_id, description, quantity, unit_price,
               discount_amount, total, unit_cost, technician_id, stock_applied, service_code
        FROM public.service_order_item
        WHERE tenant_id = $1 AND service_order_id = ANY($2)
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&state.db)
    .await?;

    #[derive(FromRow)]
    struct AnsRow {
        service_order_id: Uuid,
        id: Uuid,
        line: i16,
        question_id: Uuid,
        question: String,
        answer_type: String,
        answer: String,
    }

    let ans_rows: Vec<AnsRow> = sqlx::query_as(
        r#"
        SELECT service_order_id, id, line, question_id, question, answer_type, answer
        FROM public.service_order_answer
        WHERE tenant_id = $1 AND service_order_id = ANY($2)
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&state.db)
    .await?;

    #[derive(FromRow)]
    struct HistRow {
        service_order_id: Uuid,
        id: Uuid,
        from_status: Option<String>,
        to_status: String,
        notes: Option<String>,
        changed_at: DateTime<Utc>,
        created_by: Option<Uuid>,
    }

    let hist_rows: Vec<HistRow> = sqlx::query_as(
        r#"
        SELECT service_order_id, id, from_status, to_status, notes, changed_at, created_by
        FROM public.service_order_status_history
        WHERE tenant_id = $1 AND service_order_id = ANY($2)
        ORDER BY changed_at, id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&state.db)
    .await?;

    #[derive(FromRow)]
    struct PayRow {
        service_order_id: Uuid,
        id: Uuid,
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

    let pay_rows: Vec<PayRow> = sqlx::query_as(
        r#"
        SELECT service_order_id, id, payment_method_id, amount, installments, received_amount,
               authorization_code, card_brand, pix_txid, first_due_date, notes
        FROM public.service_order_payment
        WHERE tenant_id = $1 AND service_order_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&state.db)
    .await?;

    let mut eq_map: HashMap<Uuid, Vec<EqRow>> = HashMap::new();
    for r in eq_rows {
        eq_map.entry(r.service_order_id).or_default().push(r);
    }
    let mut item_map: HashMap<Uuid, Vec<ItemRow>> = HashMap::new();
    for r in item_rows {
        item_map.entry(r.service_order_id).or_default().push(r);
    }
    let mut ans_map: HashMap<Uuid, Vec<ServiceOrderAnswerView>> = HashMap::new();
    for r in ans_rows {
        ans_map
            .entry(r.service_order_id)
            .or_default()
            .push(ServiceOrderAnswerView {
                id: r.id,
                line: r.line,
                question_id: r.question_id,
                question: r.question,
                answer_type: r.answer_type,
                answer: r.answer,
            });
    }
    let mut hist_map: HashMap<Uuid, Vec<ServiceOrderStatusHistoryView>> = HashMap::new();
    for r in hist_rows {
        hist_map
            .entry(r.service_order_id)
            .or_default()
            .push(ServiceOrderStatusHistoryView {
                id: r.id,
                from_status: r.from_status,
                to_status: r.to_status,
                notes: r.notes,
                changed_at: r.changed_at,
                created_by: r.created_by,
            });
    }
    let mut pay_map: HashMap<Uuid, Vec<SalesOrderPaymentView>> = HashMap::new();
    for r in pay_rows {
        pay_map
            .entry(r.service_order_id)
            .or_default()
            .push(SalesOrderPaymentView {
                id: Some(r.id),
                payment_method_id: r.payment_method_id,
                amount: scale2(r.amount).to_string(),
                installments: r.installments,
                received_amount: r.received_amount.map(|v| scale2(v).to_string()),
                authorization_code: r.authorization_code,
                card_brand: r.card_brand,
                pix_txid: r.pix_txid,
                first_due_date: r.first_due_date,
                notes: r.notes,
            });
    }

    let mut views = Vec::with_capacity(rows.len());
    for r in rows {
        let see_password = can_view_all || r.technician_id == Some(caller.user_id);
        let equipments = eq_map
            .remove(&r.id)
            .unwrap_or_default()
            .into_iter()
            .map(|e| ServiceOrderEquipmentView {
                id: e.id,
                equipment_type: e.equipment_type,
                brand: e.brand,
                model: e.model,
                serial_number: e.serial_number,
                imei: e.imei,
                accessories: e.accessories,
                condition: e.condition,
                password_hint: if see_password { e.password_hint } else { None },
                notes: e.notes,
            })
            .collect();
        let items = item_map
            .remove(&r.id)
            .unwrap_or_default()
            .into_iter()
            .map(|i| ServiceOrderItemView {
                id: i.id,
                line: i.line,
                kind: i.kind,
                product_id: i.product_id,
                description: i.description,
                quantity: i.quantity,
                unit_price: scale2(i.unit_price),
                discount_amount: scale2(i.discount_amount),
                total: scale2(i.total),
                unit_cost: if can_view_cost {
                    Some(i.unit_cost)
                } else {
                    None
                },
                technician_id: i.technician_id,
                stock_applied: i.stock_applied,
                service_code: i.service_code,
            })
            .collect();
        let overdue = is_overdue(r.promised_at, &r.status);
        let customer_signature_url = r
            .customer_signature_path
            .as_deref()
            .map(|p| state.images.presigned(p));
        let technician_signature_url = r
            .technician_signature_path
            .as_deref()
            .map(|p| state.images.presigned(p));

        views.push(ServiceOrderView {
            id: r.id,
            number: r.number,
            code: r.code,
            status: r.status,
            priority: r.priority,
            customer_id: r.customer_id,
            contact_name: r.contact_name,
            contact_phone: r.contact_phone,
            store_id: r.store_id,
            warehouse_id: r.warehouse_id,
            technician_id: r.technician_id,
            attendant_id: r.attendant_id,
            service_location: r.service_location,
            service_address: r.service_address,
            opened_at: r.opened_at,
            promised_at: r.promised_at,
            started_at: r.started_at,
            completed_at: r.completed_at,
            delivered_at: r.delivered_at,
            cancelled_at: r.cancelled_at,
            cancel_reason: r.cancel_reason,
            reported_issue: r.reported_issue,
            diagnosis: r.diagnosis,
            solution: r.solution,
            internal_notes: r.internal_notes,
            customer_notes: r.customer_notes,
            approval_status: r.approval_status,
            approved_at: r.approved_at,
            approved_by_name: r.approved_by_name,
            approval_channel: r.approval_channel,
            warranty_days: r.warranty_days,
            warranty_until: r.warranty_until,
            subtotal_products: scale2(r.subtotal_products),
            subtotal_services: scale2(r.subtotal_services),
            discount_amount: scale2(r.discount_amount),
            other_amount: scale2(r.other_amount),
            total: scale2(r.total),
            paid_amount: scale2(r.paid_amount),
            stock_reserved: r.stock_reserved,
            customer_signature_url,
            technician_signature_url,
            sales_order_id: r.sales_order_id,
            payment_term_id: r.payment_term_id,
            offline_at: r.offline_at,
            overdue,
            equipments,
            items,
            answers: ans_map.remove(&r.id).unwrap_or_default(),
            history: hist_map.remove(&r.id).unwrap_or_default(),
            payments: pay_map.remove(&r.id).unwrap_or_default(),
            created_at: r.created_at,
            created_by: r.created_by,
            updated_at: r.updated_at,
            updated_by: r.updated_by,
        });
    }
    Ok(views)
}

fn validate_order_fields(input: &ServiceOrderInput) -> AppResult<()> {
    let mut errs = ValidationErrors::default();
    if !matches!(input.priority.as_str(), "low" | "normal" | "high" | "urgent") {
        errs.add("priority", "Prioridade inválida.");
    }
    if !matches!(
        input.service_location.as_str(),
        "in_store" | "on_site" | "remote"
    ) {
        errs.add("serviceLocation", "Local do atendimento inválido.");
    }
    let issue = input.reported_issue.trim();
    if issue.is_empty() {
        errs.add("reportedIssue", "Informe o problema relatado.");
    } else if issue.chars().count() > 5000 {
        errs.add(
            "reportedIssue",
            "O problema relatado pode ter no máximo 5000 caracteres.",
        );
    }
    if let Some(wd) = input.warranty_days {
        if !(0..=3650).contains(&wd) {
            errs.add("warrantyDays", "A garantia deve ficar entre 0 e 3650 dias.");
        }
    }
    if input.discount_amount < Decimal::ZERO {
        errs.add("discountAmount", "O desconto não pode ser negativo.");
    }
    if input.other_amount < Decimal::ZERO {
        errs.add("otherAmount", "Outros valores não podem ser negativos.");
    }
    errs.check()
}

fn compute_order_total(
    sub_products: Decimal,
    sub_services: Decimal,
    discount: Decimal,
    other: Decimal,
) -> AppResult<Decimal> {
    let gross = scale2(sub_products + sub_services + other);
    if discount > gross {
        return Err(AppError::invalid(
            "discountAmount",
            "O desconto não pode ser maior que o total da OS.",
        ));
    }
    Ok(scale2(gross - discount))
}

// ---------------------------------------------------------------------------
// CRUD Handlers
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/service-orders",
    tag = "ServiceOrders",
    params(ServiceOrderListQuery),
    responses((status = 200, body = Vec<ServiceOrderView>)),
    security(("Bearer" = []))
)]
pub async fn list_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<ServiceOrderListQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_orders.read")?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;
    let offset = page * size;

    let push_filters = |qb: &mut QueryBuilder<'_, Postgres>| {
        qb.push(" WHERE o.tenant_id = ");
        qb.push_bind(tenant.to_string());
        if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND o.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
        if !caller.can(VIEW_ALL) {
            qb.push(" AND (o.technician_id = ");
            qb.push_bind(caller.user_id);
            qb.push(" OR o.attendant_id = ");
            qb.push_bind(caller.user_id);
            qb.push(")");
        }
        if let Some(ref st) = query.status {
            let list: Vec<String> = st
                .split(',')
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .map(ToOwned::to_owned)
                .collect();
            if !list.is_empty() {
                qb.push(" AND o.status = ANY(");
                qb.push_bind(list);
                qb.push(")");
            }
        }
        if let Some(ref pr) = query.priority {
            qb.push(" AND o.priority = ");
            qb.push_bind(pr.clone());
        }
        if let Some(sid) = query.store_id {
            qb.push(" AND o.store_id = ");
            qb.push_bind(sid);
        }
        if let Some(cid) = query.customer_id {
            qb.push(" AND o.customer_id = ");
            qb.push_bind(cid);
        }
        if let Some(tid) = query.technician_id {
            qb.push(" AND o.technician_id = ");
            qb.push_bind(tid);
        }
        if query.overdue == Some(true) {
            qb.push(" AND o.promised_at < now() AND o.status NOT IN ('completed', 'delivered', 'cancelled')");
        }
        if let Some(from) = query.opened_from {
            qb.push(" AND o.opened_at >= ");
            qb.push_bind(crate::core::ids::start_of_day_brt(from));
        }
        if let Some(to) = query.opened_to {
            qb.push(" AND o.opened_at < ");
            qb.push_bind(crate::core::ids::start_of_day_brt(to + Duration::days(1)));
        }
        if let Some(q) = query.q.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
            let pat = search_pattern(q);
            qb.push(" AND (public.search_text(o.code) LIKE ");
            qb.push_bind(pat.clone());
            qb.push(" OR public.search_text(o.reported_issue) LIKE ");
            qb.push_bind(pat.clone());
            qb.push(" OR EXISTS (SELECT 1 FROM public.partner p WHERE p.tenant_id = o.tenant_id AND p.id = o.customer_id AND public.search_text(p.name) LIKE ");
            qb.push_bind(pat);
            qb.push("))");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.service_order o");
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> =
        QueryBuilder::new(format!("SELECT {ORDER_COLUMNS} FROM public.service_order o"));
    push_filters(&mut qb);
    qb.push(" ORDER BY o.number DESC, o.id DESC LIMIT ");
    qb.push_bind(size);
    qb.push(" OFFSET ");
    qb.push_bind(offset);

    let rows: Vec<ServiceOrderRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let views = hydrate_order_views(&state, tenant, &caller, rows).await?;

    Ok(PageResponse::new(views, page, size, total, "/v1/service-orders").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn get_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.read")?;
    let row = ensure_order_visible_read(&state.db, tenant, &caller, id).await?;
    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders",
    tag = "ServiceOrders",
    request_body = ServiceOrderInput,
    responses(
        (status = 201, body = ServiceOrderView),
        (status = 200, body = ServiceOrderView)
    ),
    security(("Bearer" = []))
)]
pub async fn create_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    headers: HeaderMap,
    Json(input): Json<ServiceOrderInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_orders.create")?;
    if input.offline_at.is_some() && !caller.can("service_orders.offline") {
        return Err(AppError::forbidden(
            "forbidden",
            "Sem permissão para abrir ordens de serviço offline.",
        ));
    }
    if let Some(scope) = caller.store_scope() {
        if !scope.is_empty() && !scope.contains(&input.store_id) {
            return Err(AppError::forbidden(
                "forbidden",
                "Sem acesso à loja informada.",
            ));
        }
    }

    // Optional client-supplied UUIDv7 for offline idempotency
    let header_key = headers
        .get("x-idempotency-key")
        .and_then(|v| v.to_str().ok())
        .map(str::trim)
        .filter(|s| !s.is_empty());
    let client_uuid = match (input.id, header_key) {
        (Some(id), _) => {
            if !is_v7(id) {
                return Err(AppError::bad_request(
                    "Chave de idempotência inválida: informe um UUID v7.",
                ));
            }
            Some(id)
        }
        (None, Some(k)) => {
            let parsed = Uuid::parse_str(k)
                .ok()
                .filter(|u| is_v7(*u))
                .ok_or_else(|| {
                    AppError::bad_request("Chave de idempotência inválida: informe um UUID v7.")
                })?;
            Some(parsed)
        }
        (None, None) => None,
    };

    if let Some(cid) = client_uuid {
        let existing_sql = format!(
            "SELECT {ORDER_COLUMNS} FROM public.service_order WHERE tenant_id = $1 AND id = $2"
        );
        if let Some(existing) = sqlx::query_as::<_, ServiceOrderRow>(&existing_sql)
            .bind(tenant)
            .bind(cid)
            .fetch_optional(&state.db)
            .await?
        {
            check_visibility(&caller, &existing)?;
            let view = hydrate_order_view(&state, tenant, &caller, existing).await?;
            return Ok((StatusCode::OK, Json(view)).into_response());
        }
    }

    validate_order_fields(&input)?;
    validate_equipments(&input.equipments)?;

    let now = now_utc();
    let id = client_uuid.unwrap_or_else(new_id);
    let is_offline = input.offline_at.is_some();

    let mut tx = state.db.begin().await?;
    let mut rev = None;

    require_customer(&mut tx, tenant, input.customer_id).await?;
    let (store_id, warehouse_id) = resolve_store_warehouse(
        &mut tx,
        tenant,
        Some(input.store_id),
        input.warehouse_id,
        false,
        "O depósito deve pertencer à loja da OS.",
    )
    .await?;

    if let Some(tid) = input.technician_id {
        require_member(&mut tx, tenant, tid, "technicianId").await?;
    }
    let attendant_id = match input.attendant_id {
        Some(aid) => {
            require_member(&mut tx, tenant, aid, "attendantId").await?;
            Some(aid)
        }
        None => Some(caller.user_id),
    };

    let (items, sub_products, sub_services) = prepare_items(&mut tx, tenant, &input.items).await?;
    let discount = scale2(input.discount_amount);
    let other = scale2(input.other_amount);
    let total = compute_order_total(sub_products, sub_services, discount, other)?;
    let answers = check_answers(&mut tx, tenant, &input.answers, &[], true, is_offline).await?;

    let (number, code) = next_document_number(&mut tx, tenant, "service_order").await?;
    let opened_at = input.offline_at.unwrap_or(now);
    let warranty_days = input.warranty_days.unwrap_or(90);

    let insert_sql = format!(
        r#"
        INSERT INTO public.service_order (
            tenant_id, id, number, code, status, priority, customer_id, contact_name, contact_phone,
            store_id, warehouse_id, technician_id, attendant_id, service_location, service_address,
            opened_at, promised_at, reported_issue, diagnosis, solution, internal_notes, customer_notes,
            warranty_days, subtotal_products, subtotal_services, discount_amount, other_amount, total,
            paid_amount, stock_reserved, payment_term_id, offline_at,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, 'open', $5, $6, $7, $8,
            $9, $10, $11, $12, $13, $14,
            $15, $16, $17, $18, $19, $20, $21,
            $22, $23, $24, $25, $26, $27,
            0, false, $28, $29,
            $30, $31, $30, $31
        )
        RETURNING {ORDER_COLUMNS}
        "#
    );

    let row: ServiceOrderRow = sqlx::query_as(&insert_sql)
        .bind(tenant)
        .bind(id)
        .bind(number)
        .bind(&code)
        .bind(&input.priority)
        .bind(input.customer_id)
        .bind(opt_trim(input.contact_name.as_deref()))
        .bind(opt_trim(input.contact_phone.as_deref()))
        .bind(store_id)
        .bind(warehouse_id)
        .bind(input.technician_id)
        .bind(attendant_id)
        .bind(&input.service_location)
        .bind(&input.service_address)
        .bind(opened_at)
        .bind(input.promised_at)
        .bind(input.reported_issue.trim())
        .bind(opt_trim(input.diagnosis.as_deref()))
        .bind(opt_trim(input.solution.as_deref()))
        .bind(opt_trim(input.internal_notes.as_deref()))
        .bind(opt_trim(input.customer_notes.as_deref()))
        .bind(warranty_days)
        .bind(sub_products)
        .bind(sub_services)
        .bind(discount)
        .bind(other)
        .bind(total)
        .bind(input.payment_term_id)
        .bind(input.offline_at)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    write_equipments_tx(&mut tx, tenant, caller.user_id, now, id, &input.equipments).await?;
    write_items_tx(&mut tx, tenant, caller.user_id, now, id, &items).await?;
    write_answers_tx(&mut tx, tenant, caller.user_id, now, id, &answers).await?;
    add_history(&mut tx, tenant, caller.user_id, now, id, None, "open", None).await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_ADD,
        &serde_json::json!({ "id": id, "code": &row.code, "status": &row.status, "total": row.total.to_string() }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    let mut resp = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(val) = HeaderValue::from_str(&format!("/v1/service-orders/{id}")) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    Ok(resp)
}

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    request_body = ServiceOrderInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn update_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ServiceOrderInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.update")?;
    validate_order_fields(&input)?;
    validate_equipments(&input.equipments)?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    if !EDITABLE_STATUSES.contains(&existing.status.as_str()) {
        return Err(AppError::invalid_status(&existing.status, "alterar"));
    }

    require_customer(&mut tx, tenant, input.customer_id).await?;
    let (store_id, warehouse_id) = resolve_store_warehouse(
        &mut tx,
        tenant,
        Some(input.store_id),
        input.warehouse_id.or(Some(existing.warehouse_id)),
        false,
        "O depósito deve pertencer à loja da OS.",
    )
    .await?;
    if let Some(tid) = input.technician_id {
        require_member(&mut tx, tenant, tid, "technicianId").await?;
    }
    if let Some(aid) = input.attendant_id {
        require_member(&mut tx, tenant, aid, "attendantId").await?;
    }

    let old_items = load_items_tx(&mut tx, tenant, id).await?;
    let old_parts = parts_from_rows(&old_items);

    let existing_answers: Vec<ServiceOrderAnswerView> = sqlx::query_as(
        r#"
        SELECT id, line, question_id, question, answer_type, answer
        FROM public.service_order_answer
        WHERE tenant_id = $1 AND service_order_id = $2
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *tx)
    .await?;

    let (items, sub_products, sub_services) = prepare_items(&mut tx, tenant, &input.items).await?;
    let discount = scale2(input.discount_amount);
    let other = scale2(input.other_amount);
    let total = compute_order_total(sub_products, sub_services, discount, other)?;
    let answers = check_answers(
        &mut tx,
        tenant,
        &input.answers,
        &existing_answers,
        false,
        false,
    )
    .await?;

    if existing.stock_reserved {
        let new_parts = parts_from_prepared(&items);
        rebalance_reservation(
            &mut tx,
            tenant,
            now,
            existing.warehouse_id,
            &old_parts,
            warehouse_id,
            &new_parts,
        )
        .await?;
    }

    let update_sql = format!(
        r#"
        UPDATE public.service_order
        SET priority = $3, customer_id = $4, contact_name = $5, contact_phone = $6,
            store_id = $7, warehouse_id = $8, technician_id = $9, attendant_id = $10,
            service_location = $11, service_address = $12, promised_at = $13,
            reported_issue = $14, diagnosis = $15, solution = $16,
            internal_notes = $17, customer_notes = $18, warranty_days = $19,
            subtotal_products = $20, subtotal_services = $21, discount_amount = $22,
            other_amount = $23, total = $24, payment_term_id = $25,
            updated_at = $26, updated_by = $27
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );

    let row: ServiceOrderRow = sqlx::query_as(&update_sql)
        .bind(tenant)
        .bind(id)
        .bind(&input.priority)
        .bind(input.customer_id)
        .bind(opt_trim(input.contact_name.as_deref()))
        .bind(opt_trim(input.contact_phone.as_deref()))
        .bind(store_id)
        .bind(warehouse_id)
        .bind(input.technician_id)
        .bind(input.attendant_id.or(existing.attendant_id))
        .bind(&input.service_location)
        .bind(&input.service_address)
        .bind(input.promised_at)
        .bind(input.reported_issue.trim())
        .bind(opt_trim(input.diagnosis.as_deref()))
        .bind(opt_trim(input.solution.as_deref()))
        .bind(opt_trim(input.internal_notes.as_deref()))
        .bind(opt_trim(input.customer_notes.as_deref()))
        .bind(input.warranty_days.unwrap_or(existing.warranty_days))
        .bind(sub_products)
        .bind(sub_services)
        .bind(discount)
        .bind(other)
        .bind(total)
        .bind(input.payment_term_id)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    write_equipments_tx(&mut tx, tenant, caller.user_id, now, id, &input.equipments).await?;
    write_items_tx(&mut tx, tenant, caller.user_id, now, id, &items).await?;
    write_answers_tx(&mut tx, tenant, caller.user_id, now, id, &answers).await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "code": &row.code, "status": &row.status, "total": row.total.to_string() }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/service-orders/{id}",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("service_orders.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    if existing.status != "open" {
        return Err(AppError::invalid_status(&existing.status, "excluir"));
    }

    if existing.stock_reserved {
        let items = load_items_tx(&mut tx, tenant, id).await?;
        release_lines(&mut tx, tenant, now, existing.warehouse_id, &parts_from_rows(&items)).await?;
    }

    let snap = serde_json::json!({
        "id": existing.id,
        "number": existing.number,
        "code": existing.code,
        "status": existing.status,
        "priority": existing.priority,
        "customerId": existing.customer_id,
        "storeId": existing.store_id,
        "warehouseId": existing.warehouse_id,
        "reportedIssue": existing.reported_issue,
        "openedAt": existing.opened_at,
        "warrantyDays": existing.warranty_days,
    });

    sqlx::query("DELETE FROM public.service_order WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_DEL,
        &snap,
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/trash",
    tag = "ServiceOrders",
    params(PageQuery),
    responses((status = 200, body = Vec<RevisionView>)),
    security(("Bearer" = []))
)]
pub async fn trash_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("service_orders.trash")?;
    let (page, size) = query.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/service-orders/trash").into_response())
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/restore",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn restore_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.trash")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let snap: Option<serde_json::Value> = sqlx::query_scalar(
        r#"
        SELECT r.data FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3 AND r.rev_type = 2
          AND r.revision_id = (
              SELECT MAX(x.revision_id) FROM public.audit_record x
              WHERE x.tenant_id = r.tenant_id AND x.entity_type = r.entity_type AND x.entity_id = r.entity_id
          )
        "#,
    )
    .bind(tenant)
    .bind(ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some(data) = snap else {
        return Err(AppError::not_found_because(
            "Registro não encontrado na lixeira.",
        ));
    };

    let number = data.get("number").and_then(|v| v.as_i64()).unwrap_or(0);
    let code = data
        .get("code")
        .and_then(|v| v.as_str())
        .unwrap_or("")
        .to_string();
    let priority = data
        .get("priority")
        .and_then(|v| v.as_str())
        .unwrap_or("normal")
        .to_string();
    let customer_id: Uuid = data
        .get("customerId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok())
        .ok_or_else(|| AppError::conflict("restore_failed", "Snapshot inválido."))?;
    let store_id: Uuid = data
        .get("storeId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok())
        .ok_or_else(|| AppError::conflict("restore_failed", "Snapshot inválido."))?;
    let warehouse_id: Uuid = data
        .get("warehouseId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok())
        .ok_or_else(|| AppError::conflict("restore_failed", "Snapshot inválido."))?;
    let reported_issue = data
        .get("reportedIssue")
        .and_then(|v| v.as_str())
        .unwrap_or("-")
        .to_string();
    let opened_at: DateTime<Utc> = data
        .get("openedAt")
        .and_then(|v| v.as_str())
        .and_then(|s| DateTime::parse_from_rfc3339(s).ok())
        .map(|d| d.with_timezone(&Utc))
        .unwrap_or(now);
    let warranty_days = data
        .get("warrantyDays")
        .and_then(|v| v.as_i64())
        .unwrap_or(90) as i32;

    let insert_sql = format!(
        r#"
        INSERT INTO public.service_order (
            tenant_id, id, number, code, status, priority, customer_id, store_id, warehouse_id,
            attendant_id, service_location, opened_at, reported_issue, warranty_days,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, 'open', $5, $6, $7, $8, $9, 'in_store', $10, $11, $12, $13, $9, $13, $9)
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&insert_sql)
        .bind(tenant)
        .bind(id)
        .bind(number)
        .bind(&code)
        .bind(&priority)
        .bind(customer_id)
        .bind(store_id)
        .bind(warehouse_id)
        .bind(caller.user_id)
        .bind(opened_at)
        .bind(&reported_issue)
        .bind(warranty_days)
        .bind(now)
        .fetch_one(&mut *tx)
        .await?;

    add_history(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        None,
        "open",
        Some("Restaurada da lixeira"),
    )
    .await?;
    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_ADD,
        &serde_json::json!({ "id": id, "code": &row.code, "status": "open" }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/{id}/revisions",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path, description = "ID da ordem de serviço")),
    responses((status = 200, body = Vec<RevisionView>)),
    security(("Bearer" = []))
)]
pub async fn order_revisions(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("service_orders.audit")?;
    let items = list_revisions(&state.db, tenant, ENTITY, id).await?;
    Ok(Json(items))
}

// ---------------------------------------------------------------------------
// Actions: items, equipments, assign, status, approval, complete, deliver, cancel, signature, board, print
// ---------------------------------------------------------------------------

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/items",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = ReplaceItemsInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn replace_items(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ReplaceItemsInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    if !EDITABLE_STATUSES.contains(&existing.status.as_str()) {
        return Err(AppError::invalid_status(&existing.status, "alterar"));
    }

    let old_items = load_items_tx(&mut tx, tenant, id).await?;
    let old_parts = parts_from_rows(&old_items);
    let (items, sub_products, sub_services) = prepare_items(&mut tx, tenant, &input.items).await?;
    let total = compute_order_total(
        sub_products,
        sub_services,
        existing.discount_amount,
        existing.other_amount,
    )?;

    if existing.stock_reserved {
        let new_parts = parts_from_prepared(&items);
        rebalance_reservation(
            &mut tx,
            tenant,
            now,
            existing.warehouse_id,
            &old_parts,
            existing.warehouse_id,
            &new_parts,
        )
        .await?;
    }

    write_items_tx(&mut tx, tenant, caller.user_id, now, id, &items).await?;
    let sql = format!(
        r#"
        UPDATE public.service_order
        SET subtotal_products = $3, subtotal_services = $4, total = $5,
            updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(sub_products)
        .bind(sub_services)
        .bind(total)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "code": &row.code, "total": row.total.to_string() }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/equipments",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = ReplaceEquipmentsInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn replace_equipments(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ReplaceEquipmentsInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.update")?;
    validate_equipments(&input.equipments)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    if !EDITABLE_STATUSES.contains(&existing.status.as_str()) {
        return Err(AppError::invalid_status(&existing.status, "alterar"));
    }

    write_equipments_tx(&mut tx, tenant, caller.user_id, now, id, &input.equipments).await?;
    let sql = format!(
        "UPDATE public.service_order SET updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2 RETURNING {ORDER_COLUMNS}"
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "code": &row.code }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/assign",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = AssignOrderInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn assign_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<AssignOrderInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.assign")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let sql_lock = format!(
        "SELECT {ORDER_COLUMNS} FROM public.service_order WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let existing: ServiceOrderRow = sqlx::query_as(&sql_lock)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;
    if let Some(scope) = caller.store_scope() {
        if !scope.is_empty() && !scope.contains(&existing.store_id) {
            return Err(AppError::not_found());
        }
    }
    if matches!(existing.status.as_str(), "delivered" | "cancelled") {
        return Err(AppError::invalid_status(&existing.status, "atribuir"));
    }
    require_member(&mut tx, tenant, input.technician_id, "technicianId").await?;

    let sql = format!(
        "UPDATE public.service_order SET technician_id = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2 RETURNING {ORDER_COLUMNS}"
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(input.technician_id)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "technicianId": input.technician_id }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/status",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = MoveStatusInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn move_status(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<MoveStatusInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let mut errs = ValidationErrors::default();
    if !matches!(
        input.status.as_str(),
        "diagnosing" | "awaiting_approval" | "in_progress" | "awaiting_parts" | "cancelled"
    ) {
        errs.add("status", "Status inválido.");
    }
    if let Some(ref n) = input.notes {
        if n.chars().count() > 1000 {
            errs.add("notes", "As observações podem ter no máximo 1000 caracteres.");
        }
    }
    errs.check()?;

    if input.status == "cancelled" {
        let reason = input
            .notes
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .unwrap_or("Cancelada")
            .to_string();
        return perform_cancel(&state, &caller, id, reason).await;
    }

    let tenant = caller.allow("service_orders.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    let from = existing.status.as_str();
    let to = input.status.as_str();
    if !valid_transitions(from).contains(&to) {
        return Err(AppError::conflict(
            "invalid_transition",
            format!("A OS não vai de {from} para {to}."),
        ));
    }

    let mut started_at = existing.started_at;
    let mut completed_at = existing.completed_at;
    let mut warranty_until = existing.warranty_until;
    let mut stock_reserved = existing.stock_reserved;
    let mut approval_status = existing.approval_status.clone();

    if from == "completed" {
        if !caller.can("service_orders.complete") {
            return Err(AppError::forbidden(
                "forbidden",
                "Sem permissão para reabrir OS concluída.",
            ));
        }
        return_applied_parts(&mut tx, tenant, caller.user_id, now, id, existing.warehouse_id)
            .await?;
        completed_at = None;
        warranty_until = None;
    }

    if to == "in_progress" {
        if started_at.is_none() {
            started_at = Some(now);
        }
        if !stock_reserved {
            let items = load_items_tx(&mut tx, tenant, id).await?;
            reserve_lines(&mut tx, tenant, now, existing.warehouse_id, &parts_from_rows(&items))
                .await?;
            stock_reserved = true;
        }
    }
    if to == "awaiting_approval" {
        approval_status = Some("pending".to_string());
    }

    let sql = format!(
        r#"
        UPDATE public.service_order
        SET status = $3, started_at = $4, completed_at = $5, warranty_until = $6,
            stock_reserved = $7, approval_status = $8, updated_at = $9, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(to)
        .bind(started_at)
        .bind(completed_at)
        .bind(warranty_until)
        .bind(stock_reserved)
        .bind(&approval_status)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    add_history(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        Some(from),
        to,
        input.notes.as_deref(),
    )
    .await?;
    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "status": to }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/approval",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = ApprovalInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn approve_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ApprovalInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.update")?;
    let mut errs = ValidationErrors::default();
    if let Some(ref name) = input.approved_by_name {
        if name.chars().count() > 255 {
            errs.add(
                "approvedByName",
                "O nome pode ter no máximo 255 caracteres.",
            );
        }
    }
    if let Some(ref ch) = input.channel {
        if !matches!(ch.as_str(), "presencial" | "whatsapp" | "telefone" | "email") {
            errs.add("channel", "Canal de aprovação inválido.");
        }
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    if existing.status != "awaiting_approval" {
        return Err(AppError::invalid_status(&existing.status, "aprovar"));
    }

    let (new_status, approval_status, note) = if input.approved {
        let by = opt_trim(input.approved_by_name.as_deref()).unwrap_or_else(|| "cliente".into());
        ("approved", "approved", format!("Aprovada por {by}"))
    } else {
        (
            "awaiting_approval",
            "rejected",
            "Orçamento recusado".to_string(),
        )
    };

    let sql = format!(
        r#"
        UPDATE public.service_order
        SET status = $3, approval_status = $4, approved_at = $5,
            approved_by_name = $6, approval_channel = $7,
            updated_at = $5, updated_by = $8
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(new_status)
        .bind(approval_status)
        .bind(now)
        .bind(opt_trim(input.approved_by_name.as_deref()))
        .bind(opt_trim(input.channel.as_deref()))
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    add_history(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        Some(&existing.status),
        new_status,
        Some(&note),
    )
    .await?;
    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "status": new_status, "approvalStatus": approval_status }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/complete",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = CompleteServiceOrderInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn complete_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CompleteServiceOrderInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.complete")?;
    let mut errs = ValidationErrors::default();
    if let Some(ref d) = input.diagnosis {
        if d.chars().count() > 5000 {
            errs.add("diagnosis", "O diagnóstico pode ter no máximo 5000 caracteres.");
        }
    }
    if let Some(ref s) = input.solution {
        if s.chars().count() > 5000 {
            errs.add("solution", "A solução pode ter no máximo 5000 caracteres.");
        }
    }
    if let Some(w) = input.warranty_days {
        if !(0..=3650).contains(&w) {
            errs.add("warrantyDays", "A garantia deve ficar entre 0 e 3650 dias.");
        }
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
    let allowed = existing.status == "in_progress"
        || (existing.status == "awaiting_approval"
            && existing.approval_status.as_deref() == Some("rejected"));
    if !allowed {
        return Err(AppError::invalid_status(&existing.status, "concluir"));
    }

    let diagnosis = input
        .diagnosis
        .as_deref()
        .map(str::trim)
        .map(ToOwned::to_owned)
        .or_else(|| existing.diagnosis.clone());
    let solution = input
        .solution
        .as_deref()
        .map(str::trim)
        .map(ToOwned::to_owned)
        .or_else(|| existing.solution.clone());
    let warranty_days = input.warranty_days.unwrap_or(existing.warranty_days);

    let diag_blank = diagnosis.as_deref().map(str::trim).unwrap_or("").is_empty();
    let sol_blank = solution.as_deref().map(str::trim).unwrap_or("").is_empty();
    if diag_blank && sol_blank {
        return Err(AppError::invalid(
            "solution",
            "Informe o diagnóstico ou a solução.",
        ));
    }

    let items = load_items_tx(&mut tx, tenant, id).await?;
    let parts = parts_from_rows(&items);
    if existing.stock_reserved {
        release_lines(&mut tx, tenant, now, existing.warehouse_id, &parts).await?;
    }

    let unapplied_items: Vec<&ServiceOrderItemRow> = items
        .iter()
        .filter(|i| i.kind == "product" && !i.stock_applied)
        .collect();
    if !unapplied_items.is_empty() {
        let source = StockSource::of("service_order", "service_order", id);
        let moved = move_lines(
            &mut tx,
            tenant,
            Some(caller.user_id),
            now,
            existing.warehouse_id,
            DIR_OUT,
            &source,
            &parts,
            false,
        )
        .await?;

        for (n, item) in unapplied_items.iter().enumerate() {
            let unit_cost = if let Some(Some(m)) = moved.get(n) {
                m.unit_cost
            } else {
                sqlx::query_scalar::<_, Decimal>(
                    "SELECT average_cost FROM public.product WHERE tenant_id = $1 AND id = $2",
                )
                .bind(tenant)
                .bind(item.product_id)
                .fetch_optional(&mut *tx)
                .await?
                .unwrap_or(Decimal::ZERO)
            };
            sqlx::query(
                "UPDATE public.service_order_item SET unit_cost = $3, stock_applied = true, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
            )
            .bind(tenant)
            .bind(item.id)
            .bind(unit_cost.round_dp(4))
            .bind(now)
            .bind(caller.user_id)
            .execute(&mut *tx)
            .await?;
        }
    }

    let warranty_until = today_brt() + Duration::days(warranty_days.max(0) as i64);
    let sql = format!(
        r#"
        UPDATE public.service_order
        SET status = 'completed', diagnosis = $3, solution = $4, warranty_days = $5,
            warranty_until = $6, completed_at = $7, stock_reserved = false,
            updated_at = $7, updated_by = $8
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(opt_trim(diagnosis.as_deref()))
        .bind(opt_trim(solution.as_deref()))
        .bind(warranty_days)
        .bind(warranty_until)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    add_history(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        Some(&existing.status),
        "completed",
        None,
    )
    .await?;
    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "status": "completed" }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(&state, tenant, &caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/deliver",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = DeliverServiceOrderInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn deliver_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<DeliverServiceOrderInput>,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.complete")?;

    // Optional base64 signature PNG
    let sig_bytes: Option<Vec<u8>> = if let Some(ref raw) = input.signature {
        let trimmed = raw.trim();
        if trimmed.is_empty() {
            None
        } else {
            let b64 = trimmed
                .split_once(";base64,")
                .map(|(_, rest)| rest)
                .unwrap_or(trimmed);
            let decoded = BASE64_STD.decode(b64).map_err(|_| {
                AppError::invalid("signature", "A assinatura deve ser uma imagem PNG em base64.")
            })?;
            Some(decoded)
        }
    } else {
        None
    };

    let uploaded_sig = if let Some(bytes) = sig_bytes {
        let prefix = format!("{tenant}/service-orders/{id}/signature");
        Some(state.images.upload_image(&prefix, bytes).await?)
    } else {
        None
    };

    let now = now_utc();
    let tx_res: AppResult<(ServiceOrderRow, Option<String>)> = async {
        let mut tx = state.db.begin().await?;
        let mut rev = None;
        let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
        if existing.status != "completed" {
            return Err(AppError::invalid_status(&existing.status, "entregar"));
        }

        let category_code = if existing.subtotal_services >= existing.subtotal_products {
            SERVICES_CATEGORY.to_string()
        } else {
            SALES_CATEGORY.to_string()
        };
        let term_id = input.payment_term_id.or(existing.payment_term_id);
        let charge = Charge {
            source_type: "service_order".to_string(),
            source_id: id,
            label: format!("OS {}", existing.code),
            customer_id: Some(existing.customer_id),
            store_id: existing.store_id,
            issue_date: today_brt(),
            payment_term_id: term_id,
            total: existing.total,
            category_code,
            offline_at: None,
        };

        if input.payments.is_empty() && existing.total > Decimal::ZERO {
            let Some(tid) = term_id else {
                return Err(AppError::invalid(
                    "payments",
                    "Informe os pagamentos ou a condição de pagamento.",
                ));
            };
            if term_installments(&mut tx, tenant, tid).await?.is_none() {
                return Err(AppError::invalid(
                    "payments",
                    "Informe os pagamentos ou a condição de pagamento.",
                ));
            }
            create_term_receivable(&mut tx, &mut rev, tenant, caller.user_id, now, &charge, tid)
                .await?;
        } else if !input.payments.is_empty() {
            let mut specs = Vec::with_capacity(input.payments.len());
            let mut errs = ValidationErrors::default();
            for (idx, p) in input.payments.iter().enumerate() {
                let pm_id = match p.payment_method_id {
                    Some(id) => id,
                    None => {
                        errs.add(
                            format!("payments[{idx}].paymentMethodId"),
                            "Informe a forma de pagamento.",
                        );
                        Uuid::nil()
                    }
                };
                let amt = match p.amount {
                    Some(a) if a > Decimal::ZERO => scale2(a),
                    _ => {
                        errs.add(
                            format!("payments[{idx}].amount"),
                            "Informe um valor maior que zero.",
                        );
                        Decimal::ZERO
                    }
                };
                specs.push(PaymentSpec {
                    payment_method_id: pm_id,
                    amount: amt,
                    installments: p.installments.unwrap_or(1).max(1),
                    received_amount: p.received_amount.map(scale2),
                    first_due_date: p.first_due_date,
                });
            }
            errs.check()?;
            let checked = check_payments(&mut tx, tenant, caller.user_id, &charge, &specs).await?;
            collect_payments(
                &mut tx,
                &mut rev,
                tenant,
                caller.user_id,
                now,
                &charge,
                &specs,
                &checked,
            )
            .await?;

            for (p, spec) in input.payments.iter().zip(specs.iter()) {
                sqlx::query(
                    r#"
                    INSERT INTO public.service_order_payment (
                        tenant_id, id, service_order_id, created_at, created_by,
                        payment_method_id, amount, installments, received_amount,
                        authorization_code, card_brand, pix_txid, first_due_date, notes
                    )
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                    "#,
                )
                .bind(tenant)
                .bind(new_id())
                .bind(id)
                .bind(now)
                .bind(caller.user_id)
                .bind(spec.payment_method_id)
                .bind(spec.amount)
                .bind(spec.installments)
                .bind(spec.received_amount)
                .bind(opt_trim(p.authorization_code.as_deref()))
                .bind(opt_trim(p.card_brand.as_deref()))
                .bind(opt_trim(p.pix_txid.as_deref()))
                .bind(p.first_due_date)
                .bind(opt_trim(p.notes.as_deref()))
                .execute(&mut *tx)
                .await?;
            }
        }

        let prev_sig = if uploaded_sig.is_some() {
            existing.customer_signature_path.clone()
        } else {
            None
        };
        let next_sig = uploaded_sig
            .clone()
            .or(existing.customer_signature_path.clone());

        let sql = format!(
            r#"
            UPDATE public.service_order
            SET status = 'delivered', paid_amount = $3, delivered_at = $4,
                payment_term_id = $5, customer_signature_path = $6,
                updated_at = $4, updated_by = $7
            WHERE tenant_id = $1 AND id = $2
            RETURNING {ORDER_COLUMNS}
            "#
        );
        let row: ServiceOrderRow = sqlx::query_as(&sql)
            .bind(tenant)
            .bind(id)
            .bind(scale2(existing.total))
            .bind(now)
            .bind(term_id)
            .bind(&next_sig)
            .bind(caller.user_id)
            .fetch_one(&mut *tx)
            .await?;

        add_history(
            &mut tx,
            tenant,
            caller.user_id,
            now,
            id,
            Some("completed"),
            "delivered",
            None,
        )
        .await?;
        record_audit(
            &mut tx,
            &mut rev,
            tenant,
            Some(caller.user_id),
            now,
            ENTITY,
            id,
            REV_MOD,
            &serde_json::json!({ "id": id, "status": "delivered" }),
        )
        .await?;
        notify_changes(&mut tx, tenant, "service_order").await?;
        tx.commit().await?;
        Ok((row, prev_sig))
    }
    .await;

    match tx_res {
        Ok((row, prev_sig)) => {
            if let Some(old) = prev_sig {
                state.images.delete(&old).await;
            }
            let view = hydrate_order_view(&state, tenant, &caller, row).await?;
            Ok(Json(view))
        }
        Err(err) => {
            if let Some(key) = uploaded_sig {
                state.images.delete(&key).await;
            }
            Err(err)
        }
    }
}

async fn perform_cancel(
    state: &AppState,
    caller: &Caller,
    id: Uuid,
    reason: String,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.cancel")?;
    let reason = reason.trim().to_string();
    if reason.is_empty() {
        return Err(AppError::invalid("reason", "Informe o motivo do cancelamento."));
    }
    if reason.chars().count() > 1000 {
        return Err(AppError::invalid(
            "reason",
            "O motivo pode ter no máximo 1000 caracteres.",
        ));
    }

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut rev = None;

    let existing = lock_order_visible(&mut tx, tenant, caller, id).await?;
    if matches!(existing.status.as_str(), "delivered" | "cancelled") {
        return Err(AppError::invalid_status(&existing.status, "cancelar"));
    }

    if existing.stock_reserved {
        let items = load_items_tx(&mut tx, tenant, id).await?;
        release_lines(&mut tx, tenant, now, existing.warehouse_id, &parts_from_rows(&items))
            .await?;
    }
    return_applied_parts(&mut tx, tenant, caller.user_id, now, id, existing.warehouse_id).await?;

    let sql = format!(
        r#"
        UPDATE public.service_order
        SET status = 'cancelled', stock_reserved = false, cancelled_at = $3,
            cancel_reason = $4, updated_at = $3, updated_by = $5
        WHERE tenant_id = $1 AND id = $2
        RETURNING {ORDER_COLUMNS}
        "#
    );
    let row: ServiceOrderRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(now)
        .bind(&reason)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    add_history(
        &mut tx,
        tenant,
        caller.user_id,
        now,
        id,
        Some(&existing.status),
        "cancelled",
        Some(&reason),
    )
    .await?;
    record_audit(
        &mut tx,
        &mut rev,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY,
        id,
        REV_MOD,
        &serde_json::json!({ "id": id, "status": "cancelled", "cancelReason": &reason }),
    )
    .await?;
    notify_changes(&mut tx, tenant, "service_order").await?;
    tx.commit().await?;

    let view = hydrate_order_view(state, tenant, caller, row).await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/service-orders/{id}/cancel",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    request_body = CancelSalesOrderInput,
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn cancel_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CancelSalesOrderInput>,
) -> AppResult<Json<ServiceOrderView>> {
    perform_cancel(&state, &caller, id, input.reason.unwrap_or_default()).await
}

#[utoipa::path(
    put,
    path = "/v1/service-orders/{id}/signature",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = ServiceOrderView)),
    security(("Bearer" = []))
)]
pub async fn upload_signature(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    multipart: Multipart,
) -> AppResult<Json<ServiceOrderView>> {
    let tenant = caller.allow("service_orders.update")?;
    let (data, _, fields) = read_multipart_with_fields(multipart).await?;
    let kind = fields.get("kind").map(|s| s.trim()).unwrap_or("");
    let column = match kind {
        "customer" => "customer_signature_path",
        "technician" => "technician_signature_path",
        _ => return Err(AppError::invalid("kind", "Informe customer ou technician.")),
    };

    let prefix = format!("{tenant}/service-orders/{id}/signature");
    let new_key = state.images.upload_image(&prefix, data).await?;
    let now = now_utc();

    let res: AppResult<(ServiceOrderRow, Option<String>)> = async {
        let mut tx = state.db.begin().await?;
        let mut rev = None;
        let existing = lock_order_visible(&mut tx, tenant, &caller, id).await?;
        if existing.status == "cancelled" {
            return Err(AppError::invalid_status("cancelled", "assinar"));
        }
        let prev = if kind == "customer" {
            existing.customer_signature_path.clone()
        } else {
            existing.technician_signature_path.clone()
        };
        let sql = format!(
            "UPDATE public.service_order SET {column} = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2 RETURNING {ORDER_COLUMNS}"
        );
        let row: ServiceOrderRow = sqlx::query_as(&sql)
            .bind(tenant)
            .bind(id)
            .bind(&new_key)
            .bind(now)
            .bind(caller.user_id)
            .fetch_one(&mut *tx)
            .await?;

        record_audit(
            &mut tx,
            &mut rev,
            tenant,
            Some(caller.user_id),
            now,
            ENTITY,
            id,
            REV_MOD,
            &serde_json::json!({ "id": id, "signature": kind }),
        )
        .await?;
        notify_changes(&mut tx, tenant, "service_order").await?;
        tx.commit().await?;
        Ok((row, prev))
    }
    .await;

    match res {
        Ok((row, prev)) => {
            if let Some(old) = prev {
                state.images.delete(&old).await;
            }
            let view = hydrate_order_view(&state, tenant, &caller, row).await?;
            Ok(Json(view))
        }
        Err(err) => {
            state.images.delete(&new_key).await;
            Err(err)
        }
    }
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/board",
    tag = "ServiceOrders",
    responses((status = 200, body = Vec<BoardColumnView>)),
    security(("Bearer" = []))
)]
pub async fn board_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
) -> AppResult<Json<Vec<BoardColumnView>>> {
    let tenant = caller.allow("service_orders.read")?;
    let statuses: Vec<String> = BOARD_STATUSES.iter().map(|s| s.to_string()).collect();

    let push_scope = |qb: &mut QueryBuilder<'_, Postgres>| {
        qb.push(" AND o.status = ANY(");
        qb.push_bind(statuses.clone());
        qb.push(")");
        if !caller.can(VIEW_ALL) {
            qb.push(" AND (o.technician_id = ");
            qb.push_bind(caller.user_id);
            qb.push(" OR o.attendant_id = ");
            qb.push_bind(caller.user_id);
            qb.push(")");
        }
        if let Some(scope) = caller.store_scope() {
            if !scope.is_empty() {
                qb.push(" AND o.store_id = ANY(");
                qb.push_bind(scope.to_vec());
                qb.push(")");
            }
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT o.status, COUNT(*) FROM public.service_order o WHERE o.tenant_id = ");
    count_qb.push_bind(tenant);
    push_scope(&mut count_qb);
    count_qb.push(" GROUP BY o.status");
    let count_rows: Vec<(String, i64)> = count_qb.build_query_as().fetch_all(&state.db).await?;
    let counts: HashMap<String, i64> = count_rows.into_iter().collect();

    #[derive(FromRow)]
    struct CardRow {
        id: Uuid,
        code: String,
        priority: String,
        customer_id: Uuid,
        customer_name: Option<String>,
        technician_id: Option<Uuid>,
        promised_at: Option<DateTime<Utc>>,
        status: String,
        total: Decimal,
    }

    let mut card_qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT id, code, priority, customer_id, customer_name, technician_id, promised_at, status, total
        FROM (
            SELECT o.id, o.code, o.priority, o.customer_id, p.name AS customer_name,
                   o.technician_id, o.promised_at, o.status, o.total, o.number,
                   row_number() OVER (PARTITION BY o.status ORDER BY o.promised_at IS NULL, o.promised_at, o.number) AS pos
            FROM public.service_order o
            LEFT JOIN public.partner p ON p.tenant_id = o.tenant_id AND p.id = o.customer_id
            WHERE o.tenant_id = "#,
    );
    card_qb.push_bind(tenant);
    push_scope(&mut card_qb);
    card_qb.push(") ranked WHERE pos <= 50 ORDER BY promised_at IS NULL, promised_at, number");

    let card_rows: Vec<CardRow> = card_qb.build_query_as().fetch_all(&state.db).await?;
    let mut by_status: HashMap<String, Vec<BoardCardView>> = HashMap::new();
    for r in card_rows {
        let overdue = is_overdue(r.promised_at, &r.status);
        by_status
            .entry(r.status)
            .or_default()
            .push(BoardCardView {
                id: r.id,
                code: r.code,
                priority: r.priority,
                customer_id: r.customer_id,
                customer_name: r.customer_name,
                technician_id: r.technician_id,
                promised_at: r.promised_at,
                overdue,
                total: scale2(r.total),
            });
    }

    let columns = BOARD_STATUSES
        .iter()
        .map(|s| BoardColumnView {
            status: (*s).to_string(),
            count: counts.get(*s).copied().unwrap_or(0),
            orders: by_status.remove(*s).unwrap_or_default(),
        })
        .collect();
    Ok(Json(columns))
}

#[utoipa::path(
    get,
    path = "/v1/service-orders/{id}/print",
    tag = "ServiceOrders",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = ServiceOrderPrintView)),
    security(("Bearer" = []))
)]
pub async fn print_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ServiceOrderPrintView>> {
    let tenant = caller.allow("service_orders.read")?;
    let row = ensure_order_visible_read(&state.db, tenant, &caller, id).await?;
    let view = hydrate_order_view(&state, tenant, &caller, row.clone()).await?;

    let mut conn = state.db.acquire().await?;
    let company = company_party(&mut conn, tenant).await?;
    let store = store_party(&mut conn, tenant, Some(row.store_id)).await?;

    let cust_row: Option<(String, Option<String>, Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT name, document, email, COALESCE(phone, mobile) FROM public.partner WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(row.customer_id)
    .fetch_optional(&mut *conn)
    .await?;

    let mut values = Values::new();
    fill_today(now_utc(), &mut values);
    fill_company(&mut conn, tenant, &mut values).await?;
    fill_store(&mut conn, tenant, Some(row.store_id), &mut values).await?;
    fill_customer(&mut conn, tenant, Some(row.customer_id), &mut values).await?;

    if let Some(ref phone) = row.contact_phone {
        if values.get("cliente.telefone").map(|s| s.is_empty()).unwrap_or(true) {
            values.insert("cliente.telefone".to_string(), format_phone(phone));
        }
    }
    values.insert("os.numero".to_string(), row.code.clone());
    values.insert("os.abertura".to_string(), format_moment(Some(row.opened_at)));
    values.insert(
        "os.previsao".to_string(),
        format_day(row.promised_at.map(crate::core::ids::local_date_brt)),
    );
    values.insert("os.problema".to_string(), row.reported_issue.clone());

    let eq_summary: Vec<String> = view
        .equipments
        .iter()
        .map(|e| {
            let mut parts = vec![e.equipment_type.trim().to_string()];
            if let Some(ref b) = e.brand {
                if !b.trim().is_empty() {
                    parts.push(b.trim().to_string());
                }
            }
            if let Some(ref m) = e.model {
                if !m.trim().is_empty() {
                    parts.push(m.trim().to_string());
                }
            }
            let mut line = parts.join(" ");
            let mut marks = Vec::new();
            if let Some(ref s) = e.serial_number {
                if !s.is_empty() {
                    marks.push(format!("série {s}"));
                }
            }
            if let Some(ref i) = e.imei {
                if !i.is_empty() {
                    marks.push(format!("IMEI {i}"));
                }
            }
            if !marks.is_empty() {
                line.push_str(&format!(" ({})", marks.join(", ")));
            }
            line
        })
        .collect();
    values.insert("os.equipamentos".to_string(), eq_summary.join("; "));
    values.insert("os.garantia_dias".to_string(), row.warranty_days.to_string());
    values.insert("os.total".to_string(), format_money(row.total));
    let total_in_words = in_words(row.total);
    values.insert("os.total_extenso".to_string(), total_in_words.clone());

    let customer = cust_row.map(|(name, document, email, phone)| PrintPartyView {
        name,
        document,
        email,
        phone: row.contact_phone.clone().or(phone),
        address: values
            .get("cliente.endereco")
            .filter(|s| !s.is_empty())
            .cloned(),
        opening_hours: None,
    });

    let contract = filled_contract(&mut conn, tenant, KIND_SERVICE_ORDER, &values).await?;

    Ok(Json(ServiceOrderPrintView {
        company,
        store,
        customer,
        order: view,
        total_in_words,
        contract,
    }))
}

#[cfg(test)]
mod tests {
    use super::questions::{NO_ANSWER, YES_ANSWER, normalize_answer};
    use super::*;

    #[test]
    fn answer_normalization_matches_go() {
        assert_eq!(normalize_answer("yes_no", &[], "sim"), Some(YES_ANSWER.into()));
        assert_eq!(normalize_answer("yes_no", &[], "TRUE"), Some(YES_ANSWER.into()));
        assert_eq!(normalize_answer("yes_no", &[], "nao"), Some(NO_ANSWER.into()));
        assert_eq!(normalize_answer("yes_no", &[], "Não"), Some(NO_ANSWER.into()));
        assert_eq!(normalize_answer("yes_no", &[], "talvez"), None);

        let opts = vec!["Intacto".to_string(), "Arranhado".to_string()];
        assert_eq!(
            normalize_answer("choice", &opts, "  arranhado "),
            Some("Arranhado".into())
        );
        assert_eq!(normalize_answer("choice", &opts, "Quebrado"), None);
    }

    #[test]
    fn service_order_transitions_match_spec() {
        assert!(valid_transitions("open").contains(&"in_progress"));
        assert!(valid_transitions("completed").contains(&"in_progress"));
        assert!(valid_transitions("delivered").is_empty());
        assert!(valid_transitions("cancelled").is_empty());
    }
}
