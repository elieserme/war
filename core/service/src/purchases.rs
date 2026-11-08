//! The purchases (04 §7, §11.1, §11.5): orders to suppliers and receipts of goods. The totals
//! are always computed by the API: item total = round2(quantity × unitCost) − discount;
//! document total = subtotal − discounts + freight + other costs. Confirming a receipt moves
//! the stock in at the cost of each item with its share of freight and other costs, updates
//! the product costs (and the sale price when asked), the received quantities of the order,
//! and makes the payable.

use chrono::NaiveDate;
use entity::{purchase_order, purchase_order_item, purchase_receipt, purchase_receipt_item};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::{ActiveModelTrait, ColumnTrait, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait, IntoActiveModel,
    QueryFilter, QueryOrder, QuerySelect};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Child, Resource, Tx};
use crate::documents;
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::finance::{self, FinancialCategories};
use crate::json::scaled;
use crate::ledger::{self, Due, NewTitle};
use crate::partners::Partners;
use crate::payments::PaymentTerms;
use crate::products::Products;
use crate::registers::Stores;
use crate::rules;
use crate::stock::{self, IN, Line, OUT, Source, scale, stmt};
use crate::stock_documents::Kept;

const APPROVE: &str = "purchase_orders.approve";
const CONFIRM: &str = "purchase_receipts.confirm";

fn check_money(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::at_least_zero(v)?;
    rules::digits(v, 13, 2)
}
fn check_quantity(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::above_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_cost(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::at_least_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_invoice_key(v: &str) -> std::result::Result<(), ValidationError> {
    if v.len() == 44 && v.bytes().all(|b| b.is_ascii_digit()) {
        return Ok(());
    }
    Err(rules::error("pattern", "A chave de acesso tem 44 dígitos."))
}
fn not_empty_500<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    if list.is_empty() {
        return Err(rules::error("not_empty", rules::EMPTY));
    }
    rules::at_most(list, 500)
}

fn money(v: Option<Decimal>) -> Decimal {
    scale(v.unwrap_or_default(), 2)
}

/// The totals of a document, computed by the API
#[derive(Debug, Default, Clone)]
pub struct Sums {
    pub subtotal: Decimal,
    pub discount: Decimal,
    pub total: Decimal,
}

fn gross(quantity: Decimal, unit_cost: Decimal) -> Decimal {
    scale(quantity * unit_cost, 2)
}

/// The item totals (quantity, unit cost, discount → total) and the sums of the document
fn totals(items: &[(Decimal, Decimal, Decimal)], freight: Decimal, other: Decimal) -> Result<(Vec<Decimal>, Sums)> {
    let (mut subtotal, mut discount) = (Decimal::ZERO, Decimal::ZERO);
    let mut each = Vec::with_capacity(items.len());
    for (i, (quantity, cost, item_discount)) in items.iter().enumerate() {
        let g = gross(*quantity, *cost);
        if *item_discount > g {
            return Err(Error::invalid(&format!("items[{i}].discountAmount"), "O desconto não pode ser maior que o valor do item."));
        }
        each.push(scale(g - item_discount, 2));
        subtotal += g;
        discount += item_discount;
    }
    let total = subtotal - discount + freight + other;
    Ok((each, Sums { subtotal: scale(subtotal, 2), discount: scale(discount, 2), total: scale(total, 2) }))
}

/// Splits the amount between the items in proportion to their totals (by quantity when every
/// total is zero); the last item gets the cents left by the rounding
pub fn apportion(amount: Decimal, totals: &[Decimal], quantities: &[Decimal]) -> Vec<Decimal> {
    let weights = if totals.iter().sum::<Decimal>() > Decimal::ZERO { totals } else { quantities };
    let base: Decimal = weights.iter().sum();
    let mut given = Decimal::ZERO;
    let mut shares = Vec::with_capacity(weights.len());
    for (i, weight) in weights.iter().enumerate() {
        let share = if i == weights.len() - 1 {
            amount - given
        } else if base.is_zero() {
            Decimal::new(0, 2)
        } else {
            scale(amount * weight / base, 2)
        };
        given += share;
        shares.push(share);
    }
    shares
}

/// The cost of each unit received: (item total + its share of freight and other costs) / quantity
fn entry_cost(total: Decimal, apportioned: Decimal, quantity: Decimal) -> Decimal {
    scale((total + apportioned) / quantity, 4)
}

async fn require_supplier(tx: &Tx<'_>, id: Option<Uuid>) -> Result<()> {
    let found = match id {
        Some(id) => crud::find::<Partners>(&tx.txn, tx.tenant(), id, false).await?,
        None => None,
    };
    let Some(partner) = found else { return Err(Error::invalid("supplierId", "Fornecedor não encontrado.")) };
    if !partner.is_supplier || !partner.active {
        return Err(Error::invalid("supplierId", "O parceiro não é um fornecedor ativo."));
    }
    Ok(())
}

/// The name of the product of the item; 422 when there is none
async fn product_name(tx: &Tx<'_>, id: Option<Uuid>, index: usize) -> Result<String> {
    let field = format!("items[{index}].productId");
    let Some(id) = id else { return Err(Error::invalid(&field, "Produto não encontrado.")) };
    let row = tx.txn.query_one_raw(stmt("select name from product where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), id.into()])).await?;
    match row {
        Some(r) => Ok(r.try_get_by_index(0)?),
        None => Err(Error::invalid(&field, "Produto não encontrado.")),
    }
}

fn blank(v: &Option<String>) -> bool {
    v.as_deref().is_none_or(|s| s.trim().is_empty())
}

// ---- Orders ----

pub struct Orders;
pub struct OrderItems;

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = PurchaseOrderItemBody)]
#[serde(rename_all = "camelCase")]
pub struct OrderItemBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
    /// Snapshot of the product name when blank
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    #[validate(length(max = 60, message = "tamanho deve ser entre 0 e 60"))]
    pub supplier_sku: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_quantity"))]
    pub quantity: Option<Decimal>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_cost"))]
    pub unit_cost: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub discount_amount: Option<Decimal>,
    /// 1, 2, ...: the position in the order
    #[serde(skip)]
    pub line: i16,
    #[serde(skip)]
    pub total: Decimal,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PurchaseOrderItem)]
