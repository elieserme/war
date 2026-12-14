use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post},
};
use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgConnection, Postgres, QueryBuilder, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, next_document_number,
        record_audit,
    },
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, only_digits, today_brt},
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::finance::service::{
    Due, NewTitle, PURCHASES_CATEGORY, cancel_title_in_memory, category_by_code,
    create_document_title, fmt_dec2, load_title, persist_title_and_installments, require_category,
    scale2, split_by_term, term_installments,
};
use crate::routes::sales::print::{
    PrintPartyView, company_party, in_words, partner_party, store_party,
};
use crate::routes::stock::service::{
    DIR_IN, DIR_OUT, StockLine, StockSource, move_lines, require_warehouse,
    resolve_store_warehouse,
};

const ENTITY_ORDER: &str = "PurchaseOrder";
const ENTITY_RECEIPT: &str = "PurchaseReceipt";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Purchase orders
        .route(
            "/v1/purchase-orders",
            get(list_orders).post(create_order),
        )
        .route("/v1/purchase-orders/trash", get(trash_orders))
        .route(
            "/v1/purchase-orders/{id}",
            get(get_order).put(update_order).delete(delete_order),
        )
        .route("/v1/purchase-orders/{id}/send", post(send_order))
        .route("/v1/purchase-orders/{id}/cancel", post(cancel_order))
        .route("/v1/purchase-orders/{id}/receive", post(receive_order))
        .route("/v1/purchase-orders/{id}/print", get(print_order))
        .route("/v1/purchase-orders/{id}/revisions", get(revisions_order))
        // Purchase receipts
        .route(
            "/v1/purchase-receipts",
            get(list_receipts).post(create_receipt),
        )
        .route("/v1/purchase-receipts/trash", get(trash_receipts))
        .route(
            "/v1/purchase-receipts/{id}",
            get(get_receipt).put(update_receipt).delete(delete_receipt),
        )
        .route("/v1/purchase-receipts/{id}/confirm", post(confirm_receipt))
        .route("/v1/purchase-receipts/{id}/cancel", post(cancel_receipt))
        .route(
            "/v1/purchase-receipts/{id}/revisions",
            get(revisions_receipt),
        )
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

fn created_response<T: Serialize>(location: String, body: T) -> Response {
    let mut resp = (StatusCode::CREATED, Json(body)).into_response();
    if let Ok(val) = HeaderValue::from_str(&location) {
        resp.headers_mut().insert(header::LOCATION, val);
    }
    resp
}

fn invalid_status(status: &str, action: &str) -> AppError {
    AppError::conflict(
        "invalid_status",
        format!("Não é possível {action} com status '{status}'."),
    )
}

fn require_draft(status: &str) -> AppResult<()> {
    if status != "draft" {
        return Err(AppError::conflict(
            "invalid_status",
            format!(
                "Só é possível alterar ou excluir registros em 'draft' (atual: '{status}')."
            ),
        ));
    }
    Ok(())
}

/// Splits `amount` across items proportionally to `totals` (or `quantities` if all totals are 0);
/// the last item takes any rounding remainder.
pub fn apportion(
    amount: Decimal,
    totals: &[Decimal],
    quantities: &[Decimal],
) -> Vec<Decimal> {
    let totals_sum: Decimal = totals.iter().copied().sum();
    let weights = if totals_sum > Decimal::ZERO {
        totals
    } else {
        quantities
    };
    let base: Decimal = weights.iter().copied().sum();
    let mut given = Decimal::ZERO;
    let mut shares = Vec::with_capacity(weights.len());
    for (i, &w) in weights.iter().enumerate() {
        let share = if i + 1 == weights.len() {
            scale2(amount - given)
        } else if base.is_zero() {
            Decimal::ZERO
        } else {
            scale2((amount * w) / base)
        };
        given += share;
        shares.push(share);
    }
    shares
}

fn entry_cost(total: Decimal, apportioned: Decimal, quantity: Decimal) -> Decimal {
    if quantity.is_zero() {
        Decimal::ZERO
    } else {
        scale4((total + apportioned) / quantity)
    }
}

