//! The only way the stock changes (04 §11.2): each line becomes a stock_movement and updates
//! the stock_balance of the product in the warehouse, locked (select ... for update) until
//! the commit of the caller's transaction, so concurrent documents never oversell.
//!
//! Entries recompute the weighted average cost; exits take the current one and keep it.
//! Products that do not control stock (services) make no movement.

use crate::core::db::sql::*;
use crate::entities::company::{product as products, stock_balance, stock_movement, warehouse};
use sea_orm::sea_query::OnConflict;
use std::collections::BTreeMap;

use rust_decimal::{Decimal, RoundingStrategy};
use uuid::Uuid;

use crate::core::audit::Tx;
use crate::core::ids;
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource;
use crate::registers::products::PRODUCT;

// Until the company settings exist (02 §11), negative stock is never allowed
pub const ALLOW_NEGATIVE_STOCK: bool = false;

pub const IN: &str = "in";
pub const OUT: &str = "out";

/// A product and quantity; unit_cost only for entries (None = the current average cost)
#[derive(Clone, Debug)]
pub struct Line {
    pub product: Uuid,
    pub quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub notes: Option<String>,
}

impl Line {
    pub fn new(product: Uuid, quantity: Option<Decimal>) -> Line {
        Line {
            product,
            quantity,
            unit_cost: None,
            notes: None,
        }
    }
}

/// What made the movements
#[derive(Clone, Copy, Debug)]
pub struct Source<'a> {
    pub reason: &'a str,
    pub source_type: &'a str,
    pub source_id: Option<Uuid>,
    pub reversal_of: Option<Uuid>,
}

impl<'a> Source<'a> {
    pub fn of(reason: &'a str, source_type: &'a str, source_id: Uuid) -> Source<'a> {
        Source {
            reason,
            source_type,
            source_id: Some(source_id),
            reversal_of: None,
        }
    }
}

/// A movement made: its id and the cost it took
#[derive(Clone, Copy, Debug)]
pub struct Moved {
    pub id: Uuid,
    pub unit_cost: Decimal,
}

/// What the stock needs of a product
#[derive(Clone, Debug, sea_orm::FromQueryResult)]
pub struct Product {
    pub id: Uuid,
    pub sku: String,
    pub kind: String,
    pub controls_stock: bool,
    pub cost_price: Decimal,
}

crate::from_row!(Product);

impl Product {
    pub fn stocked(&self) -> bool {
        self.controls_stock && self.kind != "service"
    }
}

#[derive(Clone, Copy, Debug, sea_orm::FromQueryResult)]
pub struct Balance {
    pub id: Uuid,
    pub warehouse_id: Uuid,
    pub quantity: Decimal,
    pub reserved_quantity: Decimal,
    pub average_cost: Decimal,
}

crate::from_row!(Balance);

impl Balance {
    pub fn available(&self) -> Decimal {
        self.quantity - self.reserved_quantity
    }
}

/// The value with exactly these decimal places, rounded half away from zero (setScale)
pub fn scale(value: Decimal, places: u32) -> Decimal {
    let mut rounded = value.round_dp_with_strategy(places, RoundingStrategy::MidpointAwayFromZero);
    rounded.rescale(places);
    rounded
}

/// BigDecimal.stripTrailingZeros().toPlainString()
pub fn plain(value: Decimal) -> String {
    value.normalize().to_string()
}

pub async fn product(tx: &mut Tx, id: Uuid) -> ApiResult<Option<Product>> {
    Ok(products::Entity::find_by_id(id)
        .into_model::<Product>()
        .one(tx.db())
        .await?)
}

/// 422 on field unless the warehouse exists and is active
pub async fn require_warehouse(tx: &mut Tx, id: Option<Uuid>, field: &str) -> ApiResult<()> {
    let active: Option<bool> = match id {
        Some(id) => {
            warehouse::Entity::find_by_id(id)
                .select_only()
                .column(warehouse::Column::Active)
                .into_tuple()
                .one(tx.db())
                .await?
        }
        None => None,
    };
    match active {
        None => Err(Problem::field(field, "Depósito não encontrado.").into()),
        Some(false) => Err(Problem::field(field, "O depósito está inativo.").into()),
        Some(true) => Ok(()),
    }
}