#[serde(rename_all = "camelCase")]
pub struct OrderItemView {
    pub id: Uuid,
    pub line: i16,
    pub product_id: Uuid,
    pub description: String,
    pub supplier_sku: Option<String>,
    pub quantity: String,
    /// Accumulated by the confirmed receipts
    pub received_quantity: String,
    pub unit_cost: String,
    pub discount_amount: String,
    /// round2(quantity × unitCost) − discountAmount
    pub total: String,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = PurchaseOrderBody)]
#[serde(rename_all = "camelCase")]
pub struct OrderBody {
    #[validate(required(message = "não deve ser nulo"))]
    pub supplier_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub store_id: Option<Uuid>,
    /// Where the goods go; the default warehouse of the store when not given
    pub warehouse_id: Option<Uuid>,
    pub issue_date: Option<NaiveDate>,
    pub expected_date: Option<NaiveDate>,
    pub payment_term_id: Option<Uuid>,
    #[validate(custom(function = "check_money"))]
    pub freight_amount: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub other_costs: Option<Decimal>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub internal_notes: Option<String>,
    #[validate(custom(function = "not_empty_500"), nested)]
    #[serde(default)]
    pub items: Vec<OrderItemBody>,
    /// Number, code, status, sentAt and cancelledAt
    #[serde(skip)]
    pub kept: Kept,
    #[serde(skip)]
    pub cancel_reason: Option<String>,
    #[serde(skip)]
    pub sums: Sums,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PurchaseOrder)]
#[serde(rename_all = "camelCase")]
pub struct OrderView {
    pub id: Uuid,
    pub number: i64,
    /// PC-000001
    pub code: String,
    pub supplier_id: Uuid,
    pub store_id: Uuid,
    pub warehouse_id: Uuid,
    /// draft, sent, partially_received, received or cancelled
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
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub sent_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub cancelled_at: Option<Instant>,
    pub cancel_reason: Option<String>,
    pub items: Vec<OrderItemView>,
}

impl Child for OrderItems {
    type Entity = purchase_order_item::Entity;
    type Model = purchase_order_item::Model;
    type Active = purchase_order_item::ActiveModel;
    type Body = OrderItemBody;
    type View = OrderItemView;
    const PARENT: &'static str = "purchase_order_id";

    fn id(b: &OrderItemBody) -> Option<Uuid> {
        b.id
    }
    /// An order is written only as a draft: nothing received yet
    fn fill(b: &OrderItemBody, a: &mut purchase_order_item::ActiveModel) {
        a.line = Set(b.line);
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.description = Set(b.description.clone().unwrap_or_default());
        a.supplier_sku = Set(b.supplier_sku.clone());
        a.quantity = Set(scale(b.quantity.unwrap_or_default(), 4));
        a.received_quantity = Set(Decimal::new(0, 4));
        a.unit_cost = Set(scale(b.unit_cost.unwrap_or_default(), 4));
        a.discount_amount = Set(money(b.discount_amount));
        a.total = Set(scale(b.total, 2));
    }
    fn view(m: &purchase_order_item::Model) -> OrderItemView {
        OrderItemView {
            id: m.id, line: m.line, product_id: m.product_id, description: m.description.clone(), supplier_sku: m.supplier_sku.clone(),
            quantity: scaled(m.quantity, 4), received_quantity: scaled(m.received_quantity, 4), unit_cost: scaled(m.unit_cost, 4),
            discount_amount: scaled(m.discount_amount, 2), total: scaled(m.total, 2),
        }
    }
}

impl Resource for Orders {
    type Entity = purchase_order::Entity;
    type Model = purchase_order::Model;
    type Active = purchase_order::ActiveModel;
    type Body = OrderBody;
    type View = OrderView;