async fn require_supplier(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Option<Uuid>,
) -> AppResult<Uuid> {
    let Some(sid) = id else {
        return Err(AppError::invalid("supplierId", "Fornecedor não encontrado."));
    };
    let row: Option<(bool, bool)> = sqlx::query_as(
        "SELECT is_supplier, active FROM public.partner WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(sid)
    .fetch_optional(&mut **tx)
    .await?;
    match row {
        None => Err(AppError::invalid("supplierId", "Fornecedor não encontrado.")),
        Some((true, true)) => Ok(sid),
        Some(_) => Err(AppError::invalid(
            "supplierId",
            "O parceiro não é um fornecedor ativo.",
        )),
    }
}

async fn require_payment_term(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Option<Uuid>,
) -> AppResult<()> {
    let Some(tid) = id else {
        return Ok(());
    };
    let ok: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.payment_term WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(tid)
    .fetch_one(&mut **tx)
    .await?;
    if !ok {
        return Err(AppError::invalid(
            "paymentTermId",
            "Condição de pagamento não encontrada.",
        ));
    }
    Ok(())
}

async fn product_name(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
    index: usize,
) -> AppResult<String> {
    let name: Option<String> =
        sqlx::query_scalar("SELECT name FROM public.product WHERE tenant_id = $1 AND id = $2")
            .bind(tenant)
            .bind(id)
            .fetch_optional(&mut **tx)
            .await?;
    name.ok_or_else(|| {
        AppError::invalid(
            format!("items[{index}].productId"),
            "Produto não encontrado.",
        )
    })
}

// ============================================================================
// PURCHASE ORDERS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct OrderRow {
    id: Uuid,
    number: i64,
    code: String,
    supplier_id: Uuid,
    store_id: Uuid,
    warehouse_id: Uuid,
    status: String,
    issue_date: NaiveDate,
    expected_date: Option<NaiveDate>,
    payment_term_id: Option<Uuid>,
    subtotal: Decimal,
    discount_amount: Decimal,
    freight_amount: Decimal,
    other_costs: Decimal,
    total: Decimal,
    notes: Option<String>,
    internal_notes: Option<String>,
    sent_at: Option<DateTime<Utc>>,
    cancelled_at: Option<DateTime<Utc>>,
    cancel_reason: Option<String>,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
struct OrderItemRow {
    id: Uuid,
    purchase_order_id: Uuid,
    line: i16,
    product_id: Uuid,
    description: String,
    supplier_sku: Option<String>,
    quantity: Decimal,
    received_quantity: Decimal,
    unit_cost: Decimal,
    discount_amount: Decimal,
    total: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderItemView {
    pub id: Uuid,
    pub line: i16,
    pub product_id: Uuid,
    pub description: String,
    pub supplier_sku: Option<String>,
    pub quantity: String,
    pub received_quantity: String,
    pub unit_cost: String,
    pub discount_amount: String,
    pub total: String,
}

impl From<&OrderItemRow> for PurchaseOrderItemView {
    fn from(r: &OrderItemRow) -> Self {
        Self {
            id: r.id,
            line: r.line,
            product_id: r.product_id,
            description: r.description.clone(),
            supplier_sku: r.supplier_sku.clone(),
            quantity: fmt_dec4(r.quantity),
            received_quantity: fmt_dec4(r.received_quantity),
            unit_cost: fmt_dec4(r.unit_cost),
            discount_amount: fmt_dec2(r.discount_amount),
            total: fmt_dec2(r.total),
        }
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub supplier_id: Uuid,
    pub store_id: Uuid,
    pub warehouse_id: Uuid,
    pub status: String,
    pub issue_date: NaiveDate,
    pub expected_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    pub subtotal: String,
    pub discount_amount: String,
    pub freight_amount: String,
    pub other_costs: String,
    pub total: String,
    pub notes: Option<String>,
    pub internal_notes: Option<String>,
    pub sent_at: Option<DateTime<Utc>>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
    pub items: Vec<PurchaseOrderItemView>,
}

impl PurchaseOrderView {
    fn from_parts(o: OrderRow, items: &[OrderItemRow]) -> Self {
        Self {
            id: o.id,
            number: o.number,
            code: o.code,
            supplier_id: o.supplier_id,
            store_id: o.store_id,
            warehouse_id: o.warehouse_id,
            status: o.status,
            issue_date: o.issue_date,
            expected_date: o.expected_date,
            payment_term_id: o.payment_term_id,
            subtotal: fmt_dec2(o.subtotal),
            discount_amount: fmt_dec2(o.discount_amount),
            freight_amount: fmt_dec2(o.freight_amount),
            other_costs: fmt_dec2(o.other_costs),
            total: fmt_dec2(o.total),
            notes: o.notes,
            internal_notes: o.internal_notes,
            sent_at: o.sent_at,
            cancelled_at: o.cancelled_at,
            cancel_reason: o.cancel_reason,
            created_at: o.created_at,
            updated_at: o.updated_at,
            items: items.iter().map(PurchaseOrderItemView::from).collect(),
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderItemInput {
    pub product_id: Option<Uuid>,
    pub description: Option<String>,
    pub supplier_sku: Option<String>,
    pub quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub discount_amount: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderInput {
    pub supplier_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    pub expected_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    pub freight_amount: Option<Decimal>,
    pub other_costs: Option<Decimal>,
    pub notes: Option<String>,
    pub internal_notes: Option<String>,
    pub items: Option<Vec<PurchaseOrderItemInput>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderQuery {
    pub q: Option<String>,
    pub status: Option<String>,
    pub supplier_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CancelOrderInput {
    pub reason: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseOrderPrintView {
    pub company: Option<PrintPartyView>,
    pub store: Option<PrintPartyView>,
    pub supplier: Option<PrintPartyView>,
    pub order: PurchaseOrderView,
    pub payment_term: Option<String>,
    pub total_in_words: String,
}

const ORDER_COLS: &str = "id, number, code, supplier_id, store_id, warehouse_id, status, issue_date, \
    expected_date, payment_term_id, subtotal, discount_amount, freight_amount, other_costs, total, \
    notes, internal_notes, sent_at, cancelled_at, cancel_reason, created_at, updated_at";

async fn load_order(
    conn: &mut PgConnection,
    tenant: &str,
    id: Uuid,
    for_update: bool,
) -> AppResult<Option<(OrderRow, Vec<OrderItemRow>)>> {
    let suffix = if for_update { " FOR UPDATE" } else { "" };
    let sql = format!(
        "SELECT {ORDER_COLS} FROM public.purchase_order WHERE tenant_id = $1 AND id = $2{suffix}"
    );
    let Some(order) = sqlx::query_as::<_, OrderRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };
    let items: Vec<OrderItemRow> = sqlx::query_as(
        r#"
        SELECT id, purchase_order_id, line, product_id, description, supplier_sku,
               quantity, received_quantity, unit_cost, discount_amount, total
        FROM public.purchase_order_item
        WHERE tenant_id = $1 AND purchase_order_id = $2
        ORDER BY line, id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *conn)
    .await?;
    Ok(Some((order, items)))
}

struct PreparedOrderItem {
    line: i16,
    product_id: Uuid,
    description: String,
    supplier_sku: Option<String>,
    quantity: Decimal,
    unit_cost: Decimal,
    discount_amount: Decimal,
    total: Decimal,
}

struct PreparedOrder {
    supplier_id: Uuid,
    store_id: Uuid,
    warehouse_id: Uuid,
    issue_date: NaiveDate,
    expected_date: Option<NaiveDate>,
    payment_term_id: Option<Uuid>,
    subtotal: Decimal,
    discount_amount: Decimal,
    freight_amount: Decimal,
    other_costs: Decimal,
    total: Decimal,
    notes: Option<String>,
    internal_notes: Option<String>,
    items: Vec<PreparedOrderItem>,
}

async fn validate_order(
    tx: &mut Transaction<'_, Postgres>,
    caller: &Caller,
    tenant: &str,
    input: &PurchaseOrderInput,
) -> AppResult<PreparedOrder> {
    let mut errs = ValidationErrors::new();
    if input.supplier_id.is_none() {
        errs.add("supplierId", "não deve ser nulo");
    }
    if input.store_id.is_none() {
        errs.add("storeId", "não deve ser nulo");
    }
    let freight = scale2(input.freight_amount.unwrap_or(Decimal::ZERO));
    if freight < Decimal::ZERO {
        errs.add("freightAmount", "deve ser maior ou igual a zero");
    }
    let other_costs = scale2(input.other_costs.unwrap_or(Decimal::ZERO));
    if other_costs < Decimal::ZERO {
        errs.add("otherCosts", "deve ser maior ou igual a zero");
    }
    let notes = trim_opt(input.notes.as_deref());
    if let Some(ref n) = notes {
        if n.chars().count() > 5000 {
            errs.add("notes", "tamanho deve ser no máximo 5000");
        }
    }
    let internal_notes = trim_opt(input.internal_notes.as_deref());
    if let Some(ref n) = internal_notes {
        if n.chars().count() > 5000 {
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
                match item.unit_cost {
                    None => errs.add(format!("items[{i}].unitCost"), "não deve ser nulo"),
                    Some(c) if c < Decimal::ZERO => errs.add(
                        format!("items[{i}].unitCost"),
                        "deve ser maior ou igual a zero",
                    ),
                    _ => {}
                }
                if let Some(d) = item.discount_amount {
                    if d < Decimal::ZERO {
                        errs.add(
                            format!("items[{i}].discountAmount"),
                            "deve ser maior ou igual a zero",
                        );
                    }
                }
                if let Some(ref desc) = item.description {
                    if desc.trim().chars().count() > 255 {
                        errs.add(
                            format!("items[{i}].description"),
                            "tamanho deve ser no máximo 255",
                        );
                    }
                }
                if let Some(ref sku) = item.supplier_sku {
                    if sku.trim().chars().count() > 60 {
                        errs.add(
                            format!("items[{i}].supplierSku"),
                            "tamanho deve ser no máximo 60",
                        );
                    }
                }
            }
        }
    }
    errs.check()?;

    let store_id = input.store_id.unwrap();
    if !caller.allowed_store(store_id) {
        return Err(AppError::forbidden(
            "store_forbidden",
            "Você não tem acesso a esta loja.",
        ));
    }

    let supplier_id = require_supplier(tx, tenant, input.supplier_id).await?;
    let (store_id, warehouse_id) = resolve_store_warehouse(
        tx,
        tenant,
        Some(store_id),
        input.warehouse_id,
        false,
        "O depósito deve ser da loja do pedido.",
    )
    .await?;
    require_payment_term(tx, tenant, input.payment_term_id).await?;

    let issue_date = input.issue_date.unwrap_or_else(today_brt);
    if let Some(exp) = input.expected_date {
        if exp < issue_date {
            return Err(AppError::invalid(
                "expectedDate",
                "A previsão deve ser depois da emissão.",
            ));
        }
    }

    let mut subtotal = Decimal::ZERO;
    let mut discount_sum = Decimal::ZERO;
    let mut prepared_items = Vec::new();
    for (i, item) in input.items.as_ref().unwrap().iter().enumerate() {
        let pid = item.product_id.unwrap();
        let pname = product_name(tx, tenant, pid, i).await?;
        let desc = trim_opt(item.description.as_deref()).unwrap_or(pname);
        let qty = scale4(item.quantity.unwrap());
        let unit_cost = scale4(item.unit_cost.unwrap());
        let disc = scale2(item.discount_amount.unwrap_or(Decimal::ZERO));
        let gross = scale2(qty * unit_cost);
        if disc > gross {
            return Err(AppError::invalid(
                format!("items[{i}].discountAmount"),
                "O desconto não pode ser maior que o valor do item.",
            ));
        }
        let item_total = scale2(gross - disc);
        subtotal += gross;
        discount_sum += disc;
        prepared_items.push(PreparedOrderItem {
            line: (i + 1) as i16,
            product_id: pid,
            description: desc,
            supplier_sku: trim_opt(item.supplier_sku.as_deref()),
            quantity: qty,
            unit_cost,
            discount_amount: disc,
            total: item_total,
        });
    }

    let subtotal = scale2(subtotal);
    let discount_amount = scale2(discount_sum);
    let total = scale2(subtotal - discount_amount + freight + other_costs);

    Ok(PreparedOrder {
        supplier_id,
        store_id,
        warehouse_id,
        issue_date,
        expected_date: input.expected_date,
        payment_term_id: input.payment_term_id,
        subtotal,
        discount_amount,
        freight_amount: freight,
        other_costs,
        total,
        notes,
        internal_notes,
        items: prepared_items,
    })
}

#[utoipa::path(
    get,
    path = "/v1/purchase-orders",
    tag = "PurchaseOrder",
    params(PurchaseOrderQuery),
    responses((status = 200, body = [PurchaseOrderView])),
    security(("Bearer" = []))
)]
pub async fn list_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<PurchaseOrderQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_orders.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;
    let scope = caller.store_scope();

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(scope) = scope {
            if !scope.is_empty() {
                qb.push(" AND store_id = ANY(")
                    .push_bind(scope.to_vec())
                    .push(")");
            }
        }
        if let Some(ref st) = trim_opt(q.status.as_deref()) {
            qb.push(" AND status = ").push_bind(st.clone());
        }
        if let Some(sid) = q.supplier_id {
            qb.push(" AND supplier_id = ").push_bind(sid);
        }
        if let Some(st) = q.store_id {
            qb.push(" AND store_id = ").push_bind(st);
        }
        if let Some(wh) = q.warehouse_id {
            qb.push(" AND warehouse_id = ").push_bind(wh);
        }
        if let Some(ref text) = trim_opt(q.q.as_deref()) {
            let pat = search_pattern(text);
            qb.push(" AND (unaccent(code) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(notes,'')) ILIKE unaccent(")
                .push_bind(pat)
                .push(") ESCAPE '\\')");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.purchase_order WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {ORDER_COLS} FROM public.purchase_order WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let orders: Vec<OrderRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let order_ids: Vec<Uuid> = orders.iter().map(|o| o.id).collect();
    let mut items_map: HashMap<Uuid, Vec<OrderItemRow>> = HashMap::new();
    if !order_ids.is_empty() {
        let rows: Vec<OrderItemRow> = sqlx::query_as(
            r#"
            SELECT id, purchase_order_id, line, product_id, description, supplier_sku,
                   quantity, received_quantity, unit_cost, discount_amount, total
            FROM public.purchase_order_item
            WHERE tenant_id = $1 AND purchase_order_id = ANY($2)
            ORDER BY line, id
            "#,
        )
        .bind(tenant)
        .bind(&order_ids)
        .fetch_all(&state.db)
        .await?;
        for r in rows {
            items_map.entry(r.purchase_order_id).or_default().push(r);
        }
    }

    let items: Vec<PurchaseOrderView> = orders
        .into_iter()
        .map(|o| {
            let list = items_map.remove(&o.id).unwrap_or_default();
            PurchaseOrderView::from_parts(o, &list)
        })
        .collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/purchase-orders").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/purchase-orders/{id}",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseOrderView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseOrderView>> {
    let tenant = caller.allow("purchase_orders.read")?;
    let mut conn = state.db.acquire().await?;
    let Some((order, items)) = load_order(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    Ok(Json(PurchaseOrderView::from_parts(order, &items)))
}

#[utoipa::path(
    post,
    path = "/v1/purchase-orders",
    tag = "PurchaseOrder",
    request_body = PurchaseOrderInput,
    responses((status = 201, body = PurchaseOrderView)),
    security(("Bearer" = []))
)]
pub async fn create_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<PurchaseOrderInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_orders.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let prep = validate_order(&mut tx, &caller, tenant, &input).await?;
    let (number, code) = next_document_number(&mut tx, tenant, "purchase_order").await?;
    let id = new_id();

    sqlx::query(
        r#"
        INSERT INTO public.purchase_order (
            tenant_id, id, number, code, supplier_id, store_id, warehouse_id, status,
            issue_date, expected_date, payment_term_id, subtotal, discount_amount,
            freight_amount, other_costs, total, notes, internal_notes,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, 'draft',
            $8, $9, $10, $11, $12,
            $13, $14, $15, $16, $17,
            $18, $19, $18, $19
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(prep.supplier_id)
    .bind(prep.store_id)
    .bind(prep.warehouse_id)
    .bind(prep.issue_date)
    .bind(prep.expected_date)
    .bind(prep.payment_term_id)
    .bind(prep.subtotal)
    .bind(prep.discount_amount)
    .bind(prep.freight_amount)
    .bind(prep.other_costs)
    .bind(prep.total)
    .bind(&prep.notes)
    .bind(&prep.internal_notes)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let mut item_rows = Vec::with_capacity(prep.items.len());
    for item in prep.items {
        let item_id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.purchase_order_item (
                tenant_id, id, purchase_order_id, line, product_id, description, supplier_sku,
                quantity, received_quantity, unit_cost, discount_amount, total,
                created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6, $7,
                $8, 0, $9, $10, $11,
                $12, $13, $12, $13
            )
            "#,
        )
        .bind(tenant)
        .bind(item_id)
        .bind(id)
        .bind(item.line)
        .bind(item.product_id)
        .bind(&item.description)
        .bind(&item.supplier_sku)
        .bind(item.quantity)
        .bind(item.unit_cost)
        .bind(item.discount_amount)
        .bind(item.total)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        item_rows.push(OrderItemRow {
            id: item_id,
            purchase_order_id: id,
            line: item.line,
            product_id: item.product_id,
            description: item.description,
            supplier_sku: item.supplier_sku,
            quantity: item.quantity,
            received_quantity: Decimal::ZERO,
            unit_cost: item.unit_cost,
            discount_amount: item.discount_amount,
            total: item.total,
        });
    }

    let view = PurchaseOrderView::from_parts(
        OrderRow {
            id,
            number,
            code,
            supplier_id: prep.supplier_id,
            store_id: prep.store_id,
            warehouse_id: prep.warehouse_id,
            status: "draft".to_string(),
            issue_date: prep.issue_date,
            expected_date: prep.expected_date,
            payment_term_id: prep.payment_term_id,
            subtotal: prep.subtotal,
            discount_amount: prep.discount_amount,
            freight_amount: prep.freight_amount,
            other_costs: prep.other_costs,
            total: prep.total,
            notes: prep.notes,
            internal_notes: prep.internal_notes,
            sent_at: None,
            cancelled_at: None,
            cancel_reason: None,
            created_at: Some(now),
            updated_at: Some(now),
        },
        &item_rows,
    );
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_ORDER,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(format!("/v1/purchase-orders/{id}"), view))
}

#[utoipa::path(
    put,
    path = "/v1/purchase-orders/{id}",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    request_body = PurchaseOrderInput,
    responses((status = 200, body = PurchaseOrderView)),
    security(("Bearer" = []))
)]
pub async fn update_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<PurchaseOrderInput>,
) -> AppResult<Json<PurchaseOrderView>> {
    let tenant = caller.allow("purchase_orders.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((existing, _)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(existing.store_id) {
        return Err(AppError::not_found());
    }
    require_draft(&existing.status)?;
    let prep = validate_order(&mut tx, &caller, tenant, &input).await?;

    sqlx::query(
        r#"
        UPDATE public.purchase_order
        SET supplier_id = $3, store_id = $4, warehouse_id = $5, issue_date = $6,
            expected_date = $7, payment_term_id = $8, subtotal = $9, discount_amount = $10,
            freight_amount = $11, other_costs = $12, total = $13, notes = $14,
            internal_notes = $15, updated_at = $16, updated_by = $17
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(prep.supplier_id)
    .bind(prep.store_id)
    .bind(prep.warehouse_id)
    .bind(prep.issue_date)
    .bind(prep.expected_date)
    .bind(prep.payment_term_id)
    .bind(prep.subtotal)
    .bind(prep.discount_amount)
    .bind(prep.freight_amount)
    .bind(prep.other_costs)
    .bind(prep.total)
    .bind(&prep.notes)
    .bind(&prep.internal_notes)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    sqlx::query(
        "DELETE FROM public.purchase_order_item WHERE tenant_id = $1 AND purchase_order_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;

    let mut item_rows = Vec::with_capacity(prep.items.len());
    for item in prep.items {
        let item_id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.purchase_order_item (
                tenant_id, id, purchase_order_id, line, product_id, description, supplier_sku,
                quantity, received_quantity, unit_cost, discount_amount, total,
                created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6, $7,
                $8, 0, $9, $10, $11,
                $12, $13, $12, $13
            )
            "#,
        )
        .bind(tenant)
        .bind(item_id)
        .bind(id)
        .bind(item.line)
        .bind(item.product_id)
        .bind(&item.description)
        .bind(&item.supplier_sku)
        .bind(item.quantity)
        .bind(item.unit_cost)
        .bind(item.discount_amount)
        .bind(item.total)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        item_rows.push(OrderItemRow {
            id: item_id,
            purchase_order_id: id,
            line: item.line,
            product_id: item.product_id,
            description: item.description,
            supplier_sku: item.supplier_sku,
            quantity: item.quantity,
            received_quantity: Decimal::ZERO,
            unit_cost: item.unit_cost,
            discount_amount: item.discount_amount,
            total: item.total,
        });
    }

    let view = PurchaseOrderView::from_parts(
        OrderRow {
            id,
            number: existing.number,
            code: existing.code,
            supplier_id: prep.supplier_id,
            store_id: prep.store_id,
            warehouse_id: prep.warehouse_id,
            status: existing.status,
            issue_date: prep.issue_date,
            expected_date: prep.expected_date,
            payment_term_id: prep.payment_term_id,
            subtotal: prep.subtotal,
            discount_amount: prep.discount_amount,
            freight_amount: prep.freight_amount,
            other_costs: prep.other_costs,
            total: prep.total,
            notes: prep.notes,
            internal_notes: prep.internal_notes,
            sent_at: existing.sent_at,
            cancelled_at: existing.cancelled_at,
            cancel_reason: existing.cancel_reason,
            created_at: existing.created_at,
            updated_at: Some(now),
        },
        &item_rows,
    );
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
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/purchase-orders/{id}",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("purchase_orders.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((existing, items)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(existing.store_id) {
        return Err(AppError::not_found());
    }
    require_draft(&existing.status)?;
    let snap = serde_json::to_value(PurchaseOrderView::from_parts(existing, &items))
        .unwrap_or_default();
    sqlx::query(
        "DELETE FROM public.purchase_order_item WHERE tenant_id = $1 AND purchase_order_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;
    sqlx::query("DELETE FROM public.purchase_order WHERE tenant_id = $1 AND id = $2")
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
    path = "/v1/purchase-orders/{id}/send",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseOrderView)),
    security(("Bearer" = []))
)]
pub async fn send_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseOrderView>> {
    let tenant = caller.allow("purchase_orders.approve")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    if order.status != "draft" {
        return Err(invalid_status(&order.status, "enviar"));
    }
    order.status = "sent".to_string();
    order.sent_at = Some(now);
    order.updated_at = Some(now);
    sqlx::query(
        r#"
        UPDATE public.purchase_order
        SET status = 'sent', sent_at = $3, updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;
    let view = PurchaseOrderView::from_parts(order, &items);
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
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/purchase-orders/{id}/cancel",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    request_body = CancelOrderInput,
    responses((status = 200, body = PurchaseOrderView)),
    security(("Bearer" = []))
)]
pub async fn cancel_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<CancelOrderInput>,
) -> AppResult<Json<PurchaseOrderView>> {
    let reason = trim_opt(input.reason.as_deref()).unwrap_or_default();
    let mut errs = ValidationErrors::new();
    if reason.is_empty() {
        errs.add("reason", "não deve estar em branco");
    } else if reason.chars().count() > 1000 {
        errs.add("reason", "tamanho deve ser no máximo 1000");
    }
    errs.check()?;

    let tenant = caller.allow("purchase_orders.approve")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut order, items)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    if order.status != "draft" && order.status != "sent" {
        return Err(invalid_status(&order.status, "cancelar"));
    }
    order.status = "cancelled".to_string();
    order.cancelled_at = Some(now);
    order.cancel_reason = Some(reason.clone());
    order.updated_at = Some(now);
    sqlx::query(
        r#"
        UPDATE public.purchase_order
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
    let view = PurchaseOrderView::from_parts(order, &items);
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
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/purchase-orders/{id}/receive",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 201, body = PurchaseReceiptView)),
    security(("Bearer" = []))
)]
pub async fn receive_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_receipts.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((order, order_items)) = load_order(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    if order.status != "sent" && order.status != "partially_received" {
        return Err(invalid_status(&order.status, "receber"));
    }

    let confirmed_exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.purchase_receipt WHERE tenant_id = $1 AND purchase_order_id = $2 AND status = 'confirmed')",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;

    let freight = if confirmed_exists {
        Decimal::ZERO
    } else {
        order.freight_amount
    };
    let other_costs = if confirmed_exists {
        Decimal::ZERO
    } else {
        order.other_costs
    };

    let (number, code) = next_document_number(&mut tx, tenant, "purchase_receipt").await?;
    let receipt_id = new_id();

    let mut subtotal = Decimal::ZERO;
    let mut discount_sum = Decimal::ZERO;
    let mut item_totals = Vec::new();
    let mut quantities = Vec::new();
    let mut raw_items = Vec::new();
    for oi in &order_items {
        let left = oi.quantity - oi.received_quantity;
        if left <= Decimal::ZERO {
            continue;
        }
        let qty = scale4(left);
        let disc = if oi.quantity.is_zero() {
            Decimal::ZERO
        } else {
            scale2((oi.discount_amount * left) / oi.quantity)
        };
        let gross = scale2(qty * oi.unit_cost);
        let item_total = scale2(gross - disc);
        subtotal += gross;
        discount_sum += disc;
        item_totals.push(item_total);
        quantities.push(qty);
        raw_items.push((oi, qty, disc, item_total));
    }
    let shares = apportion(freight + other_costs, &item_totals, &quantities);
    let subtotal = scale2(subtotal);
    let discount_amount = scale2(discount_sum);
    let total = scale2(subtotal - discount_amount + freight + other_costs);

    sqlx::query(
        r#"
        INSERT INTO public.purchase_receipt (
            tenant_id, id, number, code, purchase_order_id, supplier_id, warehouse_id, status,
            subtotal, discount_amount, freight_amount, other_costs, total,
            generate_payable, payment_term_id, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, 'draft',
            $8, $9, $10, $11, $12,
            true, $13, $14, $15, $14, $15
        )
        "#,
    )
    .bind(tenant)
    .bind(receipt_id)
    .bind(number)
    .bind(&code)
    .bind(id)
    .bind(order.supplier_id)
    .bind(order.warehouse_id)
    .bind(subtotal)
    .bind(discount_amount)
    .bind(freight)
    .bind(other_costs)
    .bind(total)
    .bind(order.payment_term_id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let mut receipt_items = Vec::with_capacity(raw_items.len());
    for ((oi, qty, disc, item_total), share) in raw_items.into_iter().zip(shares.into_iter()) {
        let item_id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.purchase_receipt_item (
                tenant_id, id, receipt_id, purchase_order_item_id, product_id, description,
                quantity, unit_cost, discount_amount, apportioned_costs, total,
                update_sale_price, new_sale_price, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6,
                $7, $8, $9, $10, $11,
                false, NULL, $12, $13, $12, $13
            )
            "#,
        )
        .bind(tenant)
        .bind(item_id)
        .bind(receipt_id)
        .bind(oi.id)
        .bind(oi.product_id)
        .bind(&oi.description)
        .bind(qty)
        .bind(oi.unit_cost)
        .bind(disc)
        .bind(share)
        .bind(item_total)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        receipt_items.push(ReceiptItemRow {
            id: item_id,
            receipt_id,
            purchase_order_item_id: Some(oi.id),
            product_id: oi.product_id,
            description: oi.description.clone(),
            quantity: qty,
            unit_cost: oi.unit_cost,
            discount_amount: disc,
            apportioned_costs: share,
            total: item_total,
            update_sale_price: false,
            new_sale_price: None,
        });
    }

    let view = PurchaseReceiptView::from_parts(
        ReceiptRow {
            id: receipt_id,
            number,
            code,
            purchase_order_id: Some(id),
            supplier_id: order.supplier_id,
            warehouse_id: order.warehouse_id,
            status: "draft".to_string(),
            invoice_number: None,
            invoice_series: None,
            invoice_key: None,
            invoice_date: None,
            received_at: None,
            subtotal,
            discount_amount,
            freight_amount: freight,
            other_costs,
            total,
            generate_payable: true,
            payment_term_id: order.payment_term_id,
            financial_category_id: None,
            notes: None,
            created_at: Some(now),
            updated_at: Some(now),
        },
        &receipt_items,
    );
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_RECEIPT,
        receipt_id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(
        format!("/v1/purchase-receipts/{receipt_id}"),
        view,
    ))
}