/// The balance row, created when missing and locked until the commit
pub async fn lock_balance(tx: &mut Tx, product: Uuid, warehouse: Uuid) -> ApiResult<Balance> {
    // The first movement of the product in the warehouse creates its balance
    stock_balance::Entity::insert(stock_balance::ActiveModel {
        id: Set(ids::new_id()),
        product_id: Set(product),
        warehouse_id: Set(warehouse),
        quantity: Set(Decimal::ZERO),
        reserved_quantity: Set(Decimal::ZERO),
        average_cost: Set(Decimal::ZERO),
        updated_at: Set(tx.now),
        ..Default::default()
    })
    .on_conflict(
        OnConflict::columns([
            stock_balance::Column::ProductId,
            stock_balance::Column::WarehouseId,
        ])
        .do_nothing()
        .to_owned(),
    )
    .exec_without_returning(tx.db())
    .await?;
    let balance = stock_balance::Entity::find()
        .filter(stock_balance::Column::ProductId.eq(product))
        .filter(stock_balance::Column::WarehouseId.eq(warehouse))
        .lock_exclusive()
        .into_model::<Balance>()
        .one(tx.db())
        .await?;
    Ok(balance.ok_or_else(|| {
        sea_orm::DbErr::RecordNotFound(format!("stock_balance {product} {warehouse}"))
    })?)
}

pub fn insufficient(shortages: BTreeMap<String, Vec<String>>) -> Problem {
    Problem {
        errors: Some(shortages),
        ..Problem::new(
            409,
            "insufficient_stock",
            "Estoque insuficiente",
            "Um ou mais itens não têm saldo disponível.",
        )
    }
}

fn shortage(product: &Product, balance: &Balance, quantity: Decimal) -> String {
    format!(
        "{}: disponível {}, necessário {}.",
        product.sku,
        plain(balance.available()),
        plain(quantity)
    )
}

// Locks are taken in product order, so two documents never wait for each other
fn product_order(lines: &[Line]) -> Vec<usize> {
    let mut order: Vec<usize> = (0..lines.len()).collect();
    order.sort_by_key(|i| lines[*i].product);
    order
}

/// Moves the lines in or out of the warehouse. An exit larger than the available quantity
/// is a 409 insufficient_stock listing every short line ("items[i]"), unless allow_negative
/// (inventory and reversals of entries that were already used). Answers the movements
/// made, in the order of the lines (None for lines without stock control).
pub async fn move_lines(
    tx: &mut Tx,
    warehouse: Uuid,
    direction: &str,
    source: Source<'_>,
    lines: &[Line],
    allow_negative: bool,
) -> ApiResult<Vec<Option<Moved>>> {
    let mut moved = vec![None; lines.len()];
    let mut shortages = BTreeMap::new();
    for i in product_order(lines) {
        let line = &lines[i];
        let product = product(tx, line.product).await?.ok_or_else(|| {
            Problem::field(format!("items[{i}].productId"), "Produto não encontrado.")
        })?;
        if !product.stocked() {
            continue;
        }
        let quantity = match line.quantity {
            Some(quantity) if quantity > Decimal::ZERO => quantity,
            _ => {
                return Err(Problem::field(
                    format!("items[{i}].quantity"),
                    "A quantidade deve ser maior que zero.",
                )
                .into());
            }
        };
        let mut balance = lock_balance(tx, product.id, warehouse).await?;
        if direction == OUT
            && !(allow_negative || ALLOW_NEGATIVE_STOCK)
            && balance.available() < quantity
        {
            shortages.insert(
                format!("items[{i}]"),
                vec![shortage(&product, &balance, quantity)],
            );
            continue;
        }
        moved[i] = Some(
            apply(
                tx,
                &product,
                &mut balance,
                direction,
                source,
                line,
                quantity,
            )
            .await?,
        );
    }
    if !shortages.is_empty() {
        return Err(insufficient(shortages).into());
    }
    Ok(moved)
}

async fn apply(
    tx: &mut Tx,
    product: &Product,
    balance: &mut Balance,
    direction: &str,
    source: Source<'_>,
    line: &Line,
    quantity: Decimal,
) -> ApiResult<Moved> {
    let quantity = scale(quantity, 4);
    let unit_cost;
    if direction == IN {
        unit_cost = scale(line.unit_cost.unwrap_or(balance.average_cost), 4);
        // Weighted average; a balance at or below zero starts over from the entry cost
        balance.average_cost = if balance.quantity <= Decimal::ZERO {
            unit_cost
        } else {
            scale(
                (balance.quantity * balance.average_cost + quantity * unit_cost)
                    / (balance.quantity + quantity),
                4,
            )
        };
        balance.quantity += quantity;
    } else {
        unit_cost = balance.average_cost;
        balance.quantity -= quantity;
    }
    let now = tx.now;
    stock_balance::Entity::update_many()
        .col_expr(stock_balance::Column::Quantity, Expr::val(balance.quantity))
        .col_expr(
            stock_balance::Column::AverageCost,
            Expr::val(balance.average_cost),
        )
        .col_expr(stock_balance::Column::LastMovementAt, Expr::val(now))
        .col_expr(stock_balance::Column::UpdatedAt, Expr::val(now))
        .filter(stock_balance::Column::Id.eq(balance.id))
        .exec(tx.db())
        .await?;
    let id = ids::new_id();
    let notes = line
        .notes
        .as_deref()
        .map(str::trim)
        .filter(|n| !n.is_empty());
    stock_movement::Entity::insert(stock_movement::ActiveModel {
        id: Set(id),
        created_at: Set(now),
        created_by: Set(Some(tx.actor)),
        product_id: Set(product.id),
        warehouse_id: Set(balance.warehouse_id),
        direction: Set(direction.to_string()),
        reason: Set(source.reason.to_string()),
        quantity: Set(quantity),
        unit_cost: Set(unit_cost),
        total_cost: Set(scale(quantity * unit_cost, 2)),
        balance_after: Set(balance.quantity),
        average_cost_after: Set(balance.average_cost),
        source_type: Set(Some(source.source_type.to_string())),
        source_id: Set(source.source_id),
        reversal_of: Set(source.reversal_of),
        notes: Set(notes.map(str::to_string)),
        occurred_at: Set(now),
    })
    .exec_without_returning(tx.db())
    .await?;
    if direction == IN {
        update_average_cost(tx, product.id, balance.average_cost).await?;
    }
    Ok(Moved { id, unit_cost })
}