    const ENTITY: &'static str = "PurchaseOrder";
    const PERMISSION: &'static str = "purchase_orders";
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("supplierId", "supplier_id", Kind::Uuid, false),
        col("storeId", "store_id", Kind::Uuid, false),
        col("warehouseId", "warehouse_id", Kind::Uuid, false),
        col("status", "status", Kind::Text, false),
        col("issueDate", "issue_date", Kind::Date, false),
        col("expectedDate", "expected_date", Kind::Date, true),
        col("paymentTermId", "payment_term_id", Kind::Uuid, true),
        col("subtotal", "subtotal", Kind::Decimal, false),
        col("discountAmount", "discount_amount", Kind::Decimal, false),
        col("freightAmount", "freight_amount", Kind::Decimal, false),
        col("otherCosts", "other_costs", Kind::Decimal, false),
        col("total", "total", Kind::Decimal, false),
        col("notes", "notes", Kind::Text, true),
        col("internalNotes", "internal_notes", Kind::Text, true),
        col("sentAt", "sent_at", Kind::Instant, true),
        col("cancelledAt", "cancelled_at", Kind::Instant, true),
        col("cancelReason", "cancel_reason", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "notes"];

    fn view(m: &purchase_order::Model) -> OrderView {
        OrderView {
            id: m.id, number: m.number, code: m.code.clone(), supplier_id: m.supplier_id, store_id: m.store_id,
            warehouse_id: m.warehouse_id, status: m.status.clone(), issue_date: m.issue_date, expected_date: m.expected_date,
            payment_term_id: m.payment_term_id, subtotal: scaled(m.subtotal, 2), discount_amount: scaled(m.discount_amount, 2),
            freight_amount: scaled(m.freight_amount, 2), other_costs: scaled(m.other_costs, 2), total: scaled(m.total, 2),
            notes: m.notes.clone(), internal_notes: m.internal_notes.clone(), sent_at: m.sent_at, cancelled_at: m.cancelled_at,
            cancel_reason: m.cancel_reason.clone(), items: Vec::new(),
        }
    }

    fn restore(b: &mut OrderBody, s: &serde_json::Value) {
        b.kept = Kept::of(s, ["sentAt", "cancelledAt"]);
        b.cancel_reason = s["cancelReason"].as_str().map(str::to_string);
    }

