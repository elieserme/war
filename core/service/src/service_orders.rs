//! The service orders (04 §9, §11.4): open, diagnosed, approved by the customer, worked on,
//! completed (parts out of the stock) and delivered (money in), or cancelled. The order
//! changes (header, equipments, items) until it is completed; the status moves by the actions,
//! each one recorded in the status history. Without service_orders.view_all a user sees only
//! the orders assigned to or opened by them.

use base64::Engine;
use chrono::NaiveDate;
use entity::{service_order, service_order_equipment, service_order_item, service_order_status_history};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::sea_query::Expr;
use sea_orm::{ActiveModelTrait, ColumnTrait, Condition, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait,
    FromQueryResult, IntoActiveModel, QueryFilter, QueryOrder};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::charges::{self, Charge, Payment};
use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Child, Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{self, Column, Kind, col};
use crate::finance;
use crate::json::scaled;
use crate::ledger;
use crate::payments::PaymentTerms;
use crate::products::VIEW_COST;
use crate::registers::Stores;
use crate::rules::{self, not_blank};
use crate::sales::{self, CancelRequest, Party, PaymentBody};
use crate::stock::{self, IN, Line, OUT, Source, scale, stmt};
use crate::tenant;

pub const VIEW_ALL: &str = "service_orders.view_all";
const DONE: [&str; 3] = ["completed", "delivered", "cancelled"];
const EDITABLE: [&str; 6] = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts"];
const BOARD: [&str; 7] = ["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "awaiting_parts", "completed"];

/// What POST /status may do; approved, completed and delivered have their own actions
fn transitions(from: &str) -> &'static [&'static str] {
    match from {
        "open" => &["diagnosing", "in_progress", "cancelled"],
        "diagnosing" => &["awaiting_approval", "in_progress", "cancelled"],
        "awaiting_approval" => &["cancelled"],
        "approved" => &["in_progress", "cancelled"],
        "in_progress" => &["awaiting_parts", "cancelled"],
        "awaiting_parts" => &["in_progress", "cancelled"],
        "completed" => &["in_progress", "cancelled"],
        _ => &[],
    }
}

fn check_money(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::at_least_zero(v)?;
    rules::digits(v, 13, 2)
}
fn check_quantity(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::above_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_priority(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "low|normal|high|urgent")
}
fn check_location(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "in_store|on_site|remote")
}
fn check_warranty(v: i32) -> std::result::Result<(), ValidationError> {
    if v < 0 {
        return Err(rules::error("range", "deve ser maior que ou igual à 0"));
    }
    if v > 3650 {
        return Err(rules::error("range", "deve ser menor que ou igual à 3650"));
    }
    Ok(())
}
fn at_most_50<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 50)
}
fn at_most_500<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 500)
}
fn at_most_20<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 20)
}

fn overdue(promised: Option<Instant>, status: &str) -> bool {
    promised.is_some_and(|p| p < clock::now()) && !DONE.contains(&status)
}

fn text(v: &Option<String>) -> Option<String> {
    v.as_deref().map(str::trim).filter(|t| !t.is_empty()).map(str::to_string)
}

// ---- The record ----

pub struct ServiceOrders;
pub struct Equipments;
pub struct Items;

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderEquipmentBody)]
#[serde(rename_all = "camelCase")]
pub struct EquipmentBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub equipment_type: Option<String>,
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub brand: Option<String>,
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub model: Option<String>,
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub serial_number: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub imei: Option<String>,
    #[validate(length(max = 1000, message = "tamanho deve ser entre 0 e 1000"))]
    pub accessories: Option<String>,
    #[validate(length(max = 1000, message = "tamanho deve ser entre 0 e 1000"))]
    pub condition: Option<String>,
    /// Unlock password or pattern: shown only to the technician (and view_all)
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub password_hint: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderEquipment)]
#[serde(rename_all = "camelCase")]
pub struct EquipmentView {
    pub id: Uuid,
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

/// A part (product) or a service; services are products of kind service
#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderItemBody)]
#[serde(rename_all = "camelCase")]
pub struct ItemBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_quantity"))]
    pub quantity: Option<Decimal>,
    /// The current price of the product when not given
    #[validate(custom(function = "check_money"))]
    pub unit_price: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub discount_amount: Option<Decimal>,
    pub technician_id: Option<Uuid>,
    #[serde(skip)]
    pub line: i16,
    #[serde(skip)]
    pub kind: String,
    #[serde(skip)]
    pub total: Decimal,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderItem)]
#[serde(rename_all = "camelCase")]
pub struct ItemView {
    pub id: Uuid,
    pub line: i16,
    /// product or service
    pub kind: String,
    pub product_id: Uuid,
    pub description: String,
    pub quantity: String,
    pub unit_price: String,
    pub discount_amount: String,
    pub total: String,
    /// Average cost when the part went out; null without products.view_cost
    pub unit_cost: Option<String>,
    pub technician_id: Option<Uuid>,
    /// The part already left the stock (on completion)
    pub stock_applied: bool,
}

/// What an order keeps that its body does not carry
#[derive(Debug, Default, Clone)]
pub struct OrderKept {
    pub number: Option<i64>,
    pub code: Option<String>,
    pub status: Option<String>,
    pub opened_at: Option<Instant>,
    pub subtotal_products: Decimal,
    pub subtotal_services: Decimal,
    pub total: Decimal,
}

#[derive(Debug, Clone, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderBody)]
#[serde(rename_all = "camelCase")]
pub struct OrderBody {
    #[validate(custom(function = "check_priority"))]
    pub priority: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    pub customer_id: Option<Uuid>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub contact_name: Option<String>,
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub contact_phone: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    pub store_id: Option<Uuid>,
    /// The default warehouse of the store when not given
    pub warehouse_id: Option<Uuid>,
    /// Assigned with POST /assign (or on create)
    pub technician_id: Option<Uuid>,
    /// Who opened it when not given
    pub attendant_id: Option<Uuid>,
    #[validate(custom(function = "check_location"))]
    pub service_location: Option<String>,
    pub service_address: Option<serde_json::Value>,
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promised_at: Option<Instant>,
    /// What the customer reported
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub reported_issue: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub diagnosis: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub solution: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub internal_notes: Option<String>,
    /// Printed
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub customer_notes: Option<String>,
    #[validate(custom(function = "check_warranty"))]
    pub warranty_days: Option<i32>,
    /// General discount
    #[validate(custom(function = "check_money"))]
    pub discount_amount: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub other_amount: Option<Decimal>,
    pub payment_term_id: Option<Uuid>,
    #[validate(custom(function = "at_most_50"), nested)]
    #[serde(default)]
    pub equipments: Vec<EquipmentBody>,
    #[validate(custom(function = "at_most_500"), nested)]
    #[serde(default)]
    pub items: Vec<ItemBody>,
    #[serde(skip)]
    pub kept: OrderKept,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderStatusHistory)]