// product.average_cost: the average of the warehouses with stock, weighted by quantity
async fn update_average_cost(tx: &mut Tx, product: Uuid, fallback: Decimal) -> ApiResult<()> {
    let totals: Option<(Option<Decimal>, Option<Decimal>)> = stock_balance::Entity::find()
        .select_only()
        .expr(
            Expr::col(stock_balance::Column::Quantity)
                .mul(Expr::col(stock_balance::Column::AverageCost))
                .sum(),
        )
        .column_as(stock_balance::Column::Quantity.sum(), "quantity")
        .filter(stock_balance::Column::ProductId.eq(product))
        .filter(stock_balance::Column::Quantity.gt(Decimal::ZERO))
        .into_tuple()
        .one(tx.db())
        .await?;
    let (value, quantity) = totals.unwrap_or_default();
    let average = match (value, quantity) {
        (Some(value), Some(quantity)) if !quantity.is_zero() => scale(value / quantity, 4),
        _ => fallback,
    };
    // Through the record, so the product keeps its history as in the Java API
    if let Some(existing) = resource::find(tx.db(), &PRODUCT, product, true).await? {
        let mut changed = existing.clone();
        changed.set("averageCost", crate::core::model::Val::Decimal(average));
        resource::write(tx, &existing, &mut changed).await?;
    }
    Ok(())
}

/// Reserves the lines for a confirmed sale (04 §11.3): the reserved quantity grows, and the
/// available quantity must cover it (409 insufficient_stock, as move_lines)
pub async fn reserve(tx: &mut Tx, warehouse: Uuid, lines: &[Line]) -> ApiResult<()> {
    let mut shortages = BTreeMap::new();
    for i in product_order(lines) {
        let line = &lines[i];
        let Some(product) = product(tx, line.product).await?.filter(Product::stocked) else {
            continue;
        };
        let balance = lock_balance(tx, product.id, warehouse).await?;
        let quantity = line.quantity.unwrap_or_default();
        if !ALLOW_NEGATIVE_STOCK && balance.available() < quantity {
            shortages.insert(
                format!("items[{i}]"),
                vec![shortage(&product, &balance, quantity)],
            );
            continue;
        }
        set_reserved(tx, &balance, balance.reserved_quantity + quantity).await?;
    }
    if !shortages.is_empty() {
        return Err(insufficient(shortages).into());
    }
    Ok(())
}

/// Undoes reserve (the sale was completed, changed or cancelled)
pub async fn release(tx: &mut Tx, warehouse: Uuid, lines: &[Line]) -> ApiResult<()> {
    for i in product_order(lines) {
        let line = &lines[i];
        let Some(product) = product(tx, line.product).await?.filter(Product::stocked) else {
            continue;
        };
        let balance = lock_balance(tx, product.id, warehouse).await?;
        let reserved =
            (balance.reserved_quantity - line.quantity.unwrap_or_default()).max(Decimal::ZERO);
        set_reserved(tx, &balance, reserved).await?;
    }
    Ok(())
}

async fn set_reserved(tx: &mut Tx, balance: &Balance, reserved: Decimal) -> ApiResult<()> {
    let now = tx.now;
    stock_balance::Entity::update_many()
        .col_expr(stock_balance::Column::ReservedQuantity, Expr::val(reserved))
        .col_expr(stock_balance::Column::UpdatedAt, Expr::val(now))
        .filter(stock_balance::Column::Id.eq(balance.id))
        .exec(tx.db())
        .await?;
    Ok(())
}