    fn fill(b: &OrderBody, a: &mut purchase_order::ActiveModel, existing: Option<&purchase_order::Model>) {
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.sent_at = Set(e.sent_at);
                a.cancelled_at = Set(e.cancelled_at);
                a.cancel_reason = Set(e.cancel_reason.clone());
            }
            None => {
                a.number = Set(b.kept.number.unwrap_or_default());
                a.code = Set(b.kept.code.clone().unwrap_or_default());
                a.status = Set(b.kept.status.clone().unwrap_or_else(|| "draft".into()));
                a.sent_at = Set(b.kept.at[0]);
                a.cancelled_at = Set(b.kept.at[1]);
                a.cancel_reason = Set(b.cancel_reason.clone());
            }
        }
        a.supplier_id = Set(b.supplier_id.unwrap_or_default());
        a.store_id = Set(b.store_id.unwrap_or_default());
        a.warehouse_id = Set(b.warehouse_id.unwrap_or_default());
        a.issue_date = Set(b.issue_date.unwrap_or_else(clock::today));
        a.expected_date = Set(b.expected_date);
        a.payment_term_id = Set(b.payment_term_id);
        a.subtotal = Set(b.sums.subtotal);
        a.discount_amount = Set(b.sums.discount);
        a.freight_amount = Set(money(b.freight_amount));
        a.other_costs = Set(money(b.other_costs));
        a.total = Set(b.sums.total);
        a.notes = Set(b.notes.clone());
        a.internal_notes = Set(b.internal_notes.clone());
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut OrderBody, existing: Option<&purchase_order::Model>) -> Result<()> {
        match existing {
            Some(e) => crud::require_editable(&e.status, &["draft"])?,
            None if b.kept.number.is_none() => {
                b.kept.number(tx, "purchase_order", "draft").await?;
                b.cancel_reason = None;
            }
            None => {}
        }
        require_supplier(tx, b.supplier_id).await?;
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
        let of_store = tx.txn.query_one_raw(stmt("select exists (select 1 from warehouse where tenant_id = $1 and id = $2 and store_id = $3)",
            vec![tx.tenant().into(), b.warehouse_id.into(), store.into()])).await?
            .map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false);
        if !of_store {
            return Err(Error::invalid("warehouseId", "O depósito deve ser da loja do pedido."));
        }
        finance::require::<PaymentTerms>(tx, b.payment_term_id, "paymentTermId", "Condição de pagamento não encontrada.").await?;
        let issue = *b.issue_date.get_or_insert_with(clock::today);
        if b.expected_date.is_some_and(|e| e < issue) {
            return Err(Error::invalid("expectedDate", "A previsão deve ser depois da emissão."));
        }
        for i in 0..b.items.len() {
            let name = product_name(tx, b.items[i].product_id, i).await?;
            let item = &mut b.items[i];
            item.line = i as i16 + 1;
            if blank(&item.description) {
                item.description = Some(name);
            }
        }
        let rows: Vec<_> = b.items.iter().map(|i| (i.quantity.unwrap_or_default(), i.unit_cost.unwrap_or_default(),
            money(i.discount_amount))).collect();
        let (each, sums) = totals(&rows, money(b.freight_amount), money(b.other_costs))?;
        for (item, total) in b.items.iter_mut().zip(each) {
            item.total = total;
        }
        b.sums = sums;
        Ok(())
    }

    async fn before_delete(_: &mut Tx<'_>, m: &purchase_order::Model) -> Result<()> {
        crud::require_editable(&m.status, &["draft"])
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [OrderView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<OrderItems>(txn, tenant, &ids).await?;
        for v in views {
            v.items = items.remove(&v.id).unwrap_or_default();
            v.items.sort_by_key(|i| (i.line, i.id));
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &OrderBody) -> Result<()> {
        crud::sync_children::<OrderItems>(tx, parent, &b.items).await
    }
}

async fn order_items(tx: &Tx<'_>, order: Uuid) -> Result<Vec<purchase_order_item::Model>> {
    Ok(purchase_order_item::Entity::find()
        .filter(purchase_order_item::Column::TenantId.eq(tx.tenant()))
        .filter(purchase_order_item::Column::PurchaseOrderId.eq(order))
        .order_by_asc(purchase_order_item::Column::Line)
        .order_by_asc(purchase_order_item::Column::Id)
        .all(&tx.txn)
        .await?)
}

/// draft → sent
pub async fn send_order(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<OrderView> {
    crud::act::<Orders>(db, actor, APPROVE, id, async |_, order| {
        if order.status != "draft" {
            return Err(crud::invalid_status(&order.status, "enviar"));
        }
        let mut active = order.clone().into_active_model();
        active.status = Set("sent".into());
        active.sent_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = PurchaseCancelRequest)]
pub struct CancelRequest {
    pub reason: Option<String>,
}

/// Only a draft or sent order (without confirmed receipts)
pub async fn cancel_order(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: CancelRequest) -> Result<OrderView> {
    let reason = request.reason.as_deref().map(str::trim).unwrap_or_default().to_string();
    if reason.is_empty() {
        return Err(Error::invalid("reason", rules::BLANK));
    }
    if request.reason.as_deref().unwrap_or_default().chars().count() > 1000 {
        return Err(Error::invalid("reason", "tamanho deve ser entre 0 e 1000"));
    }
    crud::act::<Orders>(db, actor, APPROVE, id, async |_, order| {
        if order.status != "draft" && order.status != "sent" {
            return Err(crud::invalid_status(&order.status, "cancelar"));
        }
        let mut active = order.clone().into_active_model();
        active.status = Set("cancelled".into());
        active.cancelled_at = Set(Some(clock::now()));
        active.cancel_reason = Set(Some(reason));
        Ok(active)
    })
    .await
}

/// A draft receipt of what is still to be received, in the order's warehouse; the freight and
/// other costs of the order come with the first receipt
pub async fn receive_order(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<(Uuid, ReceiptView)> {
    actor.require("purchase_receipts.create")?;
    let mut tx = Tx::begin(db, actor).await?;
    let order = crud::find::<Orders>(&tx.txn, &actor.tenant, id, true).await?.ok_or(Error::NotFound)?;
    if order.status != "sent" && order.status != "partially_received" {
        return Err(crud::invalid_status(&order.status, "receber"));
    }
    let confirmed = tx.txn.query_one_raw(stmt("select exists (select 1 from purchase_receipt where tenant_id = $1 \
        and purchase_order_id = $2 and status = 'confirmed')", vec![actor.tenant.clone().into(), id.into()])).await?
        .map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false);
    let zero = Decimal::new(0, 2);
    let mut items = Vec::new();
    for item in order_items(&tx, id).await? {
        let left = item.quantity - item.received_quantity;
        if left <= Decimal::ZERO {
            continue;
        }
        items.push(ReceiptItemBody {
            id: Some(Uuid::now_v7()), purchase_order_item_id: Some(item.id), product_id: Some(item.product_id),
            description: Some(item.description), quantity: Some(scale(left, 4)), unit_cost: Some(item.unit_cost),
            // The discount of the order item, in proportion to what is left
            discount_amount: Some(scale(item.discount_amount * left / item.quantity, 2)),
            update_sale_price: Some(false), new_sale_price: None, total: Decimal::ZERO, apportioned: Decimal::ZERO,
        });
    }
    let mut kept = Kept::default();
    kept.number(&tx, "purchase_receipt", "draft").await?;
    let mut body = ReceiptBody {
        purchase_order_id: Some(id), supplier_id: Some(order.supplier_id), warehouse_id: Some(order.warehouse_id),
        invoice_number: None, invoice_series: None, invoice_key: None, invoice_date: None,
        freight_amount: Some(if confirmed { zero } else { order.freight_amount }),
        other_costs: Some(if confirmed { zero } else { order.other_costs }),
        generate_payable: Some(true), payment_term_id: order.payment_term_id, financial_category_id: None, notes: None,
        items, kept, sums: Sums::default(),
    };
    receipt_totals(&mut body)?;
    let receipt = Uuid::now_v7();
    let model = crud::insert::<Receipts>(&mut tx, receipt, &body).await?;
    let view = crud::answer::<Receipts>(&tx, &model).await?;
    tx.commit().await?;
    Ok((receipt, view))
}

// ---- Receipts ----

pub struct Receipts;
pub struct ReceiptItems;

#[derive(Debug, Clone, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = PurchaseReceiptItemBody)]
#[serde(rename_all = "camelCase")]
pub struct ReceiptItemBody {
    pub id: Option<Uuid>,
    /// The item of the order it receives, when the receipt is of an order
    pub purchase_order_item_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_quantity"))]
    pub quantity: Option<Decimal>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_cost"))]
    pub unit_cost: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub discount_amount: Option<Decimal>,
    /// On confirm, the product gets newSalePrice
    pub update_sale_price: Option<bool>,
    #[validate(custom(function = "check_money"))]
    pub new_sale_price: Option<Decimal>,
    #[serde(skip)]
    pub total: Decimal,
    #[serde(skip)]
    pub apportioned: Decimal,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PurchaseReceiptItem)]
#[serde(rename_all = "camelCase")]
pub struct ReceiptItemView {
    pub id: Uuid,
    pub purchase_order_item_id: Option<Uuid>,
    pub product_id: Uuid,
    pub description: String,
    pub quantity: String,
    pub unit_cost: String,
    pub discount_amount: String,
    /// Share of the freight and other costs, by the value of the item
    pub apportioned_costs: String,
    pub total: String,
    pub update_sale_price: bool,
    pub new_sale_price: Option<String>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = PurchaseReceiptBody)]
#[serde(rename_all = "camelCase")]
pub struct ReceiptBody {
    /// null: a receipt without an order
    pub purchase_order_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub supplier_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub warehouse_id: Option<Uuid>,
    /// Invoice (NF-e) of the supplier
    #[validate(length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub invoice_number: Option<String>,
    #[validate(length(max = 5, message = "tamanho deve ser entre 0 e 5"))]
    pub invoice_series: Option<String>,
    #[validate(custom(function = "check_invoice_key"))]
    pub invoice_key: Option<String>,
    pub invoice_date: Option<NaiveDate>,
    #[validate(custom(function = "check_money"))]
    pub freight_amount: Option<Decimal>,
    #[validate(custom(function = "check_money"))]
    pub other_costs: Option<Decimal>,
    /// On confirm, a payable title with the installments of paymentTermId
    pub generate_payable: Option<bool>,
    pub payment_term_id: Option<Uuid>,
    /// Category of the payable; "Compras de mercadorias" when not given
    pub financial_category_id: Option<Uuid>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(custom(function = "not_empty_500"), nested)]
    #[serde(default)]
    pub items: Vec<ReceiptItemBody>,
    /// Number, code, status and receivedAt
    #[serde(skip)]
    pub kept: Kept,
    #[serde(skip)]
    pub sums: Sums,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = PurchaseReceipt)]