#[serde(rename_all = "camelCase")]
pub struct HistoryView {
    pub id: Uuid,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub created_at: Instant,
    pub created_by: Option<Uuid>,
    pub service_order_id: Uuid,
    pub from_status: Option<String>,
    pub to_status: String,
    pub notes: Option<String>,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub changed_at: Instant,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrder)]
#[serde(rename_all = "camelCase")]
pub struct OrderView {
    pub id: Uuid,
    pub number: i64,
    /// OS-000001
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
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub opened_at: Instant,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promised_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub started_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub completed_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub delivered_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub cancelled_at: Option<Instant>,
    pub cancel_reason: Option<String>,
    pub reported_issue: String,
    pub diagnosis: Option<String>,
    pub solution: Option<String>,
    pub internal_notes: Option<String>,
    pub customer_notes: Option<String>,
    /// pending (awaiting the customer), approved or rejected
    pub approval_status: Option<String>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub approved_at: Option<Instant>,
    pub approved_by_name: Option<String>,
    /// presencial, whatsapp, telefone, email
    pub approval_channel: Option<String>,
    pub warranty_days: i32,
    pub warranty_until: Option<NaiveDate>,
    pub subtotal_products: String,
    pub subtotal_services: String,
    pub discount_amount: String,
    pub other_amount: String,
    /// subtotalProducts + subtotalServices − discountAmount + otherAmount
    pub total: String,
    pub paid_amount: String,
    /// The parts are reserved while the work is on (in_progress, awaiting_parts)
    pub stock_reserved: bool,
    pub customer_signature_path: Option<String>,
    pub technician_signature_path: Option<String>,
    pub sales_order_id: Option<Uuid>,
    pub payment_term_id: Option<Uuid>,
    pub equipments: Vec<EquipmentView>,
    pub items: Vec<ItemView>,
    /// Of the answers only (not of the record's history)
    #[serde(skip_serializing_if = "Option::is_none")]
    pub customer_signature_url: Option<Option<String>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub technician_signature_url: Option<Option<String>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub overdue: Option<bool>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub history: Option<Vec<HistoryView>>,
}

impl Child for Equipments {
    type Entity = service_order_equipment::Entity;
    type Model = service_order_equipment::Model;
    type Active = service_order_equipment::ActiveModel;
    type Body = EquipmentBody;
    type View = EquipmentView;
    const PARENT: &'static str = "service_order_id";

    fn id(b: &EquipmentBody) -> Option<Uuid> {
        b.id
    }
    fn fill(b: &EquipmentBody, a: &mut service_order_equipment::ActiveModel) {
        a.equipment_type = Set(b.equipment_type.clone().unwrap_or_default());
        a.brand = Set(b.brand.clone());
        a.model = Set(b.model.clone());
        a.serial_number = Set(b.serial_number.clone());
        a.imei = Set(b.imei.clone());
        a.accessories = Set(b.accessories.clone());
        a.condition = Set(b.condition.clone());
        a.password_hint = Set(b.password_hint.clone());
        a.notes = Set(b.notes.clone());
    }
    fn view(m: &service_order_equipment::Model) -> EquipmentView {
        EquipmentView {
            id: m.id, equipment_type: m.equipment_type.clone(), brand: m.brand.clone(), model: m.model.clone(),
            serial_number: m.serial_number.clone(), imei: m.imei.clone(), accessories: m.accessories.clone(),
            condition: m.condition.clone(), password_hint: m.password_hint.clone(), notes: m.notes.clone(),
        }
    }
}

impl Child for Items {
    type Entity = service_order_item::Entity;
    type Model = service_order_item::Model;
    type Active = service_order_item::ActiveModel;
    type Body = ItemBody;
    type View = ItemView;
    const PARENT: &'static str = "service_order_id";

    fn id(b: &ItemBody) -> Option<Uuid> {
        b.id
    }
    /// A written item has not left the stock
    fn fill(b: &ItemBody, a: &mut service_order_item::ActiveModel) {
        a.line = Set(b.line);
        a.kind = Set(if b.kind.is_empty() { "product".into() } else { b.kind.clone() });
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.description = Set(b.description.clone().unwrap_or_default());
        a.quantity = Set(scale(b.quantity.unwrap_or_default(), 4));
        a.unit_price = Set(scale(b.unit_price.unwrap_or_default(), 2));
        a.discount_amount = Set(scale(b.discount_amount.unwrap_or_default(), 2));
        a.total = Set(scale(b.total, 2));
        a.unit_cost = Set(Decimal::new(0, 4));
        a.technician_id = Set(b.technician_id);
        a.stock_applied = Set(false);
    }
    fn view(m: &service_order_item::Model) -> ItemView {
        ItemView {
            id: m.id, line: m.line, kind: m.kind.clone(), product_id: m.product_id, description: m.description.clone(),
            quantity: scaled(m.quantity, 4), unit_price: scaled(m.unit_price, 2), discount_amount: scaled(m.discount_amount, 2),
            total: scaled(m.total, 2), unit_cost: Some(scaled(m.unit_cost, 4)), technician_id: m.technician_id, stock_applied: m.stock_applied,
        }
    }
}

async fn require_member(tx: &Tx<'_>, user: Uuid, field: &str) -> Result<()> {
    let active = tx.txn.query_one_raw(stmt("select exists (select 1 from membership where tenant_id = $1 and user_id = $2 and status = 'active')",
        vec![tx.tenant().into(), user.into()])).await?.map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false);
    if !active {
        return Err(Error::invalid(field, "O usuário não é um membro ativo da empresa."));
    }
    Ok(())
}

/// item total = round2(quantity × price) − discount; the subtotals by kind; the total less the
/// general discount: (products, services, total)
async fn totals(tx: &Tx<'_>, items: &mut [ItemBody], discount: Decimal, other: Decimal) -> Result<(Decimal, Decimal, Decimal)> {
    let (mut products, mut services) = (Decimal::ZERO, Decimal::ZERO);
    for (i, row) in items.iter_mut().enumerate() {
        let field = format!("items[{i}]");
        let found = match row.product_id {
            Some(id) => tx.txn.query_one_raw(stmt("select kind, name, sale_price, active from product where tenant_id = $1 and id = $2",
                vec![tx.tenant().into(), id.into()])).await?,
            None => None,
        };
        let Some(product) = found.filter(|r| r.try_get_by_index::<bool>(3).unwrap_or(false)) else {
            return Err(Error::invalid(&format!("{field}.productId"), "Produto não encontrado ou inativo."));
        };
        if let Some(technician) = row.technician_id {
            require_member(tx, technician, &format!("{field}.technicianId")).await?;
        }
        let kind: String = product.try_get_by_index(0)?;
        row.line = i as i16 + 1;
        row.kind = if kind == "service" { "service".into() } else { "product".into() };
        row.description = Some(text(&row.description).unwrap_or(product.try_get_by_index(1)?));
        let price = scale(row.unit_price.unwrap_or(product.try_get_by_index(2)?), 2);
        row.unit_price = Some(price);
        let item_discount = scale(row.discount_amount.unwrap_or_default(), 2);
        row.discount_amount = Some(item_discount);
        let gross = scale(row.quantity.unwrap_or_default() * price, 2);
        if item_discount > gross {
            return Err(Error::invalid(&format!("{field}.discountAmount"), "O desconto não pode ser maior que o valor do item."));
        }
        row.total = scale(gross - item_discount, 2);
        if row.kind == "service" {
            services += row.total;
        } else {
            products += row.total;
        }
    }
    if discount > products + services {
        return Err(Error::invalid("discountAmount", "O desconto não pode ser maior que os itens."));
    }
    Ok((scale(products, 2), scale(services, 2), scale(products + services - discount + other, 2)))
}

