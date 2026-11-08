//! The sales (04 §8, §11.1, §11.3): draft, quote, confirmed (stock reserved), completed (stock
//! out, money in) or cancelled/expired. Items and payments change while draft, quote or
//! confirmed (the reservation follows); POST with "complete": true creates and completes it at
//! once (POS, mobile). Without sales.view_all a seller only sees their own sales.

use chrono::NaiveDate;
use entity::{sales_order, sales_order_item, sales_order_payment};
use rust_decimal::{Decimal, RoundingStrategy};
use sea_orm::ActiveValue::Set;
use sea_orm::{ActiveModelTrait, ColumnTrait, Condition, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait,
    FromQueryResult, IntoActiveModel, QueryFilter, QueryOrder, TransactionTrait};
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
use crate::rules;
use crate::stock::{self, IN, Line, OUT, Source, scale, stmt};
use crate::tenant;

pub const VIEW_ALL: &str = "sales.view_all";
/// Until the company settings exist (02 §11)
pub const QUOTE_VALIDITY_DAYS: i64 = 15;
pub const CANCEL_WINDOW_DAYS: i64 = 7;
pub const MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL: Decimal = Decimal::TEN;
const EDITABLE: [&str; 3] = ["draft", "quote", "confirmed"];

fn check_money(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::at_least_zero(v)?;
    rules::digits(v, 13, 2)
}
fn check_amount(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::above_zero(v)?;
    rules::digits(v, 13, 2)
}
fn check_quantity(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::above_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_percent(v: &Decimal) -> std::result::Result<(), ValidationError> {
    rules::percent(v)
}
fn check_channel(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "counter|pos|mobile|phone|online|field")
}
fn check_status(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "draft|quote|confirmed|completed|cancelled|expired")
}
fn check_document(v: &str) -> std::result::Result<(), ValidationError> {
    if (v.len() == 11 || v.len() == 14) && v.bytes().all(|b| b.is_ascii_digit()) {
        return Ok(());
    }
    Err(rules::error("pattern", "Informe o CPF ou o CNPJ com 11 ou 14 dígitos."))
}
fn check_installments(v: i16) -> std::result::Result<(), ValidationError> {
    if v < 1 {
        return Err(rules::error("range", "deve ser maior que ou igual à 1"));
    }
    if v > 48 {
        return Err(rules::error("range", "deve ser menor que ou igual à 48"));
    }
    Ok(())
}
fn not_empty_500<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    if list.is_empty() {
        return Err(rules::error("not_empty", rules::EMPTY));
    }
    rules::at_most(list, 500)
}
fn at_most_20<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 20)
}

fn percent_of(value: Decimal, percent: Decimal) -> Decimal {
    scale(value * percent / Decimal::ONE_HUNDRED, 2)
}

fn blank(v: &Option<String>) -> bool {
    v.as_deref().is_none_or(|s| s.trim().is_empty())
}

// ---- The record ----

pub struct SalesOrders;
pub struct Items;
pub struct Payments;

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = SalesOrderItemBody)]
#[serde(rename_all = "camelCase")]
pub struct ItemBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
    /// Snapshot of the product name when blank
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_quantity"))]
    pub quantity: Option<Decimal>,
    /// The current price of the product (the promotion while it runs) when not given
    #[validate(custom(function = "check_money"))]
    pub unit_price: Option<Decimal>,
    /// Gives discountAmount when set
    #[validate(custom(function = "check_percent"))]
    pub discount_percent: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub discount_amount: Option<Decimal>,
    #[validate(custom(function = "check_percent"))]
    pub commission_percent: Option<Decimal>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[serde(skip)]
    pub line: i16,
    #[serde(skip)]
    pub unit_code: Option<String>,
    #[serde(skip)]
    pub apportioned: Decimal,
    #[serde(skip)]
    pub total: Decimal,
    #[serde(skip)]
    pub unit_cost: Decimal,
}

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = SalesOrderPaymentBody)]
#[serde(rename_all = "camelCase")]
pub struct PaymentBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub payment_method_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_amount"))]
    pub amount: Option<Decimal>,
    #[validate(custom(function = "check_installments"))]
    pub installments: Option<i16>,
    /// Cash handed over: the change is receivedAmount - amount
    #[validate(custom(function = "check_money"))]
    pub received_amount: Option<Decimal>,
    #[validate(length(max = 60, message = "tamanho deve ser entre 0 e 60"))]
    pub authorization_code: Option<String>,
    #[validate(length(max = 30, message = "tamanho deve ser entre 0 e 30"))]
    pub card_brand: Option<String>,
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub pix_txid: Option<String>,
    /// First due date of a receivable (store credit, bank slip); 30 days after the sale when
    /// not given
    pub first_due_date: Option<NaiveDate>,
    #[validate(length(max = 1000, message = "tamanho deve ser entre 0 e 1000"))]
    pub notes: Option<String>,
}

impl PaymentBody {
    pub fn payment(&self) -> Payment {
        Payment { method: self.payment_method_id, amount: self.amount.unwrap_or_default(), installments: self.installments.unwrap_or(1),
            received: self.received_amount, first_due_date: self.first_due_date }
    }
}

/// What a sale keeps that its body does not carry, computed by the API or by its actions
#[derive(Debug, Default, Clone)]
pub struct SaleKept {
    pub number: Option<i64>,
    pub code: Option<String>,
    pub cash_session_id: Option<Uuid>,
    pub service_order_id: Option<Uuid>,
    pub approved_discount_by: Option<Uuid>,
    pub confirmed_at: Option<Instant>,
    pub completed_at: Option<Instant>,
    pub subtotal: Decimal,
    pub discount_amount: Decimal,
    pub total: Decimal,
    pub total_cost: Decimal,
    pub paid_amount: Decimal,
    pub change_amount: Decimal,
}

#[derive(Debug, Clone, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = SalesOrderBody)]
#[serde(rename_all = "camelCase")]
pub struct SaleBody {
    #[validate(custom(function = "check_channel"))]
    pub channel: Option<String>,
    /// On create draft (default) or quote; afterwards changed by the actions only
    #[validate(custom(function = "check_status"))]
    pub status: Option<String>,
    /// null: the final consumer
    pub customer_id: Option<Uuid>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub customer_name: Option<String>,
    #[validate(custom(function = "check_document"))]
    pub customer_document: Option<String>,
    #[validate(required(message = "não deve ser nulo"))]
    pub store_id: Option<Uuid>,
    /// The default warehouse of the store when not given
    pub warehouse_id: Option<Uuid>,
    /// The user who creates it when not given
    pub seller_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    /// Of a quote: 15 days after it when not given
    pub valid_until: Option<NaiveDate>,
    pub delivery_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    /// General discount in percent of the items' total; gives generalDiscountAmount when set
    #[validate(custom(function = "check_percent"))]
    pub discount_percent: Option<Decimal>,
    /// General discount (beyond the items'), apportioned between them
    #[validate(custom(function = "check_money"))]
    pub general_discount_amount: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub freight_amount: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub other_amount: Option<Decimal>,
    pub shipping_address: Option<serde_json::Value>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub internal_notes: Option<String>,
    #[validate(custom(function = "not_empty_500"), nested)]
    #[serde(default)]
    pub items: Vec<ItemBody>,
    #[validate(custom(function = "at_most_20"), nested)]
    #[serde(default)]
    pub payments: Vec<PaymentBody>,
    /// On create, completes the sale with its payments (write only)
    pub complete: Option<bool>,
    #[serde(skip)]
    pub id: Option<Uuid>,
    #[serde(skip)]
    pub kept: SaleKept,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesOrderItem)]