#[utoipa::path(
    get,
    path = "/v1/purchase-orders/{id}/print",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseOrderPrintView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn print_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseOrderPrintView>> {
    let tenant = caller.allow("purchase_orders.read")?;
    let mut conn = state.db.acquire().await?;
    let Some((order, items)) = load_order(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    if !caller.allowed_store(order.store_id) {
        return Err(AppError::not_found());
    }
    let company = company_party(&mut conn, tenant).await?;
    let store = store_party(&mut conn, tenant, Some(order.store_id)).await?;
    let supplier = partner_party(&mut conn, tenant, Some(order.supplier_id)).await?;
    let payment_term: Option<String> = if let Some(tid) = order.payment_term_id {
        sqlx::query_scalar("SELECT name FROM public.payment_term WHERE tenant_id = $1 AND id = $2")
            .bind(tenant)
            .bind(tid)
            .fetch_optional(&mut *conn)
            .await?
    } else {
        None
    };
    let total_words = in_words(order.total);
    let order_view = PurchaseOrderView::from_parts(order, &items);
    Ok(Json(PurchaseOrderPrintView {
        company,
        store,
        supplier,
        order: order_view,
        payment_term,
        total_in_words: total_words,
    }))
}

#[utoipa::path(
    get,
    path = "/v1/purchase-orders/trash",
    tag = "PurchaseOrder",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_orders(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_orders.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_ORDER, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/purchase-orders/trash").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/purchase-orders/{id}/revisions",
    tag = "PurchaseOrder",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_order(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("purchase_orders.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_ORDER, id).await?;
    Ok(Json(list))
}

// ============================================================================
// PURCHASE RECEIPTS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct ReceiptRow {
    id: Uuid,
    number: i64,
    code: String,
    purchase_order_id: Option<Uuid>,
    supplier_id: Uuid,
    warehouse_id: Uuid,
    status: String,
    invoice_number: Option<String>,
    invoice_series: Option<String>,
    invoice_key: Option<String>,
    invoice_date: Option<NaiveDate>,
    received_at: Option<DateTime<Utc>>,
    subtotal: Decimal,
    discount_amount: Decimal,
    freight_amount: Decimal,
    other_costs: Decimal,
    total: Decimal,
    generate_payable: bool,
    payment_term_id: Option<Uuid>,
    financial_category_id: Option<Uuid>,
    notes: Option<String>,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
struct ReceiptItemRow {
    id: Uuid,
    receipt_id: Uuid,
    purchase_order_item_id: Option<Uuid>,
    product_id: Uuid,
    description: String,
    quantity: Decimal,
    unit_cost: Decimal,
    discount_amount: Decimal,
    apportioned_costs: Decimal,
    total: Decimal,
    update_sale_price: bool,
    new_sale_price: Option<Decimal>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseReceiptItemView {
    pub id: Uuid,
    pub purchase_order_item_id: Option<Uuid>,
    pub product_id: Uuid,
    pub description: String,
    pub quantity: String,
    pub unit_cost: String,
    pub discount_amount: String,
    pub apportioned_costs: String,
    pub total: String,
    pub update_sale_price: bool,
    pub new_sale_price: Option<String>,
}

impl From<&ReceiptItemRow> for PurchaseReceiptItemView {
    fn from(r: &ReceiptItemRow) -> Self {
        Self {
            id: r.id,
            purchase_order_item_id: r.purchase_order_item_id,
            product_id: r.product_id,
            description: r.description.clone(),
            quantity: fmt_dec4(r.quantity),
            unit_cost: fmt_dec4(r.unit_cost),
            discount_amount: fmt_dec2(r.discount_amount),
            apportioned_costs: fmt_dec2(r.apportioned_costs),
            total: fmt_dec2(r.total),
            update_sale_price: r.update_sale_price,
            new_sale_price: r.new_sale_price.map(fmt_dec2),
        }
    }
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseReceiptView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub purchase_order_id: Option<Uuid>,
    pub supplier_id: Uuid,
    pub warehouse_id: Uuid,
    pub status: String,
    pub invoice_number: Option<String>,
    pub invoice_series: Option<String>,
    pub invoice_key: Option<String>,
    pub invoice_date: Option<NaiveDate>,
    pub received_at: Option<DateTime<Utc>>,
    pub subtotal: String,
    pub discount_amount: String,
    pub freight_amount: String,
    pub other_costs: String,
    pub total: String,
    pub generate_payable: bool,
    pub payment_term_id: Option<Uuid>,
    pub financial_category_id: Option<Uuid>,
    pub notes: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
    pub items: Vec<PurchaseReceiptItemView>,
}

impl PurchaseReceiptView {
    fn from_parts(r: ReceiptRow, items: &[ReceiptItemRow]) -> Self {
        Self {
            id: r.id,
            number: r.number,
            code: r.code,
            purchase_order_id: r.purchase_order_id,
            supplier_id: r.supplier_id,
            warehouse_id: r.warehouse_id,
            status: r.status,
            invoice_number: r.invoice_number,
            invoice_series: r.invoice_series,
            invoice_key: r.invoice_key,
            invoice_date: r.invoice_date,
            received_at: r.received_at,
            subtotal: fmt_dec2(r.subtotal),
            discount_amount: fmt_dec2(r.discount_amount),
            freight_amount: fmt_dec2(r.freight_amount),
            other_costs: fmt_dec2(r.other_costs),
            total: fmt_dec2(r.total),
            generate_payable: r.generate_payable,
            payment_term_id: r.payment_term_id,
            financial_category_id: r.financial_category_id,
            notes: r.notes,
            created_at: r.created_at,
            updated_at: r.updated_at,
            items: items.iter().map(PurchaseReceiptItemView::from).collect(),
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseReceiptItemInput {
    pub purchase_order_item_id: Option<Uuid>,
    pub product_id: Option<Uuid>,
    pub description: Option<String>,
    pub quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub discount_amount: Option<Decimal>,
    pub update_sale_price: Option<bool>,
    pub new_sale_price: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseReceiptInput {
    pub purchase_order_id: Option<Uuid>,
    pub supplier_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub invoice_number: Option<String>,
    pub invoice_series: Option<String>,
    pub invoice_key: Option<String>,
    pub invoice_date: Option<NaiveDate>,
    pub freight_amount: Option<Decimal>,
    pub other_costs: Option<Decimal>,
    pub generate_payable: Option<bool>,
    pub payment_term_id: Option<Uuid>,
    pub financial_category_id: Option<Uuid>,
    pub notes: Option<String>,
    pub items: Option<Vec<PurchaseReceiptItemInput>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct PurchaseReceiptQuery {
    pub q: Option<String>,
    pub status: Option<String>,
    pub supplier_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub purchase_order_id: Option<Uuid>,
    pub page: Option<i64>,
    pub size: Option<i64>,
}

const RECEIPT_COLS: &str = "id, number, code, purchase_order_id, supplier_id, warehouse_id, status, \
    invoice_number, invoice_series, invoice_key, invoice_date, received_at, subtotal, discount_amount, \
    freight_amount, other_costs, total, generate_payable, payment_term_id, financial_category_id, \
    notes, created_at, updated_at";

async fn load_receipt(
    conn: &mut PgConnection,
    tenant: &str,
    id: Uuid,
    for_update: bool,
) -> AppResult<Option<(ReceiptRow, Vec<ReceiptItemRow>)>> {
    let suffix = if for_update { " FOR UPDATE" } else { "" };
    let sql = format!(
        "SELECT {RECEIPT_COLS} FROM public.purchase_receipt WHERE tenant_id = $1 AND id = $2{suffix}"
    );
    let Some(receipt) = sqlx::query_as::<_, ReceiptRow>(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };
    let items: Vec<ReceiptItemRow> = sqlx::query_as(
        r#"
        SELECT id, receipt_id, purchase_order_item_id, product_id, description, quantity,
               unit_cost, discount_amount, apportioned_costs, total, update_sale_price, new_sale_price
        FROM public.purchase_receipt_item
        WHERE tenant_id = $1 AND receipt_id = $2
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *conn)
    .await?;
    Ok(Some((receipt, items)))
}

struct PreparedReceiptItem {
    purchase_order_item_id: Option<Uuid>,
    product_id: Uuid,
    description: String,
    quantity: Decimal,
    unit_cost: Decimal,
    discount_amount: Decimal,
    apportioned_costs: Decimal,
    total: Decimal,
    update_sale_price: bool,
    new_sale_price: Option<Decimal>,
}

struct PreparedReceipt {
    purchase_order_id: Option<Uuid>,
    supplier_id: Uuid,
    warehouse_id: Uuid,
    invoice_number: Option<String>,
    invoice_series: Option<String>,
    invoice_key: Option<String>,
    invoice_date: Option<NaiveDate>,
    subtotal: Decimal,
    discount_amount: Decimal,
    freight_amount: Decimal,
    other_costs: Decimal,
    total: Decimal,
    generate_payable: bool,
    payment_term_id: Option<Uuid>,
    financial_category_id: Option<Uuid>,
    notes: Option<String>,
    items: Vec<PreparedReceiptItem>,
}

async fn validate_receipt(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    input: &PurchaseReceiptInput,
) -> AppResult<PreparedReceipt> {
    let mut errs = ValidationErrors::new();
    if input.supplier_id.is_none() {
        errs.add("supplierId", "não deve ser nulo");
    }
    if input.warehouse_id.is_none() {
        errs.add("warehouseId", "não deve ser nulo");
    }
    let invoice_number = trim_opt(input.invoice_number.as_deref());
    if let Some(ref v) = invoice_number {
        if v.chars().count() > 20 {
            errs.add("invoiceNumber", "tamanho deve ser no máximo 20");
        }
    }
    let invoice_series = trim_opt(input.invoice_series.as_deref());
    if let Some(ref v) = invoice_series {
        if v.chars().count() > 5 {
            errs.add("invoiceSeries", "tamanho deve ser no máximo 5");
        }
    }
    let invoice_key = input.invoice_key.as_deref().and_then(only_digits);
    if let Some(ref k) = invoice_key {
        if k.len() != 44 {
            errs.add("invoiceKey", "A chave de acesso tem 44 dígitos.");
        }
    }
    let freight = scale2(input.freight_amount.unwrap_or(Decimal::ZERO));
    if freight < Decimal::ZERO {
        errs.add("freightAmount", "deve ser maior ou igual a zero");
    }
    let other_costs = scale2(input.other_costs.unwrap_or(Decimal::ZERO));
    if other_costs < Decimal::ZERO {
        errs.add("otherCosts", "deve ser maior ou igual a zero");
    }
    let notes = trim_opt(input.notes.as_deref());
    if let Some(ref n) = notes {
        if n.chars().count() > 5000 {
            errs.add("notes", "tamanho deve ser no máximo 5000");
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
                match item.unit_cost {
                    None => errs.add(format!("items[{i}].unitCost"), "não deve ser nulo"),
                    Some(c) if c < Decimal::ZERO => errs.add(
                        format!("items[{i}].unitCost"),
                        "deve ser maior ou igual a zero",
                    ),
                    _ => {}
                }
                if let Some(d) = item.discount_amount {
                    if d < Decimal::ZERO {
                        errs.add(
                            format!("items[{i}].discountAmount"),
                            "deve ser maior ou igual a zero",
                        );
                    }
                }
                if let Some(nsp) = item.new_sale_price {
                    if nsp < Decimal::ZERO {
                        errs.add(
                            format!("items[{i}].newSalePrice"),
                            "deve ser maior ou igual a zero",
                        );
                    }
                }
            }
        }
    }
    errs.check()?;

    let supplier_id = require_supplier(tx, tenant, input.supplier_id).await?;
    let warehouse_id = require_warehouse(tx, tenant, input.warehouse_id, "warehouseId").await?;
    require_payment_term(tx, tenant, input.payment_term_id).await?;
    if let Some(cat_id) = input.financial_category_id {
        require_category(tx, tenant, Some(cat_id), Some("expense"), "financialCategoryId").await?;
    }

    let order_opt = if let Some(po_id) = input.purchase_order_id {
        let Some((ord, ord_items)) = load_order(&mut *tx, tenant, po_id, false).await? else {
            return Err(AppError::invalid(
                "purchaseOrderId",
                "Pedido de compra não encontrado.",
            ));
        };
        if ord.supplier_id != supplier_id {
            return Err(AppError::invalid(
                "supplierId",
                "O fornecedor deve ser o do pedido.",
            ));
        }
        Some((ord, ord_items))
    } else {
        None
    };

    let mut subtotal = Decimal::ZERO;
    let mut discount_sum = Decimal::ZERO;
    let mut item_totals = Vec::new();
    let mut quantities = Vec::new();
    let mut tmp = Vec::new();

    for (i, item) in input.items.as_ref().unwrap().iter().enumerate() {
        let pid = item.product_id.unwrap();
        let pname = product_name(tx, tenant, pid, i).await?;
        let desc = trim_opt(item.description.as_deref()).unwrap_or(pname);
        if let Some(poi_id) = item.purchase_order_item_id {
            let matches = order_opt
                .as_ref()
                .map(|(_, oi)| oi.iter().any(|x| x.id == poi_id && x.product_id == pid))
                .unwrap_or(false);
            if !matches {
                return Err(AppError::invalid(
                    format!("items[{i}].purchaseOrderItemId"),
                    "Item do pedido não encontrado para este produto.",
                ));
            }
        }
        let update_sale_price = item.update_sale_price.unwrap_or(false);
        if update_sale_price && item.new_sale_price.is_none() {
            return Err(AppError::invalid(
                format!("items[{i}].newSalePrice"),
                "Informe o novo preço de venda.",
            ));
        }
        let qty = scale4(item.quantity.unwrap());
        let unit_cost = scale4(item.unit_cost.unwrap());
        let disc = scale2(item.discount_amount.unwrap_or(Decimal::ZERO));
        let gross = scale2(qty * unit_cost);
        if disc > gross {
            return Err(AppError::invalid(
                format!("items[{i}].discountAmount"),
                "O desconto não pode ser maior que o valor do item.",
            ));
        }
        let item_total = scale2(gross - disc);
        subtotal += gross;
        discount_sum += disc;
        item_totals.push(item_total);
        quantities.push(qty);
        tmp.push((
            item.purchase_order_item_id,
            pid,
            desc,
            qty,
            unit_cost,
            disc,
            item_total,
            update_sale_price,
            item.new_sale_price.map(scale2),
        ));
    }

    let shares = apportion(freight + other_costs, &item_totals, &quantities);
    let items: Vec<PreparedReceiptItem> = tmp
        .into_iter()
        .zip(shares.into_iter())
        .map(
            |(
                (poi, pid, desc, qty, uc, disc, it, usp, nsp),
                share,
            )| PreparedReceiptItem {
                purchase_order_item_id: poi,
                product_id: pid,
                description: desc,
                quantity: qty,
                unit_cost: uc,
                discount_amount: disc,
                apportioned_costs: share,
                total: it,
                update_sale_price: usp,
                new_sale_price: nsp,
            },
        )
        .collect();

    let subtotal = scale2(subtotal);
    let discount_amount = scale2(discount_sum);
    let total = scale2(subtotal - discount_amount + freight + other_costs);

    Ok(PreparedReceipt {
        purchase_order_id: input.purchase_order_id,
        supplier_id,
        warehouse_id,
        invoice_number,
        invoice_series,
        invoice_key,
        invoice_date: input.invoice_date,
        subtotal,
        discount_amount,
        freight_amount: freight,
        other_costs,
        total,
        generate_payable: input.generate_payable.unwrap_or(true),
        payment_term_id: input.payment_term_id,
        financial_category_id: input.financial_category_id,
        notes,
        items,
    })
}

async fn apply_receive_quantities(
    tx: &mut Transaction<'_, Postgres>,
    rev_id: &mut Option<i64>,
    tenant: &str,
    actor: Uuid,
    now: DateTime<Utc>,
    order: &mut OrderRow,
    order_items: &mut [OrderItemRow],
    receipt_items: &[ReceiptItemRow],
    sign: i64,
) -> AppResult<()> {
    let sign_dec = Decimal::from(sign);
    for (i, ri) in receipt_items.iter().enumerate() {
        let Some(poi_id) = ri.purchase_order_item_id else {
            continue;
        };
        if let Some(oi) = order_items.iter_mut().find(|x| x.id == poi_id) {
            let next = oi.received_quantity + ri.quantity * sign_dec;
            if next > oi.quantity {
                return Err(AppError::invalid(
                    format!("items[{i}].quantity"),
                    format!(
                        "Recebimento maior que o saldo do pedido ({}).",
                        (oi.quantity - oi.received_quantity).normalize()
                    ),
                ));
            }
            oi.received_quantity = scale4(next.max(Decimal::ZERO));
            sqlx::query(
                r#"
                UPDATE public.purchase_order_item
                SET received_quantity = $3, updated_at = $4, updated_by = $5
                WHERE tenant_id = $1 AND id = $2
                "#,
            )
            .bind(tenant)
            .bind(oi.id)
            .bind(oi.received_quantity)
            .bind(now)
            .bind(actor)
            .execute(&mut **tx)
            .await?;
        }
    }

    let all = order_items
        .iter()
        .all(|oi| oi.received_quantity >= oi.quantity);
    let any = order_items
        .iter()
        .any(|oi| oi.received_quantity > Decimal::ZERO);
    order.status = if all {
        "received".to_string()
    } else if any {
        "partially_received".to_string()
    } else {
        "sent".to_string()
    };
    order.updated_at = Some(now);

    sqlx::query(
        "UPDATE public.purchase_order SET status = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(order.id)
    .bind(&order.status)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    let view = PurchaseOrderView::from_parts(order.clone(), order_items);
    record_audit(
        tx,
        rev_id,
        tenant,
        Some(actor),
        now,
        ENTITY_ORDER,
        order.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    Ok(())
}

#[utoipa::path(
    get,
    path = "/v1/purchase-receipts",
    tag = "PurchaseReceipt",
    params(PurchaseReceiptQuery),
    responses((status = 200, body = [PurchaseReceiptView])),
    security(("Bearer" = []))
)]
pub async fn list_receipts(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(q): Query<PurchaseReceiptQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_receipts.read")?;
    let (page, size) = PageQuery::of(q.page, q.size).resolve()?;

    let push_filters = |qb: &mut QueryBuilder<Postgres>| {
        if let Some(ref st) = trim_opt(q.status.as_deref()) {
            qb.push(" AND status = ").push_bind(st.clone());
        }
        if let Some(sid) = q.supplier_id {
            qb.push(" AND supplier_id = ").push_bind(sid);
        }
        if let Some(wh) = q.warehouse_id {
            qb.push(" AND warehouse_id = ").push_bind(wh);
        }
        if let Some(po) = q.purchase_order_id {
            qb.push(" AND purchase_order_id = ").push_bind(po);
        }
        if let Some(ref text) = trim_opt(q.q.as_deref()) {
            let pat = search_pattern(text);
            qb.push(" AND (unaccent(code) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(invoice_number,'')) ILIKE unaccent(")
                .push_bind(pat.clone())
                .push(") ESCAPE '\\' OR unaccent(coalesce(invoice_key,'')) ILIKE unaccent(")
                .push_bind(pat)
                .push(") ESCAPE '\\')");
        }
    };

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.purchase_receipt WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    push_filters(&mut count_qb);
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT {RECEIPT_COLS} FROM public.purchase_receipt WHERE tenant_id = "
    ));
    qb.push_bind(tenant);
    push_filters(&mut qb);
    qb.push(" ORDER BY id DESC LIMIT ")
        .push_bind(size)
        .push(" OFFSET ")
        .push_bind(page * size);

    let receipts: Vec<ReceiptRow> = qb.build_query_as().fetch_all(&state.db).await?;
    let ids: Vec<Uuid> = receipts.iter().map(|r| r.id).collect();
    let mut items_map: HashMap<Uuid, Vec<ReceiptItemRow>> = HashMap::new();
    if !ids.is_empty() {
        let rows: Vec<ReceiptItemRow> = sqlx::query_as(
            r#"
            SELECT id, receipt_id, purchase_order_item_id, product_id, description, quantity,
                   unit_cost, discount_amount, apportioned_costs, total, update_sale_price, new_sale_price
            FROM public.purchase_receipt_item
            WHERE tenant_id = $1 AND receipt_id = ANY($2)
            ORDER BY id
            "#,
        )
        .bind(tenant)
        .bind(&ids)
        .fetch_all(&state.db)
        .await?;
        for r in rows {
            items_map.entry(r.receipt_id).or_default().push(r);
        }
    }

    let items: Vec<PurchaseReceiptView> = receipts
        .into_iter()
        .map(|r| {
            let list = items_map.remove(&r.id).unwrap_or_default();
            PurchaseReceiptView::from_parts(r, &list)
        })
        .collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/purchase-receipts").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/purchase-receipts/{id}",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseReceiptView), (status = 404)),
    security(("Bearer" = []))
)]
pub async fn get_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseReceiptView>> {
    let tenant = caller.allow("purchase_receipts.read")?;
    let mut conn = state.db.acquire().await?;
    let Some((receipt, items)) = load_receipt(&mut conn, tenant, id, false).await? else {
        return Err(AppError::not_found());
    };
    Ok(Json(PurchaseReceiptView::from_parts(receipt, &items)))
}

#[utoipa::path(
    post,
    path = "/v1/purchase-receipts",
    tag = "PurchaseReceipt",
    request_body = PurchaseReceiptInput,
    responses((status = 201, body = PurchaseReceiptView)),
    security(("Bearer" = []))
)]
pub async fn create_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<PurchaseReceiptInput>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_receipts.create")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let prep = validate_receipt(&mut tx, tenant, &input).await?;
    let (number, code) = next_document_number(&mut tx, tenant, "purchase_receipt").await?;
    let id = new_id();

    sqlx::query(
        r#"
        INSERT INTO public.purchase_receipt (
            tenant_id, id, number, code, purchase_order_id, supplier_id, warehouse_id, status,
            invoice_number, invoice_series, invoice_key, invoice_date,
            subtotal, discount_amount, freight_amount, other_costs, total,
            generate_payable, payment_term_id, financial_category_id, notes,
            created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1, $2, $3, $4, $5, $6, $7, 'draft',
            $8, $9, $10, $11,
            $12, $13, $14, $15, $16,
            $17, $18, $19, $20,
            $21, $22, $21, $22
        )
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(prep.purchase_order_id)
    .bind(prep.supplier_id)
    .bind(prep.warehouse_id)
    .bind(&prep.invoice_number)
    .bind(&prep.invoice_series)
    .bind(&prep.invoice_key)
    .bind(prep.invoice_date)
    .bind(prep.subtotal)
    .bind(prep.discount_amount)
    .bind(prep.freight_amount)
    .bind(prep.other_costs)
    .bind(prep.total)
    .bind(prep.generate_payable)
    .bind(prep.payment_term_id)
    .bind(prep.financial_category_id)
    .bind(&prep.notes)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let mut item_rows = Vec::with_capacity(prep.items.len());
    for item in prep.items {
        let item_id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.purchase_receipt_item (
                tenant_id, id, receipt_id, purchase_order_item_id, product_id, description,
                quantity, unit_cost, discount_amount, apportioned_costs, total,
                update_sale_price, new_sale_price, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6,
                $7, $8, $9, $10, $11,
                $12, $13, $14, $15, $14, $15
            )
            "#,
        )
        .bind(tenant)
        .bind(item_id)
        .bind(id)
        .bind(item.purchase_order_item_id)
        .bind(item.product_id)
        .bind(&item.description)
        .bind(item.quantity)
        .bind(item.unit_cost)
        .bind(item.discount_amount)
        .bind(item.apportioned_costs)
        .bind(item.total)
        .bind(item.update_sale_price)
        .bind(item.new_sale_price)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        item_rows.push(ReceiptItemRow {
            id: item_id,
            receipt_id: id,
            purchase_order_item_id: item.purchase_order_item_id,
            product_id: item.product_id,
            description: item.description,
            quantity: item.quantity,
            unit_cost: item.unit_cost,
            discount_amount: item.discount_amount,
            apportioned_costs: item.apportioned_costs,
            total: item.total,
            update_sale_price: item.update_sale_price,
            new_sale_price: item.new_sale_price,
        });
    }

    let view = PurchaseReceiptView::from_parts(
        ReceiptRow {
            id,
            number,
            code,
            purchase_order_id: prep.purchase_order_id,
            supplier_id: prep.supplier_id,
            warehouse_id: prep.warehouse_id,
            status: "draft".to_string(),
            invoice_number: prep.invoice_number,
            invoice_series: prep.invoice_series,
            invoice_key: prep.invoice_key,
            invoice_date: prep.invoice_date,
            received_at: None,
            subtotal: prep.subtotal,
            discount_amount: prep.discount_amount,
            freight_amount: prep.freight_amount,
            other_costs: prep.other_costs,
            total: prep.total,
            generate_payable: prep.generate_payable,
            payment_term_id: prep.payment_term_id,
            financial_category_id: prep.financial_category_id,
            notes: prep.notes,
            created_at: Some(now),
            updated_at: Some(now),
        },
        &item_rows,
    );
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_RECEIPT,
        id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(format!("/v1/purchase-receipts/{id}"), view))
}