#[serde(rename_all = "camelCase")]
pub struct ReceiptView {
    pub id: Uuid,
    pub number: i64,
    /// REC-000001
    pub code: String,
    pub purchase_order_id: Option<Uuid>,
    pub supplier_id: Uuid,
    pub warehouse_id: Uuid,
    /// draft, confirmed or cancelled
    pub status: String,
    pub invoice_number: Option<String>,
    pub invoice_series: Option<String>,
    pub invoice_key: Option<String>,
    pub invoice_date: Option<NaiveDate>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub received_at: Option<Instant>,
    pub subtotal: String,
    pub discount_amount: String,
    pub freight_amount: String,
    pub other_costs: String,
    pub total: String,
    pub generate_payable: bool,
    pub payment_term_id: Option<Uuid>,
    pub financial_category_id: Option<Uuid>,
    pub notes: Option<String>,
    pub items: Vec<ReceiptItemView>,
}

impl Child for ReceiptItems {
    type Entity = purchase_receipt_item::Entity;
    type Model = purchase_receipt_item::Model;
    type Active = purchase_receipt_item::ActiveModel;
    type Body = ReceiptItemBody;
    type View = ReceiptItemView;
    const PARENT: &'static str = "receipt_id";

    fn id(b: &ReceiptItemBody) -> Option<Uuid> {
        b.id
    }
    fn fill(b: &ReceiptItemBody, a: &mut purchase_receipt_item::ActiveModel) {
        a.purchase_order_item_id = Set(b.purchase_order_item_id);
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.description = Set(b.description.clone().unwrap_or_default());
        a.quantity = Set(scale(b.quantity.unwrap_or_default(), 4));
        a.unit_cost = Set(scale(b.unit_cost.unwrap_or_default(), 4));
        a.discount_amount = Set(money(b.discount_amount));
        a.apportioned_costs = Set(scale(b.apportioned, 2));
        a.total = Set(scale(b.total, 2));
        a.update_sale_price = Set(b.update_sale_price.unwrap_or(false));
        a.new_sale_price = Set(b.new_sale_price.map(|p| scale(p, 2)));
    }
    fn view(m: &purchase_receipt_item::Model) -> ReceiptItemView {
        ReceiptItemView {
            id: m.id, purchase_order_item_id: m.purchase_order_item_id, product_id: m.product_id, description: m.description.clone(),
            quantity: scaled(m.quantity, 4), unit_cost: scaled(m.unit_cost, 4), discount_amount: scaled(m.discount_amount, 2),
            apportioned_costs: scaled(m.apportioned_costs, 2), total: scaled(m.total, 2), update_sale_price: m.update_sale_price,
            new_sale_price: m.new_sale_price.map(|p| scaled(p, 2)),
        }
    }
}