#[serde(rename_all = "camelCase")]
pub struct ItemView {
    pub id: Uuid,
    pub line: i16,
    pub product_id: Uuid,
    pub description: String,
    pub unit_code: Option<String>,
    pub quantity: String,
    pub unit_price: String,
    pub discount_percent: String,
    pub discount_amount: String,
    /// Share of the general discount of the order (04 §11.1)
    pub apportioned_discount: String,
    /// round2(quantity × unitPrice) − discountAmount
    pub total: String,
    /// Average cost when the sale was completed; null without products.view_cost
    pub unit_cost: Option<String>,
    pub commission_percent: String,
    pub notes: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesOrderPayment)]
#[serde(rename_all = "camelCase")]
pub struct PaymentView {
    pub id: Uuid,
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

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesOrder)]
#[serde(rename_all = "camelCase")]
pub struct SaleView {
    pub id: Uuid,
    pub number: i64,
    /// PV-000001
    pub code: String,
    pub channel: String,
    pub status: String,
    pub customer_id: Option<Uuid>,
    pub customer_name: Option<String>,
    pub customer_document: Option<String>,
    pub store_id: Uuid,
    pub warehouse_id: Uuid,
    pub seller_id: Option<Uuid>,
    pub cash_session_id: Option<Uuid>,
    /// When the sale comes from a service order
    pub service_order_id: Option<Uuid>,
    pub issue_date: NaiveDate,
    pub valid_until: Option<NaiveDate>,
    pub delivery_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    /// Σ round2(quantity × unitPrice)
    pub subtotal: String,
    pub discount_percent: String,
    pub general_discount_amount: String,
    /// Σ discount of the items + general discount
    pub discount_amount: String,
    pub freight_amount: String,
    pub other_amount: String,
    /// subtotal − discountAmount + freightAmount + otherAmount
    pub total: String,
    /// Σ quantity × unitCost, for the margin; null without products.view_cost
    pub total_cost: Option<String>,
    pub paid_amount: String,
    pub change_amount: String,
    pub shipping_address: Option<serde_json::Value>,
    pub notes: Option<String>,
    pub internal_notes: Option<String>,
    pub approved_discount_by: Option<Uuid>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub confirmed_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub completed_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub cancelled_at: Option<Instant>,
    pub cancel_reason: Option<String>,
    pub items: Vec<ItemView>,
    pub payments: Vec<PaymentView>,
}

impl Child for Items {
    type Entity = sales_order_item::Entity;
    type Model = sales_order_item::Model;
    type Active = sales_order_item::ActiveModel;
    type Body = ItemBody;
    type View = ItemView;
    const PARENT: &'static str = "sales_order_id";

    fn id(b: &ItemBody) -> Option<Uuid> {
        b.id
    }
    fn fill(b: &ItemBody, a: &mut sales_order_item::ActiveModel) {
        a.line = Set(b.line);
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.description = Set(b.description.clone().unwrap_or_default());
        a.unit_code = Set(b.unit_code.clone());
        a.quantity = Set(scale(b.quantity.unwrap_or_default(), 4));
        a.unit_price = Set(scale(b.unit_price.unwrap_or_default(), 2));
        a.discount_percent = Set(scale(b.discount_percent.unwrap_or_default(), 4));
        a.discount_amount = Set(scale(b.discount_amount.unwrap_or_default(), 2));
        a.apportioned_discount = Set(scale(b.apportioned, 2));
        a.total = Set(scale(b.total, 2));
        a.unit_cost = Set(scale(b.unit_cost, 4));
        a.commission_percent = Set(scale(b.commission_percent.unwrap_or_default(), 4));
        a.notes = Set(b.notes.clone());
    }
    fn view(m: &sales_order_item::Model) -> ItemView {
        ItemView {
            id: m.id, line: m.line, product_id: m.product_id, description: m.description.clone(), unit_code: m.unit_code.clone(),
            quantity: scaled(m.quantity, 4), unit_price: scaled(m.unit_price, 2), discount_percent: scaled(m.discount_percent, 4),
            discount_amount: scaled(m.discount_amount, 2), apportioned_discount: scaled(m.apportioned_discount, 2),
            total: scaled(m.total, 2), unit_cost: Some(scaled(m.unit_cost, 4)), commission_percent: scaled(m.commission_percent, 4),
            notes: m.notes.clone(),
        }
    }
}

impl Child for Payments {
    type Entity = sales_order_payment::Entity;
    type Model = sales_order_payment::Model;
    type Active = sales_order_payment::ActiveModel;
    type Body = PaymentBody;
    type View = PaymentView;
    const PARENT: &'static str = "sales_order_id";

    fn id(b: &PaymentBody) -> Option<Uuid> {
        b.id
    }
    fn fill(b: &PaymentBody, a: &mut sales_order_payment::ActiveModel) {
        a.payment_method_id = Set(b.payment_method_id.unwrap_or_default());
        a.amount = Set(scale(b.amount.unwrap_or_default(), 2));
        a.installments = Set(b.installments.unwrap_or(1));
        a.received_amount = Set(b.received_amount.map(|d| scale(d, 2)));
        a.authorization_code = Set(b.authorization_code.clone());
        a.card_brand = Set(b.card_brand.clone());
        a.pix_txid = Set(b.pix_txid.clone());
        a.first_due_date = Set(b.first_due_date);
        a.notes = Set(b.notes.clone());
    }
    fn view(m: &sales_order_payment::Model) -> PaymentView {
        PaymentView {
            id: m.id, payment_method_id: m.payment_method_id, amount: scaled(m.amount, 2), installments: m.installments,
            received_amount: m.received_amount.map(|d| scaled(d, 2)), authorization_code: m.authorization_code.clone(),
            card_brand: m.card_brand.clone(), pix_txid: m.pix_txid.clone(), first_due_date: m.first_due_date, notes: m.notes.clone(),
        }
    }
}

fn hide_cost(view: &mut SaleView) {
    view.total_cost = None;
    for item in &mut view.items {
        item.unit_cost = None;
    }
}

impl Resource for SalesOrders {
    type Entity = sales_order::Entity;
    type Model = sales_order::Model;
    type Active = sales_order::ActiveModel;
    type Body = SaleBody;
    type View = SaleView;