#[utoipa::path(
    put,
    path = "/v1/purchase-receipts/{id}",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    request_body = PurchaseReceiptInput,
    responses((status = 200, body = PurchaseReceiptView)),
    security(("Bearer" = []))
)]
pub async fn update_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<PurchaseReceiptInput>,
) -> AppResult<Json<PurchaseReceiptView>> {
    let tenant = caller.allow("purchase_receipts.update")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((existing, _)) = load_receipt(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    require_draft(&existing.status)?;
    let prep = validate_receipt(&mut tx, tenant, &input).await?;

    sqlx::query(
        r#"
        UPDATE public.purchase_receipt
        SET purchase_order_id = $3, supplier_id = $4, warehouse_id = $5,
            invoice_number = $6, invoice_series = $7, invoice_key = $8, invoice_date = $9,
            subtotal = $10, discount_amount = $11, freight_amount = $12, other_costs = $13,
            total = $14, generate_payable = $15, payment_term_id = $16,
            financial_category_id = $17, notes = $18, updated_at = $19, updated_by = $20
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(prep.purchase_order_id)
    .bind(prep.supplier_id)
    .bind(prep.warehouse_id)
    .bind(&prep.invoice_number)
    .bind(&prep.invoice_series)
    .bind(&prep.invoice_key)
    .bind(prep.invoice_date)
    .bind(prep.subtotal)
    .bind(prep.discount_amount)
    .bind(prep.freight_amount)
    .bind(prep.other_costs)
    .bind(prep.total)
    .bind(prep.generate_payable)
    .bind(prep.payment_term_id)
    .bind(prep.financial_category_id)
    .bind(&prep.notes)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    sqlx::query("DELETE FROM public.purchase_receipt_item WHERE tenant_id = $1 AND receipt_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut item_rows = Vec::with_capacity(prep.items.len());
    for item in prep.items {
        let item_id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.purchase_receipt_item (
                tenant_id, id, receipt_id, purchase_order_item_id, product_id, description,
                quantity, unit_cost, discount_amount, apportioned_costs, total,
                update_sale_price, new_sale_price, created_at, created_by, updated_at, updated_by
            )
            VALUES (
                $1, $2, $3, $4, $5, $6,
                $7, $8, $9, $10, $11,
                $12, $13, $14, $15, $14, $15
            )
            "#,
        )
        .bind(tenant)
        .bind(item_id)
        .bind(id)
        .bind(item.purchase_order_item_id)
        .bind(item.product_id)
        .bind(&item.description)
        .bind(item.quantity)
        .bind(item.unit_cost)
        .bind(item.discount_amount)
        .bind(item.apportioned_costs)
        .bind(item.total)
        .bind(item.update_sale_price)
        .bind(item.new_sale_price)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        item_rows.push(ReceiptItemRow {
            id: item_id,
            receipt_id: id,
            purchase_order_item_id: item.purchase_order_item_id,
            product_id: item.product_id,
            description: item.description,
            quantity: item.quantity,
            unit_cost: item.unit_cost,
            discount_amount: item.discount_amount,
            apportioned_costs: item.apportioned_costs,
            total: item.total,
            update_sale_price: item.update_sale_price,
            new_sale_price: item.new_sale_price,
        });
    }

    let view = PurchaseReceiptView::from_parts(
        ReceiptRow {
            id,
            number: existing.number,
            code: existing.code,
            purchase_order_id: prep.purchase_order_id,
            supplier_id: prep.supplier_id,
            warehouse_id: prep.warehouse_id,
            status: existing.status,
            invoice_number: prep.invoice_number,
            invoice_series: prep.invoice_series,
            invoice_key: prep.invoice_key,
            invoice_date: prep.invoice_date,
            received_at: existing.received_at,
            subtotal: prep.subtotal,
            discount_amount: prep.discount_amount,
            freight_amount: prep.freight_amount,
            other_costs: prep.other_costs,
            total: prep.total,
            generate_payable: prep.generate_payable,
            payment_term_id: prep.payment_term_id,
            financial_category_id: prep.financial_category_id,
            notes: prep.notes,
            created_at: existing.created_at,
            updated_at: Some(now),
        },
        &item_rows,
    );
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_RECEIPT,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/purchase-receipts/{id}",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn delete_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("purchase_receipts.delete")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((existing, items)) = load_receipt(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    require_draft(&existing.status)?;
    let snap = serde_json::to_value(PurchaseReceiptView::from_parts(existing, &items))
        .unwrap_or_default();
    sqlx::query("DELETE FROM public.purchase_receipt_item WHERE tenant_id = $1 AND receipt_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.purchase_receipt WHERE tenant_id = $1 AND id = $2")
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
        ENTITY_RECEIPT,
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
    path = "/v1/purchase-receipts/{id}/confirm",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseReceiptView)),
    security(("Bearer" = []))
)]
pub async fn confirm_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseReceiptView>> {
    let tenant = caller.allow("purchase_receipts.confirm")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut receipt, items)) = load_receipt(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };
    if receipt.status != "draft" {
        return Err(invalid_status(&receipt.status, "confirmar"));
    }

    let mut rev_id = None;
    if let Some(po_id) = receipt.purchase_order_id {
        if let Some((mut order, mut order_items)) = load_order(&mut *tx, tenant, po_id, true).await?
        {
            if order.status != "sent" && order.status != "partially_received" {
                return Err(AppError::conflict(
                    "invalid_status",
                    format!(
                        "O pedido {} está em {} e não pode ser recebido.",
                        order.code, order.status
                    ),
                ));
            }
            apply_receive_quantities(
                &mut tx,
                &mut rev_id,
                tenant,
                caller.user_id,
                now,
                &mut order,
                &mut order_items,
                &items,
                1,
            )
            .await?;
        }
    }

    require_warehouse(&mut tx, tenant, Some(receipt.warehouse_id), "warehouseId").await?;

    struct PriceUpdate {
        cost: Decimal,
        update_sale_price: bool,
        new_sale_price: Option<Decimal>,
    }
    let mut updates: HashMap<Uuid, PriceUpdate> = HashMap::new();
    let mut product_ids: Vec<Uuid> = Vec::new();
    let mut stock_lines: Vec<StockLine> = Vec::with_capacity(items.len());
    for item in &items {
        let cost = entry_cost(item.total, item.apportioned_costs, item.quantity);
        let mut line = StockLine::simple(item.product_id, item.quantity);
        line.unit_cost = Some(cost);
        stock_lines.push(line);
        if !updates.contains_key(&item.product_id) {
            product_ids.push(item.product_id);
        }
        updates.insert(
            item.product_id,
            PriceUpdate {
                cost,
                update_sale_price: item.update_sale_price,
                new_sale_price: item.new_sale_price,
            },
        );
    }

    // Move stock first to respect global stock_balance -> product lock order.
    move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        receipt.warehouse_id,
        DIR_IN,
        &StockSource::of("purchase", "purchase_receipt", receipt.id),
        &stock_lines,
        false,
    )
    .await?;

    if !product_ids.is_empty() {
        let locked_ids: Vec<Uuid> = sqlx::query_scalar(
            "SELECT id FROM public.product WHERE tenant_id = $1 AND id = ANY($2) ORDER BY id FOR UPDATE",
        )
        .bind(tenant)
        .bind(&product_ids)
        .fetch_all(&mut *tx)
        .await?;
        for pid in locked_ids {
            if let Some(u) = updates.get(&pid) {
                if u.update_sale_price {
                    if let Some(sp) = u.new_sale_price {
                        sqlx::query(
                            "UPDATE public.product SET cost_price = $3, sale_price = $4, updated_at = $5, updated_by = $6 WHERE tenant_id = $1 AND id = $2",
                        )
                        .bind(tenant)
                        .bind(pid)
                        .bind(u.cost)
                        .bind(sp)
                        .bind(now)
                        .bind(caller.user_id)
                        .execute(&mut *tx)
                        .await?;
                        continue;
                    }
                }
                sqlx::query(
                    "UPDATE public.product SET cost_price = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
                )
                .bind(tenant)
                .bind(pid)
                .bind(u.cost)
                .bind(now)
                .bind(caller.user_id)
                .execute(&mut *tx)
                .await?;
            }
        }
    }

    if receipt.generate_payable && receipt.total > Decimal::ZERO {
        let cat_id = match receipt.financial_category_id {
            Some(c) => Some(c),
            None => category_by_code(&mut tx, tenant, PURCHASES_CATEGORY).await?,
        };
        let Some(category_id) = cat_id else {
            return Err(AppError::invalid(
                "financialCategoryId",
                "Informe a categoria da conta a pagar.",
            ));
        };
        let start = receipt.invoice_date.unwrap_or_else(today_brt);
        let dues = if let Some(tid) = receipt.payment_term_id {
            if let Some(terms) = term_installments(&mut tx, tenant, tid).await? {
                split_by_term(receipt.total, &terms, start)?
            } else {
                vec![Due {
                    due_date: start,
                    amount: receipt.total,
                }]
            }
        } else {
            vec![Due {
                due_date: start,
                amount: receipt.total,
            }]
        };
        let desc = match &receipt.invoice_number {
            Some(inv) => format!("Compra {} (NF {inv})", receipt.code),
            None => format!("Compra {}", receipt.code),
        };
        let store_id: Option<Uuid> = sqlx::query_scalar(
            "SELECT store_id FROM public.warehouse WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(receipt.warehouse_id)
        .fetch_optional(&mut *tx)
        .await?;

        create_document_title(
            &mut tx,
            &mut rev_id,
            tenant,
            caller.user_id,
            now,
            NewTitle {
                kind: "payable".to_string(),
                partner_id: Some(receipt.supplier_id),
                description: desc,
                category_id,
                cost_center_id: None,
                store_id,
                source_type: "purchase_receipt".to_string(),
                source_id: Some(receipt.id),
                dues,
                payment_method_id: None,
                document_number: receipt.invoice_number.clone(),
            },
        )
        .await?;
    }

    receipt.status = "confirmed".to_string();
    receipt.received_at = Some(now);
    receipt.updated_at = Some(now);
    sqlx::query(
        r#"
        UPDATE public.purchase_receipt
        SET status = 'confirmed', received_at = $3, updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = PurchaseReceiptView::from_parts(receipt, &items);
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_RECEIPT,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/purchase-receipts/{id}/cancel",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PurchaseReceiptView)),
    security(("Bearer" = []))
)]
pub async fn cancel_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PurchaseReceiptView>> {
    let tenant = caller.allow("purchase_receipts.confirm")?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let Some((mut receipt, items)) = load_receipt(&mut *tx, tenant, id, true).await? else {
        return Err(AppError::not_found());
    };

    let mut rev_id = None;
    match receipt.status.as_str() {
        "confirmed" => {
            if let Some(po_id) = receipt.purchase_order_id {
                if let Some((mut order, mut order_items)) =
                    load_order(&mut *tx, tenant, po_id, true).await?
                {
                    apply_receive_quantities(
                        &mut tx,
                        &mut rev_id,
                        tenant,
                        caller.user_id,
                        now,
                        &mut order,
                        &mut order_items,
                        &items,
                        -1,
                    )
                    .await?;
                }
            }
            let cancel_note = format!("Cancelamento de {}", receipt.code);
            let stock_lines: Vec<StockLine> = items
                .iter()
                .map(|i| {
                    let mut line = StockLine::simple(i.product_id, i.quantity);
                    line.notes = Some(cancel_note.clone());
                    line
                })
                .collect();
            move_lines(
                &mut tx,
                tenant,
                Some(caller.user_id),
                now,
                receipt.warehouse_id,
                DIR_OUT,
                &StockSource::of("reversal", "purchase_receipt", receipt.id),
                &stock_lines,
                false,
            )
            .await?;

            let title_ids: Vec<Uuid> = sqlx::query_scalar(
                r#"
                SELECT id FROM public.financial_title
                WHERE tenant_id = $1 AND source_type = 'purchase_receipt' AND source_id = $2
                ORDER BY id FOR UPDATE
                "#,
            )
            .bind(tenant)
            .bind(receipt.id)
            .fetch_all(&mut *tx)
            .await?;
            for tid in title_ids {
                if let Some(mut twi) = load_title(&mut *tx, tenant, tid, true).await? {
                    cancel_title_in_memory(&mut twi, Some(cancel_note.clone()), now)?;
                    persist_title_and_installments(
                        &mut tx,
                        &mut rev_id,
                        tenant,
                        caller.user_id,
                        now,
                        &mut twi,
                    )
                    .await?;
                }
            }
        }
        "draft" => {}
        other => return Err(invalid_status(other, "cancelar")),
    }

    receipt.status = "cancelled".to_string();
    receipt.updated_at = Some(now);
    sqlx::query(
        "UPDATE public.purchase_receipt SET status = 'cancelled', updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    let view = PurchaseReceiptView::from_parts(receipt, &items);
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        ENTITY_RECEIPT,
        id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap_or_default(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/purchase-receipts/trash",
    tag = "PurchaseReceipt",
    params(PageQuery),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn trash_receipts(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(pq): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("purchase_receipts.read")?;
    let (page, size) = pq.resolve()?;
    let (items, total) = list_trash(&state.db, tenant, ENTITY_RECEIPT, page, size).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/purchase-receipts/trash").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/purchase-receipts/{id}/revisions",
    tag = "PurchaseReceipt",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = [RevisionView])),
    security(("Bearer" = []))
)]
pub async fn revisions_receipt(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("purchase_receipts.read")?;
    let list = list_revisions(&state.db, tenant, ENTITY_RECEIPT, id).await?;
    Ok(Json(list))
}