/// The parts of the body
fn body_parts(items: &[ItemBody]) -> Vec<Line> {
    items.iter().filter(|i| i.kind == "product").map(|i| Line::new(i.product_id.unwrap_or_default(), i.quantity)).collect()
}

async fn stored_items(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<Vec<service_order_item::Model>> {
    Ok(service_order_item::Entity::find()
        .filter(service_order_item::Column::TenantId.eq(tenant))
        .filter(service_order_item::Column::ServiceOrderId.eq(id))
        .order_by_asc(service_order_item::Column::Line)
        .order_by_asc(service_order_item::Column::Id)
        .all(db)
        .await?)
}

/// The parts (products) not yet out of the stock
fn parts(items: &[service_order_item::Model]) -> Vec<Line> {
    items.iter().filter(|i| i.kind == "product" && !i.stock_applied).map(|i| Line::new(i.product_id, Some(i.quantity))).collect()
}

async fn stored_parts(tx: &Tx<'_>, id: Uuid) -> Result<Vec<Line>> {
    Ok(parts(&stored_items(&tx.txn, tx.tenant(), id).await?))
}

/// Records a change of status
async fn history(tx: &Tx<'_>, order: Uuid, from: Option<&str>, to: &str, notes: Option<&str>) -> Result<()> {
    let now = clock::now();
    service_order_status_history::Entity::insert(service_order_status_history::ActiveModel {
        tenant_id: Set(tx.tenant().to_string()), id: Set(Uuid::now_v7()), created_at: Set(now), created_by: Set(Some(tx.actor.user)),
        service_order_id: Set(order), from_status: Set(from.map(str::to_string)), to_status: Set(to.to_string()),
        notes: Set(notes.map(str::trim).filter(|n| !n.is_empty()).map(str::to_string)), changed_at: Set(now),
    })
    .exec_without_returning(&tx.txn)
    .await?;
    Ok(())
}

/// The order moved to the status, recorded in its history
async fn move_to(tx: &Tx<'_>, order: &service_order::Model, active: &mut service_order::ActiveModel, to: &str, notes: Option<&str>) -> Result<()> {
    active.status = Set(to.into());
    history(tx, order.id, Some(&order.status), to, notes).await
}

impl Resource for ServiceOrders {
    type Entity = service_order::Entity;
    type Model = service_order::Model;
    type Active = service_order::ActiveModel;
    type Body = OrderBody;
    type View = OrderView;

    const ENTITY: &'static str = "ServiceOrder";
    const PERMISSION: &'static str = "service_orders";
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("status", "status", Kind::Text, false),
        col("priority", "priority", Kind::Text, false),
        col("customerId", "customer_id", Kind::Uuid, false),
        col("contactName", "contact_name", Kind::Text, true),
        col("contactPhone", "contact_phone", Kind::Text, true),
        col("storeId", "store_id", Kind::Uuid, false),
        col("warehouseId", "warehouse_id", Kind::Uuid, false),
        col("technicianId", "technician_id", Kind::Uuid, true),
        col("attendantId", "attendant_id", Kind::Uuid, true),
        col("serviceLocation", "service_location", Kind::Text, false),
        col("openedAt", "opened_at", Kind::Instant, false),
        col("promisedAt", "promised_at", Kind::Instant, true),
        col("startedAt", "started_at", Kind::Instant, true),
        col("completedAt", "completed_at", Kind::Instant, true),
        col("deliveredAt", "delivered_at", Kind::Instant, true),
        col("cancelledAt", "cancelled_at", Kind::Instant, true),
        col("reportedIssue", "reported_issue", Kind::Text, false),
        col("approvalStatus", "approval_status", Kind::Text, true),
        col("warrantyDays", "warranty_days", Kind::Int, false),
        col("warrantyUntil", "warranty_until", Kind::Date, true),
        col("subtotalProducts", "subtotal_products", Kind::Decimal, false),
        col("subtotalServices", "subtotal_services", Kind::Decimal, false),
        col("discountAmount", "discount_amount", Kind::Decimal, false),
        col("otherAmount", "other_amount", Kind::Decimal, false),
        col("total", "total", Kind::Decimal, false),
        col("paidAmount", "paid_amount", Kind::Decimal, false),
        col("stockReserved", "stock_reserved", Kind::Bool, false),
        col("salesOrderId", "sales_order_id", Kind::Uuid, true),
        col("paymentTermId", "payment_term_id", Kind::Uuid, true),
    ];
    /// q is handled by the filter: it also looks in the customer and the equipments
    const EXTRA: &'static [&'static str] = &["q", "openedFrom", "openedTo", "promisedFrom", "promisedTo", "overdue"];

    fn view(m: &service_order::Model) -> OrderView {
        OrderView {
            id: m.id, number: m.number, code: m.code.clone(), status: m.status.clone(), priority: m.priority.clone(),
            customer_id: m.customer_id, contact_name: m.contact_name.clone(), contact_phone: m.contact_phone.clone(), store_id: m.store_id,
            warehouse_id: m.warehouse_id, technician_id: m.technician_id, attendant_id: m.attendant_id,
            service_location: m.service_location.clone(), service_address: m.service_address.clone(), opened_at: m.opened_at,
            promised_at: m.promised_at, started_at: m.started_at, completed_at: m.completed_at, delivered_at: m.delivered_at,
            cancelled_at: m.cancelled_at, cancel_reason: m.cancel_reason.clone(), reported_issue: m.reported_issue.clone(),
            diagnosis: m.diagnosis.clone(), solution: m.solution.clone(), internal_notes: m.internal_notes.clone(),
            customer_notes: m.customer_notes.clone(), approval_status: m.approval_status.clone(), approved_at: m.approved_at,
            approved_by_name: m.approved_by_name.clone(), approval_channel: m.approval_channel.clone(), warranty_days: m.warranty_days,
            warranty_until: m.warranty_until, subtotal_products: scaled(m.subtotal_products, 2), subtotal_services: scaled(m.subtotal_services, 2),
            discount_amount: scaled(m.discount_amount, 2), other_amount: scaled(m.other_amount, 2), total: scaled(m.total, 2),
            paid_amount: scaled(m.paid_amount, 2), stock_reserved: m.stock_reserved, customer_signature_path: m.customer_signature_path.clone(),
            technician_signature_path: m.technician_signature_path.clone(), sales_order_id: m.sales_order_id, payment_term_id: m.payment_term_id,
            equipments: Vec::new(), items: Vec::new(), customer_signature_url: None, technician_signature_url: None, overdue: None,
            history: None,
        }
    }

    /// Passwords only for the technician; costs need view_cost; the signatures and overdue
    fn show(view: &mut OrderView, actor: &Actor) {
        let technician = actor.access.can(VIEW_ALL) || view.technician_id == Some(actor.user);
        if !technician {
            for e in &mut view.equipments {
                e.password_hint = None;
            }
        }
        if !actor.access.can(VIEW_COST) {
            for i in &mut view.items {
                i.unit_cost = None;
            }
        }
        view.customer_signature_url = Some(actor.images.url(view.customer_signature_path.as_deref()));
        view.technician_signature_url = Some(actor.images.url(view.technician_signature_path.as_deref()));
        view.overdue = Some(overdue(view.promised_at, &view.status));
    }

    /// The status history of each order
    async fn decorate(txn: &DatabaseTransaction, actor: &Actor, views: &mut [OrderView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let rows = service_order_status_history::Entity::find()
            .filter(service_order_status_history::Column::TenantId.eq(&actor.tenant))
            .filter(service_order_status_history::Column::ServiceOrderId.is_in(ids))
            .order_by_asc(service_order_status_history::Column::ChangedAt)
            .order_by_asc(service_order_status_history::Column::Id)
            .all(txn)
            .await?;
        for v in views.iter_mut() {
            v.history = Some(Vec::new());
        }
        for r in rows {
            if let Some(v) = views.iter_mut().find(|v| v.id == r.service_order_id) {
                v.history.get_or_insert_with(Vec::new).push(HistoryView {
                    id: r.id, created_at: r.created_at, created_by: r.created_by, service_order_id: r.service_order_id,
                    from_status: r.from_status, to_status: r.to_status, notes: r.notes, changed_at: r.changed_at,
                });
            }
        }
        Ok(())
    }

    fn owner(actor: &Actor) -> Option<&'static [&'static str]> {
        (!actor.access.can(VIEW_ALL)).then_some(&["technician_id", "attendant_id"])
    }

    fn filter(params: &[(String, String)]) -> Result<Condition> {
        let mut c = Condition::all();
        for (name, column, after, from) in [("openedFrom", service_order::Column::OpenedAt, 0, true), ("openedTo", service_order::Column::OpenedAt, 1, false),
            ("promisedFrom", service_order::Column::PromisedAt, 0, true), ("promisedTo", service_order::Column::PromisedAt, 1, false)] {
            if let Some(date) = filters::date_param(params, name)? {
                let at = clock::start_of_day(date + chrono::Duration::days(after));
                c = c.add(if from { column.gte(at) } else { column.lt(at) });
            }
        }
        if filters::flag(params, "overdue") {
            c = c.add(service_order::Column::PromisedAt.lt(clock::now()))
                .add(service_order::Column::Status.is_not_in(DONE));
        }
        if let Some(q) = filters::text_param(params, "q").filter(|q| !q.trim().is_empty()) {
            let pattern = format!("%{}%", filters::escape_like(q.trim()));
            let like = |column: &str| format!("public.search_text({column}) like public.search_text($1) escape '!'");
            let mut any = filters::search(&q, &["code", "contact_name", "reported_issue"]);
            any = any.add(Expr::cust_with_values(format!("customer_id in (select p.id from partner p where p.tenant_id = service_order.tenant_id \
                and {})", like("p.name")), [pattern.clone()]));
            for column in ["e.serial_number", "e.imei", "e.model", "e.equipment_type"] {
                any = any.add(Expr::cust_with_values(format!("exists (select 1 from service_order_equipment e where e.tenant_id = service_order.tenant_id \
                    and e.service_order_id = service_order.id and {})", like(column)), [pattern.clone()]));
            }
            c = c.add(any);
        }
        Ok(c)
    }

    fn normalize(b: &mut OrderBody) {
        b.priority.get_or_insert_with(|| "normal".into());
        b.service_location.get_or_insert_with(|| "in_store".into());
    }

    fn restore(b: &mut OrderBody, s: &serde_json::Value) {
        b.kept = OrderKept {
            number: s["number"].as_i64(), code: s["code"].as_str().map(str::to_string), status: s["status"].as_str().map(str::to_string),
            opened_at: s["openedAt"].as_str().and_then(|t| chrono::DateTime::parse_from_rfc3339(t).ok()), ..Default::default()
        };
    }

    fn fill(b: &OrderBody, a: &mut service_order::ActiveModel, existing: Option<&service_order::Model>) {
        let k = &b.kept;
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.opened_at = Set(e.opened_at);
                a.started_at = Set(e.started_at);
                a.approval_status = Set(e.approval_status.clone());
                a.approved_at = Set(e.approved_at);
                a.approved_by_name = Set(e.approved_by_name.clone());
                a.approval_channel = Set(e.approval_channel.clone());
                a.stock_reserved = Set(e.stock_reserved);
                a.customer_signature_path = Set(e.customer_signature_path.clone());
                a.technician_signature_path = Set(e.technician_signature_path.clone());
                a.sales_order_id = Set(e.sales_order_id);
            }
            None => {
                a.number = Set(k.number.unwrap_or_default());
                a.code = Set(k.code.clone().unwrap_or_default());
                a.status = Set(k.status.clone().unwrap_or_else(|| "open".into()));
                a.opened_at = Set(k.opened_at.unwrap_or_else(clock::now));
                a.started_at = Set(None);
                a.approval_status = Set(None);
                a.approved_at = Set(None);
                a.approved_by_name = Set(None);
                a.approval_channel = Set(None);
                a.stock_reserved = Set(false);
                a.customer_signature_path = Set(None);
                a.technician_signature_path = Set(None);
                a.sales_order_id = Set(None);
            }
        }
        a.priority = Set(b.priority.clone().unwrap_or_else(|| "normal".into()));
        a.customer_id = Set(b.customer_id.unwrap_or_default());
        a.contact_name = Set(b.contact_name.clone());
        a.contact_phone = Set(b.contact_phone.clone());
        a.store_id = Set(b.store_id.unwrap_or_default());
        a.warehouse_id = Set(b.warehouse_id.unwrap_or_default());
        a.technician_id = Set(b.technician_id);
        a.attendant_id = Set(b.attendant_id);
        a.service_location = Set(b.service_location.clone().unwrap_or_else(|| "in_store".into()));
        a.service_address = Set(b.service_address.clone());
        a.promised_at = Set(b.promised_at);
        a.completed_at = Set(None);
        a.delivered_at = Set(None);
        a.cancelled_at = Set(None);
        a.cancel_reason = Set(None);
        a.reported_issue = Set(b.reported_issue.clone().unwrap_or_default());
        a.diagnosis = Set(b.diagnosis.clone());
        a.solution = Set(b.solution.clone());
        a.internal_notes = Set(b.internal_notes.clone());
        a.customer_notes = Set(b.customer_notes.clone());
        a.warranty_days = Set(b.warranty_days.unwrap_or(90));
        a.warranty_until = Set(None);
        a.subtotal_products = Set(k.subtotal_products);
        a.subtotal_services = Set(k.subtotal_services);
        a.discount_amount = Set(scale(b.discount_amount.unwrap_or_default(), 2));
        a.other_amount = Set(scale(b.other_amount.unwrap_or_default(), 2));
        a.total = Set(k.total);
        a.paid_amount = Set(Decimal::new(0, 2));
        a.payment_term_id = Set(b.payment_term_id);
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut OrderBody, existing: Option<&service_order::Model>) -> Result<()> {
        let actor = tx.actor;
        if let Some(e) = existing {
            crud::require_editable(&e.status, &EDITABLE)?;
            b.attendant_id = e.attendant_id;
            // The technician changes by /assign
            b.technician_id = e.technician_id;
        } else if b.kept.number.is_none() {
            let (number, code) = crud::next_number(tx, "service_order").await?;
            b.kept = OrderKept { number: Some(number), code: Some(code), status: Some("open".into()), opened_at: Some(clock::now()),
                ..Default::default() };
            if b.attendant_id.is_none() || !actor.access.can(VIEW_ALL) {
                b.attendant_id = Some(actor.user);
            }
            if b.technician_id.is_some() {
                actor.require("service_orders.assign")?;
            }
        }
        let customer = match b.customer_id {
            Some(id) => tx.txn.query_one_raw(stmt("select name, active from partner where tenant_id = $1 and id = $2",
                vec![tx.tenant().into(), id.into()])).await?,
            None => None,
        };
        let Some(customer) = customer.filter(|r| r.try_get_by_index::<bool>(1).unwrap_or(false)) else {
            return Err(Error::invalid("customerId", "Cliente não encontrado."));
        };
        if text(&b.contact_name).is_none() {
            b.contact_name = Some(customer.try_get_by_index(0)?);
        }
        let store = b.store_id.unwrap_or_default();
        if !crud::exists::<Stores>(&tx.txn, tx.tenant(), store).await? {
            return Err(Error::invalid("storeId", "Loja não encontrada."));
        }
        if b.warehouse_id.is_none() {
            let row = tx.txn.query_one_raw(stmt("select id from warehouse where tenant_id = $1 and store_id = $2 and is_default order by id limit 1",
                vec![tx.tenant().into(), store.into()])).await?;
            let Some(row) = row else { return Err(Error::invalid("warehouseId", "A loja não tem depósito padrão.")) };
            b.warehouse_id = Some(row.try_get_by_index(0)?);
        }
        stock::require_warehouse(tx, b.warehouse_id, "warehouseId").await?;
        let of_store: Uuid = tx.txn.query_one_raw(stmt("select store_id from warehouse where tenant_id = $1 and id = $2",
            vec![tx.tenant().into(), b.warehouse_id.into()])).await?.ok_or(Error::NotFound)?.try_get_by_index(0)?;
        if of_store != store {
            return Err(Error::invalid("warehouseId", "O depósito deve ser da loja da OS."));
        }
        if let Some(technician) = b.technician_id {
            require_member(tx, technician, "technicianId").await?;
        }
        finance::require::<PaymentTerms>(tx, b.payment_term_id, "paymentTermId", "Condição de pagamento não encontrada.").await?;
        let (products, services, total) = totals(tx, &mut b.items, scale(b.discount_amount.unwrap_or_default(), 2),
            scale(b.other_amount.unwrap_or_default(), 2)).await?;
        b.kept.subtotal_products = products;
        b.kept.subtotal_services = services;
        b.kept.total = total;
        // While the work is on, the reservation follows the parts
        if let Some(e) = existing.filter(|e| e.stock_reserved) {
            stock::release(tx, e.warehouse_id, &stored_parts(tx, e.id).await?).await?;
            stock::reserve(tx, b.warehouse_id.unwrap_or_default(), &body_parts(&b.items)).await?;
        }
        Ok(())
    }

    async fn after_create(tx: &mut Tx<'_>, m: &service_order::Model) -> Result<()> {
        history(tx, m.id, None, "open", None).await
    }

    async fn before_delete(_: &mut Tx<'_>, m: &service_order::Model) -> Result<()> {
        if m.status != "open" {
            return Err(Error::Conflict("invalid_status", "Só uma OS aberta é excluída; cancele as demais.".into()));
        }
        Ok(())
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [OrderView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut equipments = crud::children_of::<Equipments>(txn, tenant, &ids).await?;
        let mut items = crud::children_of::<Items>(txn, tenant, &ids).await?;
        for v in views {
            v.equipments = equipments.remove(&v.id).unwrap_or_default();
            v.items = items.remove(&v.id).unwrap_or_default();
            v.items.sort_by_key(|i| (i.line, i.id));
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &OrderBody) -> Result<()> {
        crud::sync_children::<Equipments>(tx, parent, &b.equipments).await?;
        crud::sync_children::<Items>(tx, parent, &b.items).await
    }
}

// ---- Actions ----

/// The items of the order replaced, with the checks of a PUT
#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderItems)]
pub struct ItemsRequest {
    #[validate(custom(function = "at_most_500"), nested)]
    pub items: Option<Vec<ItemBody>>,
}

/// The equipments of the order replaced
#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderEquipments)]
pub struct EquipmentsRequest {
    #[validate(custom(function = "at_most_50"), nested)]
    pub equipments: Option<Vec<EquipmentBody>>,
}

fn editable(order: &service_order::Model) -> Result<()> {
    if !EDITABLE.contains(&order.status.as_str()) {
        return Err(crud::invalid_status(&order.status, "alterar"));
    }
    Ok(())
}

pub async fn replace_items(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: ItemsRequest) -> Result<OrderView> {
    let Some(rows) = r.items else { return Err(Error::invalid("items", rules::NULL)) };
    let mut rows: Vec<ItemBody> = rows.into_iter().map(|i| ItemBody { id: Some(Uuid::now_v7()), ..i }).collect();
    crud::act::<ServiceOrders>(db, actor, "service_orders.update", id, async |tx, order| {
        editable(order)?;
        let before = stored_parts(tx, id).await?;
        let (products, services, total) = totals(tx, &mut rows, order.discount_amount, order.other_amount).await?;
        crud::sync_children::<Items>(tx, id, &rows).await?;
        if order.stock_reserved {
            stock::release(tx, order.warehouse_id, &before).await?;
            stock::reserve(tx, order.warehouse_id, &body_parts(&rows)).await?;
        }
        let mut active = order.clone().into_active_model();
        active.subtotal_products = Set(products);
        active.subtotal_services = Set(services);
        active.total = Set(total);
        Ok(active)
    })
    .await
}

pub async fn replace_equipments(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: EquipmentsRequest) -> Result<OrderView> {
    let Some(rows) = r.equipments else { return Err(Error::invalid("equipments", rules::NULL)) };
    let rows: Vec<EquipmentBody> = rows.into_iter().map(|e| EquipmentBody { id: Some(Uuid::now_v7()), ..e }).collect();
    crud::act::<ServiceOrders>(db, actor, "service_orders.update", id, async |tx, order| {
        editable(order)?;
        crud::sync_children::<Equipments>(tx, id, &rows).await?;
        Ok(order.clone().into_active_model())
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderAssign)]
#[serde(rename_all = "camelCase")]
pub struct AssignRequest {
    pub technician_id: Option<Uuid>,
}

pub async fn assign(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: AssignRequest) -> Result<OrderView> {
    let Some(technician) = r.technician_id else { return Err(Error::invalid("technicianId", rules::NULL)) };
    crud::act::<ServiceOrders>(db, actor, "service_orders.assign", id, async |tx, order| {
        if order.status == "delivered" || order.status == "cancelled" {
            return Err(crud::invalid_status(&order.status, "atribuir"));
        }
        require_member(tx, technician, "technicianId").await?;
        let mut active = order.clone().into_active_model();
        active.technician_id = Set(Some(technician));
        Ok(active)
    })
    .await
}

/// The parts that left the stock come back at the cost they left with
async fn return_parts(tx: &mut Tx<'_>, order: &service_order::Model) -> Result<()> {
    let applied: Vec<service_order_item::Model> = stored_items(&tx.txn, tx.tenant(), order.id).await?.into_iter().filter(|i| i.stock_applied).collect();
    let lines: Vec<Line> = applied.iter().map(|i| Line { unit_cost: Some(i.unit_cost), ..Line::new(i.product_id, Some(i.quantity)) }).collect();
    stock::move_lines(tx, order.warehouse_id, IN, &Source::of("service_order_return", "service_order", order.id), &lines, false).await?;
    for item in applied {
        let mut active = item.into_active_model();
        active.stock_applied = Set(false);
        crud::stamp(&mut active, false, tx.actor);
        active.update(&tx.txn).await?;
    }
    Ok(())
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderStatus)]
pub struct StatusRequest {
    pub status: Option<String>,
    pub notes: Option<String>,
}

/// The transitions of 04 §11.4 that need no data: into in_progress the parts are reserved
/// (and startedAt set the first time); reopening a completed order brings its parts back to
/// the stock and needs service_orders.complete; cancelled is /cancel
pub async fn move_status(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: StatusRequest) -> Result<OrderView> {
    let mut errs = stock::Errors::default();
    match &r.status {
        None => errs.add("status", rules::NULL),
        Some(s) => errs.rule("status", rules::one_of(s, "diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled")),
    }
    if r.notes.as_ref().is_some_and(|n| n.chars().count() > 1000) {
        errs.add("notes", "tamanho deve ser entre 0 e 1000");
    }
    errs.check()?;
    let to = r.status.unwrap_or_default();
    if to == "cancelled" {
        let reason = text(&r.notes).unwrap_or_else(|| "Cancelada".into());
        return cancel_with(db, actor, id, reason).await;
    }
    crud::act::<ServiceOrders>(db, actor, "service_orders.update", id, async |tx, order| {
        if !transitions(&order.status).contains(&to.as_str()) {
            return Err(Error::Conflict("invalid_transition", format!("A OS não vai de {} para {to}.", order.status)));
        }
        let mut active = order.clone().into_active_model();
        if order.status == "completed" {
            tx.actor.require("service_orders.complete")?;
            return_parts(tx, order).await?;
            active.completed_at = Set(None);
            active.warranty_until = Set(None);
        }
        if to == "in_progress" {
            if order.started_at.is_none() {
                active.started_at = Set(Some(clock::now()));
            }
            if !order.stock_reserved {
                stock::reserve(tx, order.warehouse_id, &stored_parts(tx, id).await?).await?;
                active.stock_reserved = Set(true);
            }
        }
        if to == "awaiting_approval" {
            active.approval_status = Set(Some("pending".into()));
        }
        move_to(tx, order, &mut active, &to, r.notes.as_deref()).await?;
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderApproval)]
#[serde(rename_all = "camelCase")]
pub struct ApprovalRequest {
    pub approved: Option<bool>,
    pub approved_by_name: Option<String>,
    pub channel: Option<String>,
}

/// The customer's answer to the quote: rejected, it stays waiting (completed with what was
/// done, the diagnosis fee)
pub async fn approval(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: ApprovalRequest) -> Result<OrderView> {
    let mut errs = stock::Errors::default();
    if r.approved.is_none() {
        errs.add("approved", rules::NULL);
    }
    if r.approved_by_name.as_ref().is_some_and(|n| n.chars().count() > 255) {
        errs.add("approvedByName", "tamanho deve ser entre 0 e 255");
    }
    if let Some(c) = &r.channel {
        errs.rule("channel", rules::one_of(c, "presencial|whatsapp|telefone|email"));
    }
    errs.check()?;
    let approved = r.approved.unwrap_or_default();
    crud::act::<ServiceOrders>(db, actor, "service_orders.update", id, async |tx, order| {
        if order.status != "awaiting_approval" {
            return Err(crud::invalid_status(&order.status, "aprovar"));
        }
        let mut active = order.clone().into_active_model();
        active.approval_status = Set(Some(if approved { "approved" } else { "rejected" }.into()));
        active.approved_at = Set(Some(clock::now()));
        active.approved_by_name = Set(r.approved_by_name.clone());
        active.approval_channel = Set(r.channel.clone());
        if approved {
            let by = r.approved_by_name.clone().unwrap_or_else(|| "cliente".into());
            move_to(tx, order, &mut active, "approved", Some(&format!("Aprovada por {by}"))).await?;
        } else {
            history(tx, order.id, Some(&order.status), &order.status, Some("Orçamento recusado")).await?;
        }
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderComplete)]
#[serde(rename_all = "camelCase")]
pub struct CompleteRequest {
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub diagnosis: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub solution: Option<String>,
    #[validate(custom(function = "check_warranty"))]
    pub warranty_days: Option<i32>,
}

/// Takes the parts out of the stock: → completed
pub async fn complete(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: CompleteRequest) -> Result<OrderView> {
    crud::act::<ServiceOrders>(db, actor, "service_orders.complete", id, async |tx, order| {
        let rejected = order.status == "awaiting_approval" && order.approval_status.as_deref() == Some("rejected");
        if order.status != "in_progress" && !rejected {
            return Err(crud::invalid_status(&order.status, "concluir"));
        }
        let mut active = order.clone().into_active_model();
        let diagnosis = r.diagnosis.clone().or(order.diagnosis.clone());
        let solution = r.solution.clone().or(order.solution.clone());
        if text(&diagnosis).is_none() && text(&solution).is_none() {
            return Err(Error::invalid("solution", "Informe o diagnóstico ou a solução."));
        }
        active.diagnosis = Set(diagnosis);
        active.solution = Set(solution);
        let warranty = r.warranty_days.unwrap_or(order.warranty_days);
        active.warranty_days = Set(warranty);
        let items = stored_items(&tx.txn, tx.tenant(), id).await?;
        let lines = parts(&items);
        if order.stock_reserved {
            stock::release(tx, order.warehouse_id, &lines).await?;
            active.stock_reserved = Set(false);
        }
        let moved = stock::move_lines(tx, order.warehouse_id, OUT, &Source::of("service_order", "service_order", id), &lines, false).await?;
        let pieces = items.into_iter().filter(|i| i.kind == "product" && !i.stock_applied);
        for (item, m) in pieces.zip(moved) {
            let cost = match m {
                Some(m) => m.unit_cost,
                None => tx.txn.query_one_raw(stmt("select average_cost from product where tenant_id = $1 and id = $2",
                    vec![tx.tenant().into(), item.product_id.into()])).await?
                    .map(|r| r.try_get_by_index::<Decimal>(0)).transpose()?.unwrap_or_default(),
            };
            let mut row = item.into_active_model();
            row.unit_cost = Set(scale(cost, 4));
            row.stock_applied = Set(true);
            crud::stamp(&mut row, false, tx.actor);
            row.update(&tx.txn).await?;
        }
        active.completed_at = Set(Some(clock::now()));
        active.warranty_until = Set(Some(clock::today() + chrono::Duration::days(warranty.max(0) as i64)));
        move_to(tx, order, &mut active, "completed", None).await?;
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ServiceOrderDeliver)]
#[serde(rename_all = "camelCase")]
pub struct DeliverRequest {
    pub payment_term_id: Option<Uuid>,
    /// PNG of the customer's signature, in base64
    pub signature: Option<String>,
    #[validate(custom(function = "at_most_20"), nested)]
    pub payments: Option<Vec<PaymentBody>>,
}

/// Delivers a completed order: payments covering the total or a payment term (one
/// receivable), with the rules of the sale (04 §11.3), in the category of what weighs more
/// (services or parts)
async fn deliver_work(tx: &mut Tx<'_>, order: &service_order::Model, term: Option<Uuid>, payments: &[Payment])
    -> Result<service_order::ActiveModel> {
    if order.status != "completed" {
        return Err(crud::invalid_status(&order.status, "entregar"));
    }
    let category = if order.subtotal_services < order.subtotal_products { ledger::SALES_CATEGORY } else { ledger::SERVICES_CATEGORY };
    let charge = Charge {
        source_type: "service_order", source_id: order.id, label: format!("OS {}", order.code), customer: Some(order.customer_id),
        store: order.store_id, issue_date: clock::today(), payment_term: term.or(order.payment_term_id), total: order.total,
        category_code: category,
    };
    if payments.is_empty() && order.total > Decimal::ZERO {
        let installments = match charge.payment_term {
            Some(t) => ledger::term_installments(tx, t).await?,
            None => None,
        };
        let Some(installments) = installments else {
            return Err(Error::invalid("payments", "Informe os pagamentos ou a condição de pagamento."));
        };
        charges::receivable(tx, &charge, &installments).await?;
    } else if !payments.is_empty() {
        let checked = charges::check_payments(tx, &charge, payments).await?;
        charges::collect(tx, &charge, payments, &checked).await?;
    }
    let mut active = order.clone().into_active_model();
    active.paid_amount = Set(scale(order.total, 2));
    active.delivered_at = Set(Some(clock::now()));
    move_to(tx, order, &mut active, "delivered", None).await?;
    Ok(active)
}

fn signature_bytes(signature: &Option<String>) -> Result<Option<Vec<u8>>> {
    let Some(text) = signature.as_deref().map(str::trim).filter(|s| !s.is_empty()) else { return Ok(None) };
    let data = match text.strip_prefix("data:image/").and_then(|rest| rest.split_once(";base64,")) {
        Some((kind, data)) if kind.bytes().all(|b| b.is_ascii_lowercase()) => data,
        _ => text,
    };
    base64::engine::general_purpose::STANDARD.decode(data).map(Some)
        .map_err(|_| Error::invalid("signature", "A assinatura deve ser uma imagem PNG em base64."))
}

/// Delivers the order, with the customer's signature when given
pub async fn deliver(db: &DatabaseConnection, actor: &Actor, id: Uuid, r: DeliverRequest) -> Result<OrderView> {
    let payments: Vec<Payment> = r.payments.iter().flatten().map(PaymentBody::payment).collect();
    actor.require("service_orders.complete")?;
    let signature = signature_bytes(&r.signature)?;
    let deliver_in = async |key: Option<Option<String>>| -> Result<(Option<String>, ())> {
        let mut tx = Tx::begin(db, actor).await?;
        let existing = crud::find_visible::<ServiceOrders>(&tx.txn, actor, id, true).await?.ok_or(Error::NotFound)?;
        let mut previous = None;
        crud::edit::<ServiceOrders>(&mut tx, &existing, async |tx, order| {
            let mut active = deliver_work(tx, order, r.payment_term_id, &payments).await?;
            if let Some(key) = &key {
                previous = order.customer_signature_path.clone();
                active.customer_signature_path = Set(key.clone());
            }
            Ok(active)
        })
        .await?;
        tx.commit().await?;
        Ok((previous, ()))
    };
    match signature {
        None => deliver_in(None).await?.1,
        Some(data) => actor.images.replace(&format!("{}/service-orders/{id}/signature", actor.tenant), Some(data),
            async |key| deliver_in(Some(key)).await).await?,
    }
    crud::one::<ServiceOrders>(db, actor, id).await
}

pub async fn cancel(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: CancelRequest) -> Result<OrderView> {
    let reason = sales::reason(&request)?;
    cancel_with(db, actor, id, reason).await
}

/// Any status before delivered → cancelled: the reservation released and the parts back
async fn cancel_with(db: &DatabaseConnection, actor: &Actor, id: Uuid, reason: String) -> Result<OrderView> {
    crud::act::<ServiceOrders>(db, actor, "service_orders.cancel", id, async |tx, order| {
        if order.status == "delivered" || order.status == "cancelled" {
            return Err(crud::invalid_status(&order.status, "cancelar"));
        }
        let mut active = order.clone().into_active_model();
        if order.stock_reserved {
            stock::release(tx, order.warehouse_id, &stored_parts(tx, id).await?).await?;
            active.stock_reserved = Set(false);
        }
        return_parts(tx, order).await?;
        let reason = reason.trim().to_string();
        active.cancelled_at = Set(Some(clock::now()));
        active.cancel_reason = Set(Some(reason.clone()));
        move_to(tx, order, &mut active, "cancelled", Some(&reason)).await?;
        Ok(active)
    })
    .await
}

/// The PNG of the customer's or the technician's signature
pub async fn sign(db: &DatabaseConnection, actor: &Actor, id: Uuid, kind: Option<&str>, data: Vec<u8>) -> Result<OrderView> {
    actor.require("service_orders.update")?;
    let technician = match kind {
        Some("customer") => false,
        Some("technician") => true,
        _ => return Err(Error::invalid("kind", "Informe customer ou technician.")),
    };
    actor.images.replace(&format!("{}/service-orders/{id}/signature", actor.tenant), Some(data), async |key: Option<String>| {
        let mut tx = Tx::begin(db, actor).await?;
        let existing = crud::find_visible::<ServiceOrders>(&tx.txn, actor, id, true).await?.ok_or(Error::NotFound)?;
        if existing.status == "cancelled" {
            return Err(crud::invalid_status("cancelled", "assinar"));
        }
        let previous = if technician { existing.technician_signature_path.clone() } else { existing.customer_signature_path.clone() };
        crud::modify::<ServiceOrders>(&mut tx, &existing, |a| {
            if technician {
                a.technician_signature_path = Set(key.clone());
            } else {
                a.customer_signature_path = Set(key.clone());
            }
        }, None).await?;
        tx.commit().await?;
        Ok((previous, ()))
    })
    .await?;
    crud::one::<ServiceOrders>(db, actor, id).await
}

// ---- The board and the print ----

#[derive(Debug, FromQueryResult)]
struct Card {
    id: Uuid,
    code: String,
    priority: String,
    customer_id: Uuid,
    customer_name: Option<String>,
    technician_id: Option<Uuid>,
    promised_at: Option<Instant>,
    status: String,
    total: Decimal,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderCard)]
#[serde(rename_all = "camelCase")]
pub struct CardView {
    pub id: Uuid,
    pub code: String,
    pub priority: String,
    pub customer_id: Uuid,
    pub customer_name: Option<String>,
    pub technician_id: Option<Uuid>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promised_at: Option<Instant>,
    pub overdue: bool,
    pub total: String,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderColumn)]
pub struct BoardColumn {
    pub status: &'static str,
    pub count: i64,
    pub orders: Vec<CardView>,
}

/// The open orders by status (up to 50 in each), with the counts
pub async fn board(db: &DatabaseConnection, actor: &Actor) -> Result<Vec<BoardColumn>> {
    actor.require(&ServiceOrders::action("read"))?;
    let mut values: Vec<sea_orm::Value> = vec![actor.tenant.clone().into()];
    let mine = if actor.access.can(VIEW_ALL) {
        String::new()
    } else {
        values.push(actor.user.into());
        " and (o.technician_id = $2 or o.attendant_id = $2)".into()
    };
    let txn = tenant::read(db, &actor.tenant).await?;
    let counts = txn.query_all_raw(stmt(&format!("select o.status, count(*) from service_order o where o.tenant_id = $1{mine} group by o.status"),
        values.clone())).await?;
    let cards = Card::find_by_statement(stmt(&format!("select * from (select o.id, o.code, o.priority, o.customer_id, p.name as customer_name, \
        o.technician_id, o.promised_at, o.status, o.total, o.number, row_number() over (partition by o.status \
        order by o.promised_at is null, o.promised_at, o.number) as position from service_order o \
        left join partner p on p.tenant_id = o.tenant_id and p.id = o.customer_id where o.tenant_id = $1{mine}) ranked \
        where position <= 50 order by promised_at is null, promised_at, number"), values)).all(&txn).await?;
    let mut columns: Vec<BoardColumn> = BOARD.iter().map(|s| BoardColumn { status: s, count: 0, orders: Vec::new() }).collect();
    for row in counts {
        let status: String = row.try_get_by_index(0)?;
        if let Some(c) = columns.iter_mut().find(|c| c.status == status) {
            c.count = row.try_get_by_index(1)?;
        }
    }
    for card in cards {
        if let Some(c) = columns.iter_mut().find(|c| c.status == card.status) {
            c.orders.push(CardView {
                overdue: overdue(card.promised_at, &card.status), id: card.id, code: card.code, priority: card.priority,
                customer_id: card.customer_id, customer_name: card.customer_name, technician_id: card.technician_id,
                promised_at: card.promised_at, total: scaled(card.total, 2),
            });
        }
    }
    Ok(columns)
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ServiceOrderPrint)]
#[serde(rename_all = "camelCase")]
pub struct Printed {
    pub company: Option<Party>,
    pub store: Option<Party>,
    pub customer: Option<Party>,
    pub order: OrderView,
    pub total_in_words: String,
}

/// The data of the printed order (entry and delivery)
pub async fn print(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Printed> {
    actor.require(&ServiceOrders::action("read"))?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let order = crud::find_visible::<ServiceOrders>(&txn, actor, id, false).await?.ok_or(Error::NotFound)?;
    let customer = txn.query_one_raw(stmt("select name, document, email, phone from partner where tenant_id = $1 and id = $2",
        vec![actor.tenant.clone().into(), order.customer_id.into()])).await?;
    let customer = match customer {
        Some(r) => Some(Party {
            name: r.try_get_by_index(0)?, document: r.try_get_by_index(1)?, email: r.try_get_by_index(2)?,
            phone: order.contact_phone.clone().or(r.try_get_by_index(3)?), address: None,
        }),
        None => None,
    };
    let company = sales::company_party(&txn, &actor.tenant).await?;
    let store = sales::store_party(&txn, &actor.tenant, order.store_id).await?;
    let mut views = crud::present::<ServiceOrders>(&txn, &actor.tenant, std::slice::from_ref(&order)).await?;
    for v in &mut views {
        ServiceOrders::show(v, actor);
    }
    ServiceOrders::decorate(&txn, actor, &mut views).await?;
    let view = views.pop().ok_or(Error::NotFound)?;
    Ok(Printed { company, store, customer, order: view, total_in_words: sales::in_words(order.total) })
}