    const ENTITY: &'static str = "SalesOrder";
    const PERMISSION: &'static str = "sales";
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("channel", "channel", Kind::Text, false),
        col("status", "status", Kind::Text, false),
        col("customerId", "customer_id", Kind::Uuid, true),
        col("customerName", "customer_name", Kind::Text, true),
        col("customerDocument", "customer_document", Kind::Text, true),
        col("storeId", "store_id", Kind::Uuid, false),
        col("warehouseId", "warehouse_id", Kind::Uuid, false),
        col("sellerId", "seller_id", Kind::Uuid, true),
        col("cashSessionId", "cash_session_id", Kind::Uuid, true),
        col("serviceOrderId", "service_order_id", Kind::Uuid, true),
        col("issueDate", "issue_date", Kind::Date, false),
        col("validUntil", "valid_until", Kind::Date, true),
        col("deliveryDate", "delivery_date", Kind::Date, true),
        col("paymentTermId", "payment_term_id", Kind::Uuid, true),
        col("subtotal", "subtotal", Kind::Decimal, false),
        col("discountPercent", "discount_percent", Kind::Decimal, false),
        col("generalDiscountAmount", "general_discount_amount", Kind::Decimal, false),
        col("discountAmount", "discount_amount", Kind::Decimal, false),
        col("freightAmount", "freight_amount", Kind::Decimal, false),
        col("otherAmount", "other_amount", Kind::Decimal, false),
        col("total", "total", Kind::Decimal, false),
        col("paidAmount", "paid_amount", Kind::Decimal, false),
        col("changeAmount", "change_amount", Kind::Decimal, false),
        col("notes", "notes", Kind::Text, true),
        col("internalNotes", "internal_notes", Kind::Text, true),
        col("approvedDiscountBy", "approved_discount_by", Kind::Uuid, true),
        col("confirmedAt", "confirmed_at", Kind::Instant, true),
        col("completedAt", "completed_at", Kind::Instant, true),
        col("cancelledAt", "cancelled_at", Kind::Instant, true),
        col("cancelReason", "cancel_reason", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "customer_name", "customer_document"];
    const EXTRA: &'static [&'static str] = &["dateFrom", "dateTo"];

    fn view(m: &sales_order::Model) -> SaleView {
        SaleView {
            id: m.id, number: m.number, code: m.code.clone(), channel: m.channel.clone(), status: m.status.clone(),
            customer_id: m.customer_id, customer_name: m.customer_name.clone(), customer_document: m.customer_document.clone(),
            store_id: m.store_id, warehouse_id: m.warehouse_id, seller_id: m.seller_id, cash_session_id: m.cash_session_id,
            service_order_id: m.service_order_id, issue_date: m.issue_date, valid_until: m.valid_until, delivery_date: m.delivery_date,
            payment_term_id: m.payment_term_id, subtotal: scaled(m.subtotal, 2), discount_percent: scaled(m.discount_percent, 4),
            general_discount_amount: scaled(m.general_discount_amount, 2), discount_amount: scaled(m.discount_amount, 2),
            freight_amount: scaled(m.freight_amount, 2), other_amount: scaled(m.other_amount, 2), total: scaled(m.total, 2),
            total_cost: Some(scaled(m.total_cost, 2)), paid_amount: scaled(m.paid_amount, 2), change_amount: scaled(m.change_amount, 2),
            shipping_address: m.shipping_address.clone(), notes: m.notes.clone(), internal_notes: m.internal_notes.clone(),
            approved_discount_by: m.approved_discount_by, confirmed_at: m.confirmed_at, completed_at: m.completed_at,
            cancelled_at: m.cancelled_at, cancel_reason: m.cancel_reason.clone(), items: Vec::new(), payments: Vec::new(),
        }
    }

    /// Costs need products.view_cost
    fn show(view: &mut SaleView, actor: &Actor) {
        if !actor.access.can(VIEW_COST) {
            hide_cost(view);
        }
    }

    fn owner(actor: &Actor) -> Option<&'static [&'static str]> {
        (!actor.access.can(VIEW_ALL)).then_some(&["seller_id"])
    }

    fn filter(params: &[(String, String)]) -> Result<Condition> {
        let mut c = Condition::all();
        if let Some(from) = filters::date_param(params, "dateFrom")? {
            c = c.add(sales_order::Column::IssueDate.gte(from));
        }
        if let Some(to) = filters::date_param(params, "dateTo")? {
            c = c.add(sales_order::Column::IssueDate.lte(to));
        }
        Ok(c)
    }

    fn normalize(b: &mut SaleBody) {
        b.channel.get_or_insert_with(|| "counter".into());
    }

    fn identify(b: &mut SaleBody, id: Uuid) {
        b.id = Some(id);
    }

    fn restore(b: &mut SaleBody, s: &serde_json::Value) {
        let instant = |name: &str| s[name].as_str().and_then(|t| chrono::DateTime::parse_from_rfc3339(t).ok());
        let id = |name: &str| s[name].as_str().and_then(|t| Uuid::parse_str(t).ok());
        b.kept = SaleKept {
            number: s["number"].as_i64(), code: s["code"].as_str().map(str::to_string), cash_session_id: id("cashSessionId"),
            service_order_id: id("serviceOrderId"), confirmed_at: instant("confirmedAt"), ..Default::default()
        };
        b.complete = None;
    }

    fn fill(b: &SaleBody, a: &mut sales_order::ActiveModel, existing: Option<&sales_order::Model>) {
        let k = &b.kept;
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.cash_session_id = Set(e.cash_session_id);
                a.service_order_id = Set(e.service_order_id);
                a.confirmed_at = Set(e.confirmed_at);
            }
            None => {
                a.number = Set(k.number.unwrap_or_default());
                a.code = Set(k.code.clone().unwrap_or_default());
                a.cash_session_id = Set(k.cash_session_id);
                a.service_order_id = Set(k.service_order_id);
                a.confirmed_at = Set(k.confirmed_at);
            }
        }
        a.channel = Set(b.channel.clone().unwrap_or_else(|| "counter".into()));
        a.status = Set(b.status.clone().unwrap_or_else(|| "draft".into()));
        a.customer_id = Set(b.customer_id);
        a.customer_name = Set(b.customer_name.clone());
        a.customer_document = Set(b.customer_document.clone());
        a.store_id = Set(b.store_id.unwrap_or_default());
        a.warehouse_id = Set(b.warehouse_id.unwrap_or_default());
        a.seller_id = Set(b.seller_id);
        a.issue_date = Set(b.issue_date.unwrap_or_else(clock::today));
        a.valid_until = Set(b.valid_until);
        a.delivery_date = Set(b.delivery_date);
        a.payment_term_id = Set(b.payment_term_id);
        a.subtotal = Set(k.subtotal);
        a.discount_percent = Set(scale(b.discount_percent.unwrap_or_default(), 4));
        a.general_discount_amount = Set(scale(b.general_discount_amount.unwrap_or_default(), 2));
        a.discount_amount = Set(k.discount_amount);
        a.freight_amount = Set(scale(b.freight_amount.unwrap_or_default(), 2));
        a.other_amount = Set(scale(b.other_amount.unwrap_or_default(), 2));
        a.total = Set(k.total);
        a.total_cost = Set(scale(k.total_cost, 2));
        a.paid_amount = Set(scale(k.paid_amount, 2));
        a.change_amount = Set(scale(k.change_amount, 2));
        a.shipping_address = Set(b.shipping_address.clone());
        a.notes = Set(b.notes.clone());
        a.internal_notes = Set(b.internal_notes.clone());
        a.approved_discount_by = Set(k.approved_discount_by);
        a.completed_at = Set(k.completed_at);
        a.cancelled_at = Set(None);
        a.cancel_reason = Set(None);
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut SaleBody, existing: Option<&sales_order::Model>) -> Result<()> {
        let actor = tx.actor;
        let view_all = actor.access.can(VIEW_ALL);
        // The number is taken last, right before the stock and the money: its sequence stays
        // locked until the commit, so the other sales of the company wait for this one
        let numbering = existing.is_none() && b.kept.number.is_none();
        if let Some(e) = existing {
            crud::require_editable(&e.status, &EDITABLE)?;
            b.status = Some(e.status.clone());
            if !view_all || b.seller_id.is_none() {
                b.seller_id = e.seller_id;
            }
        } else if numbering {
            if b.status.as_deref() != Some("quote") {
                b.status = Some("draft".into());
            }
            // Only who sees every sale sells in another's name
            if b.seller_id.is_none() || !view_all {
                b.seller_id = Some(actor.user);
            }
            b.kept = SaleKept::default();
        }
        let kept = &mut b.kept;
        kept.completed_at = None;
        kept.paid_amount = Decimal::ZERO;
        kept.change_amount = Decimal::ZERO;
        kept.total_cost = Decimal::ZERO;
        for item in &mut b.items {
            item.unit_cost = Decimal::ZERO;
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
        let row = tx.txn.query_one_raw(stmt("select store_id, allow_sale from warehouse where tenant_id = $1 and id = $2",
            vec![tx.tenant().into(), b.warehouse_id.into()])).await?.ok_or(Error::NotFound)?;
        if row.try_get_by_index::<Uuid>(0)? != store {
            return Err(Error::invalid("warehouseId", "O depósito deve ser da loja da venda."));
        }
        if !row.try_get_by_index::<bool>(1)? {
            return Err(Error::invalid("warehouseId", "O depósito não permite venda."));
        }
        if let Some(customer) = b.customer_id {
            let row = tx.txn.query_one_raw(stmt("select name, document, is_customer, active from partner where tenant_id = $1 and id = $2",
                vec![tx.tenant().into(), customer.into()])).await?;
            let Some(row) = row.filter(|r| r.try_get_by_index::<bool>(2).unwrap_or(false) && r.try_get_by_index::<bool>(3).unwrap_or(false)) else {
                return Err(Error::invalid("customerId", "O parceiro não é um cliente ativo."));
            };
            if blank(&b.customer_name) {
                b.customer_name = Some(row.try_get_by_index(0)?);
            }
            if b.customer_document.is_none() {
                b.customer_document = row.try_get_by_index(1)?;
            }
        }
        finance::require::<PaymentTerms>(tx, b.payment_term_id, "paymentTermId", "Condição de pagamento não encontrada.").await?;
        let issue = *b.issue_date.get_or_insert_with(clock::today);
        if b.status.as_deref() == Some("quote") && b.valid_until.is_none() {
            b.valid_until = Some(issue + chrono::Duration::days(QUOTE_VALIDITY_DAYS));
        }
        compute(tx, b).await?;
        approve_discount(actor, b)?;
        // A confirmed sale moves its reservation to the new items
        if let Some(e) = existing.filter(|e| e.status == "confirmed") {
            stock::release(tx, e.warehouse_id, &stored_lines(tx, e.id).await?).await?;
            stock::reserve(tx, e.warehouse_id, &lines(&b.items)).await?;
        } else if existing.is_none() && !numbering && b.status.as_deref() == Some("confirmed") {
            // A restored confirmed sale takes its reservation back
            stock::reserve(tx, b.warehouse_id.unwrap_or_default(), &lines(&b.items)).await?;
        }
        if numbering {
            let (number, code) = crud::next_number(tx, "sales_order").await?;
            b.kept.number = Some(number);
            b.kept.code = Some(code);
        }
        // POST with "complete": true (POS, mobile)
        if existing.is_none() && b.complete == Some(true) && b.status.as_deref() != Some("completed") {
            actor.require("sales.complete")?;
            let sale = Sale::of_body(b);
            let done = complete(tx, &sale, false).await?;
            done.apply(b);
        }
        Ok(())
    }

    async fn before_delete(tx: &mut Tx<'_>, m: &sales_order::Model) -> Result<()> {
        crud::require_editable(&m.status, &EDITABLE)?;
        if m.status == "confirmed" {
            stock::release(tx, m.warehouse_id, &stored_lines(tx, m.id).await?).await?;
        }
        Ok(())
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [SaleView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<Items>(txn, tenant, &ids).await?;
        let mut payments = crud::children_of::<Payments>(txn, tenant, &ids).await?;
        for v in views {
            v.items = items.remove(&v.id).unwrap_or_default();
            v.items.sort_by_key(|i| (i.line, i.id));
            v.payments = payments.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &SaleBody) -> Result<()> {
        crud::sync_children::<Items>(tx, parent, &b.items).await?;
        crud::sync_children::<Payments>(tx, parent, &b.payments).await
    }
}

// ---- The totals ----

#[derive(Debug, FromQueryResult)]
struct Sold {
    sku: String,
    name: String,
    active: bool,
    allow_fraction: bool,
    unit_code: Option<String>,
    sale_price: Decimal,
    promo_price: Option<Decimal>,
    promo_starts_at: Option<Instant>,
    promo_ends_at: Option<Instant>,
}

impl Sold {
    /// The promotional price while it runs, else the sale price
    fn current_price(&self) -> Decimal {
        let now = clock::now();
        match self.promo_price {
            Some(p) if self.promo_starts_at.is_none_or(|s| s <= now) && self.promo_ends_at.is_none_or(|e| e > now) => p,
            _ => self.sale_price,
        }
    }
}

/// The totals of a sale (04 §11.1), always by the API: item total = round2(quantity × unit
/// price) − discount (the percent gives the discount); the general discount (percent of the
/// items' total, or an amount) is apportioned between the items by their totals, the last
/// taking the cents; total = subtotal − discounts + freight + other. Fills the snapshot of
/// each product (description, unit, current price).
pub async fn compute(tx: &Tx<'_>, b: &mut SaleBody) -> Result<()> {
    let (mut subtotal, mut items_discount, mut items_total) = (Decimal::ZERO, Decimal::ZERO, Decimal::ZERO);
    for i in 0..b.items.len() {
        let field = format!("items[{i}]");
        let row = &mut b.items[i];
        let Some(id) = row.product_id else { return Err(Error::invalid(&format!("{field}.productId"), "Produto não encontrado.")) };
        let product = Sold::find_by_statement(stmt("select p.sku, p.name, p.active, p.allow_fraction, u.code as unit_code, p.sale_price, \
            p.promo_price, p.promo_starts_at, p.promo_ends_at from product p left join unit u on u.tenant_id = p.tenant_id \
            and u.id = p.unit_id where p.tenant_id = $1 and p.id = $2", vec![tx.tenant().into(), id.into()])).one(&tx.txn).await?;
        let Some(p) = product else { return Err(Error::invalid(&format!("{field}.productId"), "Produto não encontrado.")) };
        if !p.active {
            return Err(Error::invalid(&format!("{field}.productId"), format!("{} está inativo.", p.sku)));
        }
        let quantity = row.quantity.unwrap_or_default();
        if !p.allow_fraction && quantity != quantity.trunc() {
            return Err(Error::invalid(&format!("{field}.quantity"), format!("{} não é vendido fracionado.", p.sku)));
        }
        row.line = i as i16 + 1;
        row.description = Some(match &row.description {
            Some(d) if !d.trim().is_empty() => d.trim().to_string(),
            _ => p.name.clone(),
        });
        row.unit_code = p.unit_code.clone();
        let price = scale(row.unit_price.unwrap_or_else(|| p.current_price()), 2);
        row.unit_price = Some(price);
        let gross = scale(quantity * price, 2);
        let percent = row.discount_percent.unwrap_or_default();
        let discount = if percent > Decimal::ZERO {
            percent_of(gross, percent)
        } else {
            row.discount_percent = Some(Decimal::new(0, 4));
            scale(row.discount_amount.unwrap_or_default(), 2)
        };
        row.discount_amount = Some(discount);
        if discount > gross {
            return Err(Error::invalid(&format!("{field}.discountAmount"), "O desconto não pode ser maior que o valor do item."));
        }
        row.total = scale(gross - discount, 2);
        subtotal += gross;
        items_discount += discount;
        items_total += row.total;
    }
    let percent = b.discount_percent.unwrap_or_default();
    let general = if percent > Decimal::ZERO {
        percent_of(items_total, percent)
    } else {
        b.discount_percent = Some(Decimal::new(0, 4));
        scale(b.general_discount_amount.unwrap_or_default(), 2)
    };
    b.general_discount_amount = Some(general);
    if general > items_total {
        return Err(Error::invalid("generalDiscountAmount", "O desconto não pode ser maior que os itens."));
    }
    // The general discount by the totals of the items; the last one takes the cents
    let count = b.items.len();
    let mut given = Decimal::ZERO;
    for (i, row) in b.items.iter_mut().enumerate() {
        let share = if i == count - 1 {
            general - given
        } else if items_total.is_zero() {
            Decimal::ZERO
        } else {
            scale(general * row.total / items_total, 2)
        };
        given += share;
        row.apportioned = scale(share, 2);
    }
    let discount = items_discount + general;
    let total = subtotal - discount + b.freight_amount.unwrap_or_default() + b.other_amount.unwrap_or_default();
    b.kept.subtotal = scale(subtotal, 2);
    b.kept.discount_amount = scale(discount, 2);
    b.kept.total = scale(total, 2);
    Ok(())
}

/// A discount above the limit needs sales.discount_override (04 §11.1); who grants it is
/// recorded
fn approve_discount(actor: &Actor, b: &mut SaleBody) -> Result<()> {
    let subtotal = b.kept.subtotal;
    let percent = if subtotal.is_zero() {
        Decimal::ZERO
    } else {
        (b.kept.discount_amount * Decimal::ONE_HUNDRED / subtotal).round_dp_with_strategy(4, RoundingStrategy::MidpointNearestEven)
    };
    if percent <= MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL {
        b.kept.approved_discount_by = None;
        return Ok(());
    }
    if !actor.access.can("sales.discount_override") {
        return Err(Error::Forbidden("discount_requires_approval",
            format!("Desconto acima de {MAX_DISCOUNT_PERCENT_WITHOUT_APPROVAL}% exige aprovação.")));
    }
    b.kept.approved_discount_by = Some(actor.user);
    Ok(())
}

// ---- Completion ----

fn lines(items: &[ItemBody]) -> Vec<Line> {
    items.iter().map(|i| Line::new(i.product_id.unwrap_or_default(), i.quantity)).collect()
}

async fn stored_items(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<Vec<sales_order_item::Model>> {
    Ok(sales_order_item::Entity::find()
        .filter(sales_order_item::Column::TenantId.eq(tenant))
        .filter(sales_order_item::Column::SalesOrderId.eq(id))
        .order_by_asc(sales_order_item::Column::Line)
        .order_by_asc(sales_order_item::Column::Id)
        .all(db)
        .await?)
}

async fn stored_payments(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<Vec<sales_order_payment::Model>> {
    Ok(sales_order_payment::Entity::find()
        .filter(sales_order_payment::Column::TenantId.eq(tenant))
        .filter(sales_order_payment::Column::SalesOrderId.eq(id))
        .order_by_asc(sales_order_payment::Column::Id)
        .all(db)
        .await?)
}

async fn stored_lines(tx: &Tx<'_>, id: Uuid) -> Result<Vec<Line>> {
    Ok(stored_items(&tx.txn, tx.tenant(), id).await?.iter().map(|i| Line::new(i.product_id, Some(i.quantity))).collect())
}

/// What the completion needs of a sale, from a body or from the stored record
pub struct Sale {
    pub id: Uuid,
    pub code: String,
    pub status: String,
    pub customer: Option<Uuid>,
    pub store: Uuid,
    pub warehouse: Uuid,
    pub issue_date: NaiveDate,
    pub valid_until: Option<NaiveDate>,
    pub payment_term: Option<Uuid>,
    pub total: Decimal,
    pub lines: Vec<Line>,
    pub payments: Vec<Payment>,
}

impl Sale {
    fn of_body(b: &SaleBody) -> Sale {
        Sale {
            id: b.id.unwrap_or_default(), code: b.kept.code.clone().unwrap_or_default(), status: b.status.clone().unwrap_or_default(),
            customer: b.customer_id, store: b.store_id.unwrap_or_default(), warehouse: b.warehouse_id.unwrap_or_default(),
            issue_date: b.issue_date.unwrap_or_else(clock::today), valid_until: b.valid_until, payment_term: b.payment_term_id,
            total: b.kept.total, lines: lines(&b.items), payments: b.payments.iter().map(PaymentBody::payment).collect(),
        }
    }

    fn of(m: &sales_order::Model, items: &[sales_order_item::Model], payments: Vec<Payment>) -> Sale {
        Sale {
            id: m.id, code: m.code.clone(), status: m.status.clone(), customer: m.customer_id, store: m.store_id, warehouse: m.warehouse_id,
            issue_date: m.issue_date, valid_until: m.valid_until, payment_term: m.payment_term_id, total: m.total,
            lines: items.iter().map(|i| Line::new(i.product_id, Some(i.quantity))).collect(), payments,
        }
    }

    fn charge(&self) -> Charge {
        Charge {
            source_type: "sales_order", source_id: self.id, label: format!("Venda {}", self.code), customer: self.customer,
            store: self.store, issue_date: self.issue_date, payment_term: self.payment_term, total: self.total,
            category_code: ledger::SALES_CATEGORY,
        }
    }
}

/// What the completion gives the sale
pub struct Completed {
    pub change: Decimal,
    pub session: Option<Uuid>,
    pub unit_costs: Vec<Decimal>,
    pub total_cost: Decimal,
    pub paid: Decimal,
    pub at: Instant,
}

impl Completed {
    fn apply(self, b: &mut SaleBody) {
        b.status = Some("completed".into());
        b.kept.change_amount = self.change;
        b.kept.cash_session_id = self.session;
        b.kept.total_cost = self.total_cost;
        b.kept.paid_amount = self.paid;
        b.kept.completed_at = Some(self.at);
        for (item, cost) in b.items.iter_mut().zip(self.unit_costs) {
            item.unit_cost = cost;
        }
    }
}

fn quote_expired(sale: &Sale) -> Result<()> {
    match sale.valid_until {
        Some(valid) if sale.status == "quote" && valid < clock::today() => {
            Err(Error::Conflict("quote_expired", format!("O orçamento venceu em {}.", valid.format("%d/%m/%Y"))))
        }
        _ => Ok(()),
    }
}

/// Completes the sale with its payments (charges): the stock goes out at the average cost,
/// and each payment becomes a receivable of the sale
pub async fn complete(tx: &mut Tx<'_>, sale: &Sale, was_confirmed: bool) -> Result<Completed> {
    quote_expired(sale)?;
    let charge = sale.charge();
    let checked = charges::check_payments(tx, &charge, &sale.payments).await?;
    if was_confirmed {
        stock::release(tx, sale.warehouse, &sale.lines).await?;
    }
    let moved = stock::move_lines(tx, sale.warehouse, OUT, &Source::of("sale", "sales_order", sale.id), &sale.lines, false).await?;
    let mut unit_costs = Vec::with_capacity(moved.len());
    let mut total_cost = Decimal::ZERO;
    for (line, m) in sale.lines.iter().zip(moved) {
        let cost = match m {
            Some(m) => m.unit_cost,
            None => tx.txn.query_one_raw(stmt("select average_cost from product where tenant_id = $1 and id = $2",
                vec![tx.tenant().into(), line.product.into()])).await?
                .map(|r| r.try_get_by_index::<Decimal>(0)).transpose()?.unwrap_or_default(),
        };
        total_cost += line.quantity.unwrap_or_default() * cost;
        unit_costs.push(scale(cost, 4));
    }
    charges::collect(tx, &charge, &sale.payments, &checked).await?;
    Ok(Completed {
        change: checked.change, session: checked.session.map(|s| s.id), unit_costs, total_cost: scale(total_cost, 2),
        paid: scale(sale.total, 2), at: clock::now(),
    })
}

// ---- Actions ----

/// draft → quote
pub async fn quote(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<SaleView> {
    crud::act::<SalesOrders>(db, actor, "sales.update", id, async |_, sale| {
        if sale.status != "draft" {
            return Err(crud::invalid_status(&sale.status, "orçar"));
        }
        let mut active = sale.clone().into_active_model();
        active.status = Set("quote".into());
        if sale.valid_until.is_none() {
            active.valid_until = Set(Some(clock::today() + chrono::Duration::days(QUOTE_VALIDITY_DAYS)));
        }
        Ok(active)
    })
    .await
}

/// draft or quote → confirmed, reserving the stock
pub async fn confirm(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<SaleView> {
    crud::act::<SalesOrders>(db, actor, "sales.update", id, async |tx, sale| {
        if sale.status != "draft" && sale.status != "quote" {
            return Err(crud::invalid_status(&sale.status, "confirmar"));
        }
        let items = stored_items(&tx.txn, tx.tenant(), id).await?;
        let s = Sale::of(sale, &items, Vec::new());
        quote_expired(&s)?;
        stock::reserve(tx, sale.warehouse_id, &s.lines).await?;
        let mut active = sale.clone().into_active_model();
        active.status = Set("confirmed".into());
        active.confirmed_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

/// The body of a completion: the payments given replace the sale's (without a body, `given`
/// is false)
#[derive(Debug, Default, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = SalesOrderCompleteRequest)]
#[serde(rename_all = "camelCase")]
pub struct CompleteRequest {
    #[serde(skip_deserializing, default = "given")]
    pub given: bool,
    #[validate(custom(function = "at_most_20"), nested)]
    pub payments: Option<Vec<PaymentBody>>,
}

fn given() -> bool {
    true
}

/// Completes the sale; with a body its payments replace the sale's, without one the sale's are
/// used
pub async fn complete_sale(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: CompleteRequest) -> Result<SaleView> {
    crud::act::<SalesOrders>(db, actor, "sales.complete", id, async |tx, sale| {
        if !EDITABLE.contains(&sale.status.as_str()) {
            return Err(crud::invalid_status(&sale.status, "concluir"));
        }
        let replacing = match (request.given, request.payments) {
            (false, _) => None,
            (true, None) => return Err(Error::invalid("payments", rules::NULL)),
            (true, Some(rows)) => Some(rows.into_iter().map(|p| PaymentBody { id: Some(Uuid::now_v7()), ..p }).collect::<Vec<_>>()),
        };
        let tenant = tx.tenant().to_string();
        if let Some(rows) = &replacing {
            crud::sync_children::<Payments>(tx, id, rows).await?;
        }
        let payments = stored_payments(&tx.txn, &tenant, id).await?.iter().map(|p| Payment {
            method: Some(p.payment_method_id), amount: p.amount, installments: p.installments, received: p.received_amount,
            first_due_date: p.first_due_date,
        }).collect();
        let items = stored_items(&tx.txn, &tenant, id).await?;
        let done = complete(tx, &Sale::of(sale, &items, payments), sale.status == "confirmed").await?;
        for (item, cost) in items.into_iter().zip(&done.unit_costs) {
            let mut active = item.into_active_model();
            active.unit_cost = Set(*cost);
            crud::stamp(&mut active, false, tx.actor);
            active.update(&tx.txn).await?;
        }
        let mut active = sale.clone().into_active_model();
        active.change_amount = Set(done.change);
        active.cash_session_id = Set(done.session);
        active.total_cost = Set(done.total_cost);
        active.paid_amount = Set(done.paid);
        active.status = Set("completed".into());
        active.completed_at = Set(Some(done.at));
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = SalesOrderCancelRequest)]
pub struct CancelRequest {
    pub reason: Option<String>,
}

/// The reason of a cancel: not blank, at most 1000
pub fn reason(request: &CancelRequest) -> Result<String> {
    let text = request.reason.as_deref().unwrap_or_default();
    if text.trim().is_empty() {
        return Err(Error::invalid("reason", rules::BLANK));
    }
    if text.chars().count() > 1000 {
        return Err(Error::invalid("reason", "tamanho deve ser entre 0 e 1000"));
    }
    Ok(text.trim().to_string())
}

/// → cancelled, undoing the reservation or the completion
pub async fn cancel(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: CancelRequest) -> Result<SaleView> {
    let reason = reason(&request)?;
    crud::act::<SalesOrders>(db, actor, "sales.cancel", id, async |tx, sale| {
        match sale.status.as_str() {
            "draft" | "quote" | "expired" => {}
            "confirmed" => stock::release(tx, sale.warehouse_id, &stored_lines(tx, id).await?).await?,
            "completed" => cancel_completed(tx, sale).await?,
            status => return Err(crud::invalid_status(status, "cancelar")),
        }
        let mut active = sale.clone().into_active_model();
        active.status = Set("cancelled".into());
        active.cancelled_at = Set(Some(clock::now()));
        active.cancel_reason = Set(Some(reason));
        Ok(active)
    })
    .await
}

/// A completed sale is cancelled within the window: the goods come back at the cost they left
/// with, the money paid at once is reversed and the titles are cancelled. A receivable already
/// (partly) paid stops it: reverse its settlements first.
async fn cancel_completed(tx: &mut Tx<'_>, sale: &sales_order::Model) -> Result<()> {
    if sale.completed_at.is_some_and(|c| c + chrono::Duration::days(CANCEL_WINDOW_DAYS) < clock::now()) {
        return Err(Error::Conflict("cancel_window", format!("A venda só pode ser cancelada até {CANCEL_WINDOW_DAYS} dias depois de concluída.")));
    }
    charges::undo(tx, "sales_order", sale.id, &format!("Cancelamento da venda {}", sale.code)).await?;
    let back: Vec<Line> = stored_items(&tx.txn, tx.tenant(), sale.id).await?.iter()
        .map(|i| Line { unit_cost: Some(i.unit_cost), ..Line::new(i.product_id, Some(i.quantity)) })
        .collect();
    stock::move_lines(tx, sale.warehouse_id, IN, &Source::of("sale_return", "sales_order", sale.id), &back, false).await?;
    Ok(())
}

/// A new draft with the items at the current prices
pub async fn duplicate(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<(Uuid, SaleView)> {
    actor.require("sales.create")?;
    let mut tx = Tx::begin(db, actor).await?;
    let original = crud::find_visible::<SalesOrders>(&tx.txn, actor, id, false).await?.ok_or(Error::NotFound)?;
    let items = stored_items(&tx.txn, &actor.tenant, id).await?;
    let percent = |p: Decimal| p > Decimal::ZERO;
    let mut body = SaleBody {
        channel: Some(original.channel.clone()), status: None, customer_id: original.customer_id,
        customer_name: original.customer_name.clone(), customer_document: original.customer_document.clone(),
        store_id: Some(original.store_id), warehouse_id: Some(original.warehouse_id), seller_id: None, issue_date: None,
        valid_until: None, delivery_date: None, payment_term_id: original.payment_term_id,
        discount_percent: Some(original.discount_percent),
        general_discount_amount: (!percent(original.discount_percent)).then_some(original.general_discount_amount),
        freight_amount: Some(original.freight_amount), other_amount: Some(original.other_amount),
        shipping_address: original.shipping_address.clone(), notes: original.notes.clone(), internal_notes: original.internal_notes.clone(),
        items: items.iter().map(|i| ItemBody {
            id: Some(Uuid::now_v7()), product_id: Some(i.product_id), description: None, quantity: Some(i.quantity), unit_price: None,
            discount_percent: Some(i.discount_percent), discount_amount: (!percent(i.discount_percent)).then_some(i.discount_amount),
            commission_percent: Some(i.commission_percent), notes: i.notes.clone(), line: 0, unit_code: None,
            apportioned: Decimal::ZERO, total: Decimal::ZERO, unit_cost: Decimal::ZERO,
        }).collect(),
        payments: Vec::new(), complete: None, id: None, kept: SaleKept::default(),
    };
    let new = Uuid::now_v7();
    SalesOrders::identify(&mut body, new);
    SalesOrders::validate(&mut tx, &mut body, None).await?;
    let model = crud::insert::<SalesOrders>(&mut tx, new, &body).await?;
    let view = crud::answer::<SalesOrders>(&tx, &model).await?;
    tx.commit().await?;
    Ok((new, view))
}

/// The cart of the POS: the totals of the sale, nothing saved
pub async fn calculate(db: &DatabaseConnection, actor: &Actor, mut body: SaleBody) -> Result<serde_json::Value> {
    actor.require("sales.create")?;
    SalesOrders::normalize(&mut body);
    let tx = Tx::begin(db, actor).await?;
    compute(&tx, &mut body).await?;
    drop(tx);
    let b = &body;
    let k = &b.kept;
    let mut view = SaleView {
        id: Uuid::nil(), number: 0, code: String::new(), channel: b.channel.clone().unwrap_or_default(),
        status: b.status.clone().unwrap_or_else(|| "draft".into()), customer_id: b.customer_id, customer_name: b.customer_name.clone(),
        customer_document: b.customer_document.clone(), store_id: b.store_id.unwrap_or_default(),
        warehouse_id: b.warehouse_id.unwrap_or_default(), seller_id: b.seller_id, cash_session_id: None, service_order_id: None,
        issue_date: b.issue_date.unwrap_or_else(clock::today), valid_until: b.valid_until, delivery_date: b.delivery_date,
        payment_term_id: b.payment_term_id, subtotal: scaled(k.subtotal, 2), discount_percent: scaled(b.discount_percent.unwrap_or_default(), 4),
        general_discount_amount: scaled(b.general_discount_amount.unwrap_or_default(), 2), discount_amount: scaled(k.discount_amount, 2),
        freight_amount: scaled(b.freight_amount.unwrap_or_default(), 2), other_amount: scaled(b.other_amount.unwrap_or_default(), 2),
        total: scaled(k.total, 2), total_cost: Some(scaled(Decimal::ZERO, 2)), paid_amount: scaled(Decimal::ZERO, 2),
        change_amount: scaled(Decimal::ZERO, 2), shipping_address: b.shipping_address.clone(), notes: b.notes.clone(),
        internal_notes: b.internal_notes.clone(), approved_discount_by: None, confirmed_at: None, completed_at: None, cancelled_at: None,
        cancel_reason: None,
        items: b.items.iter().map(|i| ItemView {
            id: Uuid::nil(), line: i.line, product_id: i.product_id.unwrap_or_default(), description: i.description.clone().unwrap_or_default(),
            unit_code: i.unit_code.clone(), quantity: scaled(i.quantity.unwrap_or_default(), 4), unit_price: scaled(i.unit_price.unwrap_or_default(), 2),
            discount_percent: scaled(i.discount_percent.unwrap_or_default(), 4), discount_amount: scaled(i.discount_amount.unwrap_or_default(), 2),
            apportioned_discount: scaled(i.apportioned, 2), total: scaled(i.total, 2), unit_cost: Some(scaled(Decimal::ZERO, 4)),
            commission_percent: scaled(i.commission_percent.unwrap_or_default(), 4), notes: i.notes.clone(),
        }).collect(),
        payments: b.payments.iter().map(|p| PaymentView {
            id: Uuid::nil(), payment_method_id: p.payment_method_id.unwrap_or_default(), amount: scaled(p.amount.unwrap_or_default(), 2),
            installments: p.installments.unwrap_or(1), received_amount: p.received_amount.map(|d| scaled(d, 2)),
            authorization_code: p.authorization_code.clone(), card_brand: p.card_brand.clone(), pix_txid: p.pix_txid.clone(),
            first_due_date: p.first_due_date, notes: p.notes.clone(),
        }).collect(),
    };
    SalesOrders::show(&mut view, actor);
    let mut json = serde_json::to_value(&view).map_err(|e| Error::Internal(e.to_string()))?;
    // Nothing was saved: no ids nor number
    for name in ["id", "number", "code"] {
        json[name] = serde_json::Value::Null;
    }
    for list in ["items", "payments"] {
        for row in json[list].as_array_mut().into_iter().flatten() {
            row["id"] = serde_json::Value::Null;
        }
    }
    Ok(json)
}

// ---- The printed sale ----

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PrintParty)]
pub struct Party {
    pub name: String,
    pub document: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub address: Option<String>,
}

fn address(street: Option<String>, number: Option<String>, district: Option<String>, city: Option<String>, state: Option<String>) -> Option<String> {
    let mut parts = Vec::new();
    if let Some(s) = street {
        parts.push(match number {
            Some(n) => format!("{s}, {n}"),
            None => s,
        });
    }
    parts.extend(district);
    if let Some(c) = city {
        parts.push(match state {
            Some(st) => format!("{c}/{st}"),
            None => c,
        });
    }
    (!parts.is_empty()).then(|| parts.join(" — "))
}

pub async fn company_party(db: &impl ConnectionTrait, company: &str) -> Result<Option<Party>> {
    let row = db.query_one_raw(stmt("select id, legal_name, email, phone, street, number, district, city, state from company where id = $1",
        vec![company.into()])).await?;
    let Some(r) = row else { return Ok(None) };
    Ok(Some(Party {
        name: r.try_get_by_index(1)?, document: Some(r.try_get_by_index(0)?), email: r.try_get_by_index(2)?, phone: r.try_get_by_index(3)?,
        address: address(r.try_get_by_index(4)?, r.try_get_by_index(5)?, r.try_get_by_index(6)?, r.try_get_by_index(7)?, r.try_get_by_index(8)?),
    }))
}

pub async fn store_party(db: &impl ConnectionTrait, tenant: &str, store: Uuid) -> Result<Option<Party>> {
    let row = db.query_one_raw(stmt("select name, cnpj from store where tenant_id = $1 and id = $2", vec![tenant.into(), store.into()])).await?;
    let Some(r) = row else { return Ok(None) };
    Ok(Some(Party { name: r.try_get_by_index(0)?, document: r.try_get_by_index(1)?, email: None, phone: None, address: None }))
}

/// The customer of the document ("Consumidor final" without one), with the partner's e-mail
/// and phone
pub async fn customer_party(db: &impl ConnectionTrait, tenant: &str, partner: Option<Uuid>, name: Option<String>, document: Option<String>)
    -> Result<Party> {
    let (mut email, mut phone) = (None, None);
    if let Some(p) = partner
        && let Some(r) = db.query_one_raw(stmt("select email, phone from partner where tenant_id = $1 and id = $2",
            vec![tenant.into(), p.into()])).await? {
            email = r.try_get_by_index(0)?;
            phone = r.try_get_by_index(1)?;
        }
    Ok(Party {
        name: name.filter(|n| !n.is_empty()).unwrap_or_else(|| "Consumidor final".into()),
        document: document.filter(|d| !d.is_empty()), email, phone, address: None,
    })
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesOrderPrintPayment)]
#[serde(rename_all = "camelCase")]
pub struct PrintedPayment {
    pub method: Option<String>,
    pub amount: String,
    pub installments: i16,
    pub received_amount: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = SalesOrderPrint)]
#[serde(rename_all = "camelCase")]
pub struct Printed {
    pub company: Option<Party>,
    pub store: Option<Party>,
    pub customer: Party,
    pub order: SaleView,
    pub payments: Vec<PrintedPayment>,
    pub total_in_words: String,
}

/// The data of the printed sale: company, store, customer, the sale, payments and the total
/// in words, ready for the layout
pub async fn print(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Printed> {
    actor.require("sales.read")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let sale = crud::find_visible::<SalesOrders>(&txn, actor, id, false).await?.ok_or(Error::NotFound)?;
    let company = company_party(&txn, &actor.tenant).await?;
    let store = store_party(&txn, &actor.tenant, sale.store_id).await?;
    let customer = customer_party(&txn, &actor.tenant, sale.customer_id, sale.customer_name.clone(), sale.customer_document.clone()).await?;
    let mut payments = Vec::new();
    for p in stored_payments(&txn, &actor.tenant, id).await? {
        let method = txn.query_one_raw(stmt("select name from payment_method where tenant_id = $1 and id = $2",
            vec![actor.tenant.clone().into(), p.payment_method_id.into()])).await?.map(|r| r.try_get_by_index::<String>(0)).transpose()?;
        payments.push(PrintedPayment { method, amount: scaled(p.amount, 2), installments: p.installments,
            received_amount: p.received_amount.map(|d| scaled(d, 2)) });
    }
    let mut views = crud::present::<SalesOrders>(&txn, &actor.tenant, std::slice::from_ref(&sale)).await?;
    let mut order = views.pop().ok_or(Error::NotFound)?;
    SalesOrders::show(&mut order, actor);
    Ok(Printed { company, store, customer, order, payments, total_in_words: in_words(sale.total) })
}

const UNITS: [&str; 20] = ["zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez", "onze", "doze", "treze",
    "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove"];
const TENS: [&str; 10] = ["", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa"];
const HUNDREDS: [&str; 10] = ["", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos", "oitocentos",
    "novecentos"];
const SCALES: [(&str, &str); 4] = [("", ""), ("mil", "mil"), ("milhão", "milhões"), ("bilhão", "bilhões")];

/// "cento e oitenta reais e trinta e cinco centavos"
pub fn in_words(amount: Decimal) -> String {
    let value = scale(amount, 2);
    let reais = value.trunc();
    let centavos: i64 = ((value - reais) * Decimal::ONE_HUNDRED).trunc().try_into().unwrap_or(0);
    let reais: i64 = reais.try_into().unwrap_or(0);
    let mut words = String::new();
    if reais > 0 || centavos == 0 {
        words.push_str(&integer(reais));
        // "um milhão de reais", but "um milhão e cem reais"
        words.push_str(if reais == 1 {
            " real"
        } else if reais >= 1_000_000 && reais % 1_000_000 == 0 {
            " de reais"
        } else {
            " reais"
        });
    }
    if centavos > 0 {
        if !words.is_empty() {
            words.push_str(" e ");
        }
        words.push_str(&integer(centavos));
        words.push_str(if centavos == 1 { " centavo" } else { " centavos" });
    }
    words
}

pub fn integer(mut value: i64) -> String {
    if value == 0 {
        return UNITS[0].into();
    }
    let mut groups: Vec<Option<String>> = Vec::new();
    let mut numbers = Vec::new();
    let mut scale_index = 0;
    while value > 0 {
        let group = value % 1000;
        numbers.insert(0, group);
        let text = match group {
            0 => None,
            1 if scale_index == 1 => Some("mil".to_string()),
            _ => {
                let name = match scale_index {
                    0 => String::new(),
                    s if group == 1 => format!(" {}", SCALES[s].0),
                    s => format!(" {}", SCALES[s].1),
                };
                Some(format!("{}{name}", hundreds_of(group)))
            }
        };
        groups.insert(0, text);
        value /= 1000;
        scale_index += 1;
    }
    let mut words = String::new();
    for (i, group) in groups.iter().enumerate() {
        let Some(group) = group else { continue };
        if !words.is_empty() {
            // "e" before the last group when it is below 100 or a round hundred
            let last = groups[i + 1..].iter().all(Option::is_none);
            let number = numbers[i];
            words.push_str(if last && (number < 100 || number % 100 == 0) { " e " } else { ", " });
        }
        words.push_str(group);
    }
    words
}

fn hundreds_of(value: i64) -> String {
    if value == 100 {
        return "cem".into();
    }
    let mut parts: Vec<String> = Vec::new();
    if value >= 100 {
        parts.push(HUNDREDS[(value / 100) as usize].into());
    }
    let rest = value % 100;
    if rest >= 20 && rest % 10 == 0 {
        parts.push(TENS[(rest / 10) as usize].into());
    } else if rest >= 20 {
        parts.push(format!("{} e {}", TENS[(rest / 10) as usize], UNITS[(rest % 10) as usize]));
    } else if rest > 0 {
        parts.push(UNITS[rest as usize].into());
    }
    parts.join(" e ")
}

/// The advisory lock of the expiry, as the Go API
pub const EXPIRY_LOCK: i64 = 1_101;

/// Makes the quotes past their validity expired (04 §11.3), as the day ends in São Paulo,
/// company by company (the row level security shows one at a time); a job of the system,
/// without revisions. None when another replica runs it
pub async fn expire_quotes(db: &DatabaseConnection) -> Result<Option<u64>> {
    let txn = db.begin().await?;
    if !crate::mail::try_lock(&txn, EXPIRY_LOCK).await? {
        return Ok(None);
    }
    let companies = txn.query_all_raw(stmt("select id from company order by id", vec![])).await?;
    let mut expired = 0;
    for company in companies {
        let id: String = company.try_get_by_index(0)?;
        tenant::enter(&txn, &id).await?;
        expired += txn.execute_raw(stmt("update sales_order set status = 'expired', updated_at = now() where tenant_id = $1 \
            and status = 'quote' and valid_until < (now() at time zone 'America/Sao_Paulo')::date", vec![id.into()])).await?.rows_affected();
    }
    txn.commit().await?;
    Ok(Some(expired))
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::str::FromStr;

    #[test]
    fn words() {
        let w = |s: &str| in_words(Decimal::from_str(s).unwrap());
        assert_eq!(w("180.35"), "cento e oitenta reais e trinta e cinco centavos");
        assert_eq!(w("1"), "um real");
        assert_eq!(w("0.01"), "um centavo");
        assert_eq!(w("0"), "zero reais");
        assert_eq!(w("1000000"), "um milhão de reais");
        assert_eq!(w("1000100"), "um milhão e cem reais");
        assert_eq!(w("2345.6"), "dois mil, trezentos e quarenta e cinco reais e sessenta centavos");
        assert_eq!(w("1100"), "mil e cem reais");
    }
}