/// The totals of a receipt, with the share of freight and other costs of each item
fn receipt_totals(b: &mut ReceiptBody) -> Result<()> {
    let rows: Vec<_> = b.items.iter().map(|i| (i.quantity.unwrap_or_default(), i.unit_cost.unwrap_or_default(),
        money(i.discount_amount))).collect();
    let (each, sums) = totals(&rows, money(b.freight_amount), money(b.other_costs))?;
    let quantities: Vec<Decimal> = rows.iter().map(|r| r.0).collect();
    let shares = apportion(money(b.freight_amount) + money(b.other_costs), &each, &quantities);
    for ((item, total), share) in b.items.iter_mut().zip(each).zip(shares) {
        item.total = total;
        item.apportioned = scale(share, 2);
    }
    b.sums = sums;
    Ok(())
}

impl Resource for Receipts {
    type Entity = purchase_receipt::Entity;
    type Model = purchase_receipt::Model;
    type Active = purchase_receipt::ActiveModel;
    type Body = ReceiptBody;
    type View = ReceiptView;

    const ENTITY: &'static str = "PurchaseReceipt";
    const PERMISSION: &'static str = "purchase_receipts";
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("purchaseOrderId", "purchase_order_id", Kind::Uuid, true),
        col("supplierId", "supplier_id", Kind::Uuid, false),
        col("warehouseId", "warehouse_id", Kind::Uuid, false),
        col("status", "status", Kind::Text, false),
        col("invoiceNumber", "invoice_number", Kind::Text, true),
        col("invoiceSeries", "invoice_series", Kind::Text, true),
        col("invoiceKey", "invoice_key", Kind::Text, true),
        col("invoiceDate", "invoice_date", Kind::Date, true),
        col("receivedAt", "received_at", Kind::Instant, true),
        col("subtotal", "subtotal", Kind::Decimal, false),
        col("discountAmount", "discount_amount", Kind::Decimal, false),
        col("freightAmount", "freight_amount", Kind::Decimal, false),
        col("otherCosts", "other_costs", Kind::Decimal, false),
        col("total", "total", Kind::Decimal, false),
        col("generatePayable", "generate_payable", Kind::Bool, false),
        col("paymentTermId", "payment_term_id", Kind::Uuid, true),
        col("financialCategoryId", "financial_category_id", Kind::Uuid, true),
        col("notes", "notes", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "invoice_number", "invoice_key"];

    fn view(m: &purchase_receipt::Model) -> ReceiptView {
        ReceiptView {
            id: m.id, number: m.number, code: m.code.clone(), purchase_order_id: m.purchase_order_id, supplier_id: m.supplier_id,
            warehouse_id: m.warehouse_id, status: m.status.clone(), invoice_number: m.invoice_number.clone(),
            invoice_series: m.invoice_series.clone(), invoice_key: m.invoice_key.clone(), invoice_date: m.invoice_date,
            received_at: m.received_at, subtotal: scaled(m.subtotal, 2), discount_amount: scaled(m.discount_amount, 2),
            freight_amount: scaled(m.freight_amount, 2), other_costs: scaled(m.other_costs, 2), total: scaled(m.total, 2),
            generate_payable: m.generate_payable, payment_term_id: m.payment_term_id, financial_category_id: m.financial_category_id,
            notes: m.notes.clone(), items: Vec::new(),
        }
    }

    /// The access key keeps its digits only (blank as null)
    fn normalize(b: &mut ReceiptBody) {
        b.invoice_key = b.invoice_key.as_deref().filter(|k| !k.trim().is_empty()).map(documents::normalize_cnpj);
    }

    fn restore(b: &mut ReceiptBody, s: &serde_json::Value) {
        b.kept = Kept::of(s, ["receivedAt", "receivedAt"]);
    }

    fn fill(b: &ReceiptBody, a: &mut purchase_receipt::ActiveModel, existing: Option<&purchase_receipt::Model>) {
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.received_at = Set(e.received_at);
            }
            None => {
                a.number = Set(b.kept.number.unwrap_or_default());
                a.code = Set(b.kept.code.clone().unwrap_or_default());
                a.status = Set(b.kept.status.clone().unwrap_or_else(|| "draft".into()));
                a.received_at = Set(b.kept.at[0]);
            }
        }
        a.purchase_order_id = Set(b.purchase_order_id);
        a.supplier_id = Set(b.supplier_id.unwrap_or_default());
        a.warehouse_id = Set(b.warehouse_id.unwrap_or_default());
        a.invoice_number = Set(b.invoice_number.clone());
        a.invoice_series = Set(b.invoice_series.clone());
        a.invoice_key = Set(b.invoice_key.clone());
        a.invoice_date = Set(b.invoice_date);
        a.subtotal = Set(b.sums.subtotal);
        a.discount_amount = Set(b.sums.discount);
        a.freight_amount = Set(money(b.freight_amount));
        a.other_costs = Set(money(b.other_costs));
        a.total = Set(b.sums.total);
        a.generate_payable = Set(b.generate_payable.unwrap_or(true));
        a.payment_term_id = Set(b.payment_term_id);
        a.financial_category_id = Set(b.financial_category_id);
        a.notes = Set(b.notes.clone());
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut ReceiptBody, existing: Option<&purchase_receipt::Model>) -> Result<()> {
        match existing {
            Some(e) => crud::require_editable(&e.status, &["draft"])?,
            None => b.kept.number(tx, "purchase_receipt", "draft").await?,
        }
        require_supplier(tx, b.supplier_id).await?;
        stock::require_warehouse(tx, b.warehouse_id, "warehouseId").await?;
        finance::require::<PaymentTerms>(tx, b.payment_term_id, "paymentTermId", "Condição de pagamento não encontrada.").await?;
        if let Some(category) = b.financial_category_id {
            let found = crud::find::<FinancialCategories>(&tx.txn, tx.tenant(), category, false).await?;
            if found.is_none_or(|c| c.kind != "expense") {
                return Err(Error::invalid("financialCategoryId", "Informe uma categoria de despesa."));
            }
        }
        let mut of_order = Vec::new();
        if let Some(order) = b.purchase_order_id {
            let Some(found) = crud::find::<Orders>(&tx.txn, tx.tenant(), order, false).await? else {
                return Err(Error::invalid("purchaseOrderId", "Pedido de compra não encontrado."));
            };
            if Some(found.supplier_id) != b.supplier_id {
                return Err(Error::invalid("supplierId", "O fornecedor deve ser o do pedido."));
            }
            of_order = order_items(tx, order).await?;
        }
        for i in 0..b.items.len() {
            let name = product_name(tx, b.items[i].product_id, i).await?;
            let item = &mut b.items[i];
            if blank(&item.description) {
                item.description = Some(name);
            }
            if let Some(order_item) = item.purchase_order_item_id
                && !of_order.iter().any(|o| o.id == order_item && Some(o.product_id) == item.product_id) {
                    return Err(Error::invalid(&format!("items[{i}].purchaseOrderItemId"), "Item do pedido não encontrado para este produto."));
                }
            if item.update_sale_price == Some(true) && item.new_sale_price.is_none() {
                return Err(Error::invalid(&format!("items[{i}].newSalePrice"), "Informe o novo preço de venda."));
            }
        }
        receipt_totals(b)
    }

    async fn before_delete(_: &mut Tx<'_>, m: &purchase_receipt::Model) -> Result<()> {
        crud::require_editable(&m.status, &["draft"])
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [ReceiptView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<ReceiptItems>(txn, tenant, &ids).await?;
        for v in views {
            v.items = items.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &ReceiptBody) -> Result<()> {
        crud::sync_children::<ReceiptItems>(tx, parent, &b.items).await
    }
}

async fn receipt_items(tx: &Tx<'_>, receipt: Uuid) -> Result<Vec<purchase_receipt_item::Model>> {
    Ok(purchase_receipt_item::Entity::find()
        .filter(purchase_receipt_item::Column::TenantId.eq(tx.tenant()))
        .filter(purchase_receipt_item::Column::ReceiptId.eq(receipt))
        .order_by_asc(purchase_receipt_item::Column::Id)
        .all(&tx.txn)
        .await?)
}

/// Adds (sign 1) or takes back (sign −1) the received quantities of the order and moves its
/// status, through its record
async fn receive_quantities(tx: &mut Tx<'_>, order: &purchase_order::Model, items: &[purchase_receipt_item::Model], sign: Decimal)
    -> Result<()> {
    crud::edit::<Orders>(tx, order, async |tx, order| {
        let mut rows = order_items(tx, order.id).await?;
        for (i, item) in items.iter().enumerate() {
            let Some(row) = item.purchase_order_item_id.and_then(|o| rows.iter_mut().find(|r| r.id == o)) else { continue };
            let next = row.received_quantity + item.quantity * sign;
            if next > row.quantity {
                return Err(Error::invalid(&format!("items[{i}].quantity"),
                    format!("Recebimento maior que o saldo do pedido ({}).", (row.quantity - row.received_quantity).normalize())));
            }
            row.received_quantity = scale(next.max(Decimal::ZERO), 4);
            let mut active = row.clone().into_active_model();
            active.reset(purchase_order_item::Column::ReceivedQuantity);
            crud::stamp(&mut active, false, tx.actor);
            active.update(&tx.txn).await?;
        }
        let all = rows.iter().all(|r| r.received_quantity >= r.quantity);
        let any = rows.iter().any(|r| r.received_quantity > Decimal::ZERO);
        let mut active = order.clone().into_active_model();
        active.status = Set(if all { "received" } else if any { "partially_received" } else { "sent" }.into());
        Ok(active)
    })
    .await?;
    Ok(())
}

/// The order of the receipt, locked; none without an order
async fn lock_order(tx: &Tx<'_>, receipt: &purchase_receipt::Model) -> Result<Option<purchase_order::Model>> {
    match receipt.purchase_order_id {
        Some(id) => crud::find::<Orders>(&tx.txn, tx.tenant(), id, true).await,
        None => Ok(None),
    }
}

/// Moves the stock in, the costs and the order: draft → confirmed
pub async fn confirm_receipt(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<ReceiptView> {
    crud::act::<Receipts>(db, actor, CONFIRM, id, async |tx, receipt| {
        if receipt.status != "draft" {
            return Err(crud::invalid_status(&receipt.status, "confirmar"));
        }
        let order = lock_order(tx, receipt).await?;
        if let Some(o) = &order
            && o.status != "sent" && o.status != "partially_received" {
                return Err(Error::Conflict("invalid_status", format!("O pedido {} está em {} e não pode ser recebido.", o.code, o.status)));
            }
        stock::require_warehouse(tx, Some(receipt.warehouse_id), "warehouseId").await?;
        let items = receipt_items(tx, id).await?;
        if let Some(o) = &order {
            receive_quantities(tx, o, &items, Decimal::ONE).await?;
        }
        let mut lines = Vec::with_capacity(items.len());
        for item in &items {
            let cost = entry_cost(item.total, item.apportioned_costs, item.quantity);
            lines.push(Line { unit_cost: Some(cost), ..Line::new(item.product_id, Some(item.quantity)) });
            let tenant = tx.tenant().to_string();
            if let Some(product) = crud::find::<Products>(&tx.txn, &tenant, item.product_id, true).await? {
                let sale = item.update_sale_price.then_some(item.new_sale_price).flatten();
                crud::modify::<Products>(tx, &product, |a| {
                    a.cost_price = Set(cost);
                    if let Some(price) = sale {
                        a.sale_price = Set(price);
                    }
                }, None).await?;
            }
        }
        stock::move_lines(tx, receipt.warehouse_id, IN, &Source::of("purchase", "purchase_receipt", id), &lines, false).await?;
        if receipt.generate_payable {
            payable(tx, receipt).await?;
        }
        let mut active = receipt.clone().into_active_model();
        active.status = Set("confirmed".into());
        active.received_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

/// The payable of the receipt (04 §11.5): installments by the term from the invoice date (or
/// today), in the category given or "Compras de mercadorias"
async fn payable(tx: &mut Tx<'_>, receipt: &purchase_receipt::Model) -> Result<()> {
    let category = match receipt.financial_category_id {
        Some(c) => Some(c),
        None => ledger::category_by_code(tx, ledger::PURCHASES_CATEGORY).await?,
    };
    let Some(category) = category else { return Err(Error::invalid("financialCategoryId", "Informe a categoria da conta a pagar.")) };
    if receipt.total <= Decimal::ZERO {
        return Ok(());
    }
    let start = receipt.invoice_date.unwrap_or_else(clock::today);
    let mut dues = vec![Due { due_date: start, amount: receipt.total }];
    if let Some(term) = receipt.payment_term_id
        && let Some(installments) = ledger::term_installments(tx, term).await? {
            dues = ledger::split(receipt.total, &installments, start)?;
        }
    let description = match &receipt.invoice_number {
        Some(n) => format!("Compra {} (NF {n})", receipt.code),
        None => format!("Compra {}", receipt.code),
    };
    let store = tx.txn.query_one_raw(stmt("select store_id from warehouse where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), receipt.warehouse_id.into()])).await?.map(|r| r.try_get_by_index::<Uuid>(0)).transpose()?;
    ledger::create_title(tx, NewTitle {
        kind: "payable".into(), partner: Some(receipt.supplier_id), description, category: Some(category), store,
        source_type: "purchase_receipt".into(), source_id: receipt.id, dues, payment_method: None,
        document_number: receipt.invoice_number.clone(),
    })
    .await?;
    Ok(())
}

/// A confirmed receipt takes its goods back out (409 insufficient_stock when they were used)
/// and its payable is cancelled, unless something was paid (reverse it first)
pub async fn cancel_receipt(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<ReceiptView> {
    crud::act::<Receipts>(db, actor, CONFIRM, id, async |tx, receipt| {
        match receipt.status.as_str() {
            "draft" => {}
            "confirmed" => {
                let items = receipt_items(tx, id).await?;
                if let Some(order) = lock_order(tx, receipt).await? {
                    receive_quantities(tx, &order, &items, Decimal::NEGATIVE_ONE).await?;
                }
                let notes = format!("Cancelamento de {}", receipt.code);
                // Exits take the current average cost (04 §11.2)
                let lines: Vec<Line> = items.iter()
                    .map(|i| Line { notes: Some(notes.clone()), ..Line::new(i.product_id, Some(i.quantity)) })
                    .collect();
                stock::move_lines(tx, receipt.warehouse_id, OUT, &Source::of("reversal", "purchase_receipt", id), &lines, false).await?;
                let titles = entity::financial_title::Entity::find()
                    .filter(entity::financial_title::Column::TenantId.eq(tx.tenant()))
                    .filter(entity::financial_title::Column::SourceType.eq("purchase_receipt"))
                    .filter(entity::financial_title::Column::SourceId.eq(id))
                    .order_by_asc(entity::financial_title::Column::Id)
                    .lock_exclusive()
                    .all(&tx.txn)
                    .await?;
                for title in titles {
                    ledger::cancel_title(tx, &title, Some(notes.clone())).await?;
                }
            }
            status => return Err(crud::invalid_status(status, "cancelar")),
        }
        let mut active = receipt.clone().into_active_model();
        active.status = Set("cancelled".into());
        Ok(active)
    })
    .await
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::str::FromStr;

    fn d(s: &str) -> Decimal {
        Decimal::from_str(s).unwrap()
    }

    #[test]
    fn apportions_by_value_then_by_quantity() {
        let shares = apportion(d("10.00"), &[d("100"), d("200"), d("0")], &[d("1"), d("1"), d("1")]);
        assert_eq!(shares, [d("3.33"), d("6.67"), d("0.00")]);
        let by_quantity = apportion(d("9"), &[d("0"), d("0")], &[d("1"), d("2")]);
        assert_eq!(by_quantity, [d("3.00"), d("6.00")]);
        assert_eq!(entry_cost(d("100.00"), d("3.33"), d("3")), d("34.4433"));
    }
}
