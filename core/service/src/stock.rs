//! The stock of the company (04 §6): balances, movements, manual adjustments and their
//! reversal. The service here is the only way the stock changes (04 §11.2): each line
//! becomes a stock_movement and updates the stock_balance of the product in the warehouse,
//! locked (select ... for update) until the commit of the caller's transaction, so concurrent
//! documents never oversell. Entries recompute the weighted average cost; exits take the
//! current one and keep it. Products that do not control stock (services) make no movement.
//! Costs are null for whoever cannot see them (products.view_cost).

use std::collections::BTreeMap;

use rust_decimal::{Decimal, RoundingStrategy};
use sea_orm::ActiveValue::Set;
use sea_orm::{ConnectionTrait, DatabaseConnection, DbBackend, FromQueryResult, Statement, Value};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::Validate;

use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Tx};
use crate::error::{Error, Result};
use crate::filters;
use crate::json::scaled;
use crate::products::{Products, VIEW_COST};
use crate::rules;
use crate::tenant;

/// Until the company settings exist (02 §11), negative stock is never allowed
pub const ALLOW_NEGATIVE_STOCK: bool = false;

pub const IN: &str = "in";
pub const OUT: &str = "out";

pub(crate) fn stmt(sql: &str, values: Vec<Value>) -> Statement {
    Statement::from_sql_and_values(DbBackend::Postgres, sql, values)
}

/// The value with exactly these decimal places, rounded half away from zero
pub fn scale(value: Decimal, places: u32) -> Decimal {
    let mut d = value.round_dp_with_strategy(places, RoundingStrategy::MidpointAwayFromZero);
    d.rescale(places);
    d
}

/// A product and quantity; unit_cost only for entries (none = the current average cost)
#[derive(Debug, Clone, Default)]
pub struct Line {
    pub product: Uuid,
    pub quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub notes: Option<String>,
}

impl Line {
    pub fn new(product: Uuid, quantity: Option<Decimal>) -> Self {
        Line { product, quantity, ..Default::default() }
    }
}

/// What made the movements
#[derive(Debug, Clone, Default)]
pub struct Source {
    pub reason: String,
    pub source_type: Option<String>,
    pub source_id: Option<Uuid>,
    pub reversal_of: Option<Uuid>,
}

impl Source {
    pub fn of(reason: &str, source_type: &str, id: Uuid) -> Self {
        Source { reason: reason.into(), source_type: Some(source_type.into()), source_id: Some(id), reversal_of: None }
    }
}

/// A movement made: its id and the cost it took
#[derive(Debug, Clone)]
pub struct Moved {
    pub id: Uuid,
    pub unit_cost: Decimal,
}

/// What the stock needs of a product
#[derive(Debug, FromQueryResult)]
pub struct ProductInfo {
    pub id: Uuid,
    pub sku: String,
    pub kind: String,
    pub controls_stock: bool,
    pub cost_price: Decimal,
}

impl ProductInfo {
    pub fn stocked(&self) -> bool {
        self.controls_stock && self.kind != "service"
    }
}

#[derive(Debug, FromQueryResult)]
pub struct Balance {
    pub id: Uuid,
    pub warehouse_id: Uuid,
    pub quantity: Decimal,
    pub reserved_quantity: Decimal,
    pub average_cost: Decimal,
}

impl Balance {
    pub fn available(&self) -> Decimal {
        self.quantity - self.reserved_quantity
    }
}

/// None when there is no such product
pub async fn product(tx: &Tx<'_>, id: Uuid) -> Result<Option<ProductInfo>> {
    Ok(ProductInfo::find_by_statement(stmt(
        "select id, sku, kind, controls_stock, cost_price from product where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), id.into()],
    ))
    .one(&tx.txn)
    .await?)
}

/// 422 on the field unless the warehouse exists and is active
pub async fn require_warehouse(tx: &Tx<'_>, id: Option<Uuid>, field: &str) -> Result<()> {
    let Some(id) = id else { return Err(Error::invalid(field, "Depósito não encontrado.")) };
    let row = tx.txn.query_one_raw(stmt("select active from warehouse where tenant_id = $1 and id = $2",
        vec![tx.tenant().into(), id.into()])).await?;
    match row {
        None => Err(Error::invalid(field, "Depósito não encontrado.")),
        Some(r) if !r.try_get_by_index::<bool>(0)? => Err(Error::invalid(field, "O depósito está inativo.")),
        Some(_) => Ok(()),
    }
}

/// The balance row, created when missing and locked until the commit
pub async fn lock_balance(tx: &Tx<'_>, product: Uuid, warehouse: Uuid) -> Result<Balance> {
    tx.txn.execute_raw(stmt(
        "insert into stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at) \
         values ($1, $2, $3, $4, 0, 0, 0, now()) on conflict do nothing",
        vec![tx.tenant().into(), Uuid::now_v7().into(), product.into(), warehouse.into()],
    ))
    .await?;
    Balance::find_by_statement(stmt(
        "select id, warehouse_id, quantity, reserved_quantity, average_cost from stock_balance \
         where tenant_id = $1 and product_id = $2 and warehouse_id = $3 for update",
        vec![tx.tenant().into(), product.into(), warehouse.into()],
    ))
    .one(&tx.txn)
    .await?
    .ok_or_else(|| Error::Internal("stock balance not created".into()))
}

/// The quantities without trailing zeros
fn shortage(product: &ProductInfo, balance: &Balance, quantity: Decimal) -> String {
    format!("{}: disponível {}, necessário {}.", product.sku, balance.available().normalize(), quantity.normalize())
}

/// Locks are taken in product order, so two documents never wait for each other
fn product_order(lines: &[Line]) -> Vec<usize> {
    let mut order: Vec<usize> = (0..lines.len()).collect();
    order.sort_by_key(|i| lines[*i].product);
    order
}

/// Moves the lines in or out of the warehouse. An exit larger than the available quantity is
/// a 409 insufficient_stock listing every short line ("items[i]"), unless `allow_negative`
/// (inventory and reversals of entries already used). Answers the movements made, in the
/// order of the lines (none for lines without stock control).
pub async fn move_lines(tx: &mut Tx<'_>, warehouse: Uuid, direction: &str, source: &Source, lines: &[Line], allow_negative: bool)
    -> Result<Vec<Option<Moved>>> {
    let mut moved = vec![None; lines.len()];
    let mut shortages = BTreeMap::new();
    for i in product_order(lines) {
        let line = &lines[i];
        let Some(product) = product(tx, line.product).await? else {
            return Err(Error::invalid(&format!("items[{i}].productId"), "Produto não encontrado."));
        };
        if !product.stocked() {
            continue;
        }
        let quantity = match line.quantity {
            Some(q) if q > Decimal::ZERO => q,
            _ => return Err(Error::invalid(&format!("items[{i}].quantity"), "A quantidade deve ser maior que zero.")),
        };
        let mut balance = lock_balance(tx, product.id, warehouse).await?;
        if direction == OUT && !(allow_negative || ALLOW_NEGATIVE_STOCK) && balance.available() < quantity {
            shortages.insert(format!("items[{i}]"), vec![shortage(&product, &balance, quantity)]);
            continue;
        }
        moved[i] = Some(apply(tx, &product, &mut balance, direction, source, line, quantity).await?);
    }
    if !shortages.is_empty() {
        return Err(Error::Shortage(shortages));
    }
    Ok(moved)
}

async fn apply(tx: &mut Tx<'_>, product: &ProductInfo, balance: &mut Balance, direction: &str, source: &Source, line: &Line,
    quantity: Decimal) -> Result<Moved> {
    let quantity = scale(quantity, 4);
    let now = clock::now();
    let unit_cost = if direction == IN {
        let unit_cost = scale(line.unit_cost.unwrap_or(balance.average_cost), 4);
        // Weighted average; a balance at or below zero starts over from the entry cost
        if balance.quantity <= Decimal::ZERO {
            balance.average_cost = unit_cost;
        } else {
            let total = balance.quantity * balance.average_cost + quantity * unit_cost;
            balance.average_cost = scale(total / (balance.quantity + quantity), 4);
        }
        balance.quantity += quantity;
        unit_cost
    } else {
        balance.quantity -= quantity;
        balance.average_cost
    };
    tx.txn.execute_raw(stmt(
        "update stock_balance set quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3 where tenant_id = $4 and id = $5",
        vec![balance.quantity.into(), balance.average_cost.into(), now.into(), tx.tenant().into(), balance.id.into()],
    ))
    .await?;
    // The id and occurred_at come after the lock of the balance: two documents that wait for
    // each other go into the history in the order they changed the balance, so the
    // balanceAfter of the kardex follow one another
    let id = Uuid::now_v7();
    let notes = line.notes.as_deref().map(str::trim).filter(|n| !n.is_empty()).map(str::to_string);
    tx.txn.execute_raw(stmt(
        "insert into stock_movement (tenant_id, id, created_at, created_by, product_id, warehouse_id, direction, reason, \
         quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type, source_id, reversal_of, notes, occurred_at) \
         values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, clock_timestamp())",
        vec![
            tx.tenant().into(), id.into(), now.into(), tx.actor.user.into(), product.id.into(), balance.warehouse_id.into(),
            direction.into(), source.reason.clone().into(), quantity.into(), unit_cost.into(), scale(quantity * unit_cost, 2).into(),
            balance.quantity.into(), balance.average_cost.into(), source.source_type.clone().into(), source.source_id.into(),
            source.reversal_of.into(), notes.into(),
        ],
    ))
    .await?;
    if direction == IN {
        update_average_cost(tx, product.id, balance.average_cost).await?;
    }
    Ok(Moved { id, unit_cost })
}

/// product.average_cost: the average of the warehouses with stock, weighted by quantity;
/// through the record, so the product keeps its history
async fn update_average_cost(tx: &mut Tx<'_>, product: Uuid, fallback: Decimal) -> Result<()> {
    let row = tx.txn.query_one_raw(stmt(
        "select sum(quantity * average_cost), sum(quantity) from stock_balance where tenant_id = $1 and product_id = $2 and quantity > 0",
        vec![tx.tenant().into(), product.into()],
    ))
    .await?;
    let (value, quantity): (Option<Decimal>, Option<Decimal>) = match row {
        Some(r) => (r.try_get_by_index(0)?, r.try_get_by_index(1)?),
        None => (None, None),
    };
    let average = match (value, quantity) {
        (Some(v), Some(q)) if !q.is_zero() => scale(v / q, 4),
        _ => fallback,
    };
    let tenant = tx.tenant().to_string();
    let Some(existing) = crud::find::<Products>(&tx.txn, &tenant, product, true).await? else { return Ok(()) };
    crud::modify::<Products>(tx, &existing, |a| a.average_cost = Set(average), None).await?;
    Ok(())
}

/// Reserves the lines for a confirmed sale (04 §11.3): the reserved quantity grows, and the
/// available quantity must cover it (409 insufficient_stock, as `move_lines`)
pub async fn reserve(tx: &Tx<'_>, warehouse: Uuid, lines: &[Line]) -> Result<()> {
    let mut shortages = BTreeMap::new();
    for i in product_order(lines) {
        let line = &lines[i];
        let Some(product) = product(tx, line.product).await?.filter(ProductInfo::stocked) else { continue };
        let balance = lock_balance(tx, product.id, warehouse).await?;
        let quantity = line.quantity.unwrap_or_default();
        if !ALLOW_NEGATIVE_STOCK && balance.available() < quantity {
            shortages.insert(format!("items[{i}]"), vec![shortage(&product, &balance, quantity)]);
            continue;
        }
        set_reserved(tx, &balance, balance.reserved_quantity + quantity).await?;
    }
    if !shortages.is_empty() {
        return Err(Error::Shortage(shortages));
    }
    Ok(())
}

/// Undoes `reserve` (the sale was completed, changed or cancelled)
pub async fn release(tx: &Tx<'_>, warehouse: Uuid, lines: &[Line]) -> Result<()> {
    for i in product_order(lines) {
        let line = &lines[i];
        let Some(product) = product(tx, line.product).await?.filter(ProductInfo::stocked) else { continue };
        let balance = lock_balance(tx, product.id, warehouse).await?;
        let reserved = (balance.reserved_quantity - line.quantity.unwrap_or_default()).max(Decimal::ZERO);
        set_reserved(tx, &balance, reserved).await?;
    }
    Ok(())
}

async fn set_reserved(tx: &Tx<'_>, balance: &Balance, reserved: Decimal) -> Result<()> {
    tx.txn.execute_raw(stmt("update stock_balance set reserved_quantity = $1, updated_at = $2 where tenant_id = $3 and id = $4",
        vec![reserved.into(), clock::now().into(), tx.tenant().into(), balance.id.into()])).await?;
    Ok(())
}

// ---- Reads ----

fn cost(value: Decimal, places: u32, with_cost: bool) -> Option<String> {
    with_cost.then(|| scaled(value, places))
}

/// A query being built: its SQL and its values ($n in order)
struct Query {
    sql: String,
    values: Vec<Value>,
}

impl Query {
    fn new(sql: &str) -> Self {
        Query { sql: sql.into(), values: Vec::new() }
    }
    fn push(&mut self, sql: &str) -> &mut Self {
        self.sql.push_str(sql);
        self
    }
    fn bind(&mut self, value: impl Into<Value>) -> &mut Self {
        self.values.push(value.into());
        let n = self.values.len();
        self.sql.push_str(&format!("${n}"));
        self
    }
    fn statement(&self) -> Statement {
        stmt(&self.sql, self.values.clone())
    }
}

#[derive(Debug, Default)]
pub struct BalanceFilter {
    pub warehouse: Option<Uuid>,
    pub store: Option<Uuid>,
    pub product: Option<Uuid>,
    pub category: Option<Uuid>,
    pub q: Option<String>,
    pub below_min: bool,
    pub non_zero: bool,
}

const BALANCES_FROM: &str = " from stock_balance b join product p on p.tenant_id = b.tenant_id and p.id = b.product_id \
    join warehouse w on w.tenant_id = b.tenant_id and w.id = b.warehouse_id where b.tenant_id = ";

fn balance_where(q: &mut Query, tenant: &str, f: &BalanceFilter) {
    q.bind(tenant.to_string());
    if let Some(w) = f.warehouse {
        q.push(" and b.warehouse_id = ").bind(w);
    }
    if let Some(s) = f.store {
        q.push(" and w.store_id = ").bind(s);
    }
    if let Some(p) = f.product {
        q.push(" and b.product_id = ").bind(p);
    }
    if let Some(c) = f.category {
        q.push(" and p.category_id in (with recursive tree (id) as (select id from product_category where id = ").bind(c)
            .push(" union select c.id from product_category c join tree t on c.parent_id = t.id) select id from tree)");
    }
    if let Some(text) = f.q.as_deref().map(str::trim).filter(|t| !t.is_empty()) {
        let pattern = format!("%{}%", filters::escape_like(text));
        q.push(" and (");
        for (n, column) in ["p.name", "p.sku", "p.barcode"].iter().enumerate() {
            if n > 0 {
                q.push(" or ");
            }
            q.push(&format!("public.search_text({column}) like public.search_text(")).bind(pattern.clone()).push(") escape '!'");
        }
        q.push(")");
    }
    if f.below_min {
        q.push(" and b.quantity < p.min_stock");
    }
    if f.non_zero {
        q.push(" and b.quantity <> 0");
    }
}

#[derive(Debug, FromQueryResult)]
struct BalanceRow {
    product_id: Uuid,
    sku: String,
    name: String,
    warehouse_id: Uuid,
    warehouse_code: String,
    warehouse_name: String,
    store_id: Uuid,
    quantity: Decimal,
    reserved_quantity: Decimal,
    average_cost: Decimal,
    min_stock: Decimal,
    last_movement_at: Option<Instant>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = StockBalance)]
#[serde(rename_all = "camelCase")]
pub struct BalanceView {
    pub product_id: Uuid,
    pub sku: String,
    pub name: String,
    pub warehouse_id: Uuid,
    pub warehouse_code: String,
    pub warehouse_name: String,
    pub store_id: Uuid,
    pub quantity: String,
    pub reserved: String,
    pub available: String,
    pub average_cost: Option<String>,
    pub min_stock: String,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub last_movement_at: Option<Instant>,
}

async fn count(db: &impl ConnectionTrait, q: &Query) -> Result<u64> {
    let row = db.query_one_raw(q.statement()).await?;
    Ok(row.map(|r| r.try_get_by_index::<i64>(0)).transpose()?.unwrap_or(0) as u64)
}

fn page_of(q: &mut Query, page: Option<(u64, u64)>) {
    if let Some((page, size)) = page {
        q.push(" limit ").bind(size as i64).push(" offset ").bind((page * size) as i64);
    }
}

/// The balances of the filter, by product name: the page and the total
pub async fn balances(db: &impl ConnectionTrait, tenant: &str, f: &BalanceFilter, page: Option<(u64, u64)>, with_cost: bool)
    -> Result<(Vec<BalanceView>, u64)> {
    let mut c = Query::new(&format!("select count(*){BALANCES_FROM}"));
    balance_where(&mut c, tenant, f);
    let total = count(db, &c).await?;
    let mut q = Query::new(&format!("select b.product_id, p.sku, p.name, b.warehouse_id, w.code as warehouse_code, \
        w.name as warehouse_name, w.store_id, b.quantity, b.reserved_quantity, b.average_cost, p.min_stock, b.last_movement_at{BALANCES_FROM}"));
    balance_where(&mut q, tenant, f);
    q.push(" order by p.name, w.code, b.id");
    page_of(&mut q, page);
    let rows = BalanceRow::find_by_statement(q.statement()).all(db).await?;
    let items = rows
        .into_iter()
        .map(|r| BalanceView {
            product_id: r.product_id, sku: r.sku, name: r.name, warehouse_id: r.warehouse_id, warehouse_code: r.warehouse_code,
            warehouse_name: r.warehouse_name, store_id: r.store_id, quantity: scaled(r.quantity, 4),
            reserved: scaled(r.reserved_quantity, 4), available: scaled(r.quantity - r.reserved_quantity, 4),
            average_cost: cost(r.average_cost, 4, with_cost), min_stock: scaled(r.min_stock, 4), last_movement_at: r.last_movement_at,
        })
        .collect();
    Ok((items, total))
}

#[derive(Debug, Default)]
pub struct MovementFilter {
    pub product: Option<Uuid>,
    pub warehouse: Option<Uuid>,
    pub source: Option<Uuid>,
    pub reason: Option<String>,
    pub direction: Option<String>,
    pub source_type: Option<String>,
    pub from: Option<chrono::NaiveDate>,
    pub to: Option<chrono::NaiveDate>,
    pub ids: Option<Vec<Uuid>>,
}

const MOVEMENTS_FROM: &str = " from stock_movement m join product p on p.tenant_id = m.tenant_id and p.id = m.product_id \
    join warehouse w on w.tenant_id = m.tenant_id and w.id = m.warehouse_id where m.tenant_id = ";

fn movement_where(q: &mut Query, tenant: &str, f: &MovementFilter) {
    q.bind(tenant.to_string());
    if let Some(p) = f.product {
        q.push(" and m.product_id = ").bind(p);
    }
    if let Some(w) = f.warehouse {
        q.push(" and m.warehouse_id = ").bind(w);
    }
    for (column, value) in [("m.reason", &f.reason), ("m.direction", &f.direction), ("m.source_type", &f.source_type)] {
        if let Some(v) = value {
            q.push(&format!(" and {column} = ")).bind(v.clone());
        }
    }
    if let Some(s) = f.source {
        q.push(" and m.source_id = ").bind(s);
    }
    if let Some(from) = f.from {
        q.push(" and m.occurred_at >= ").bind(clock::start_of_day(from));
    }
    if let Some(to) = f.to {
        q.push(" and m.occurred_at < ").bind(clock::start_of_day(to + chrono::Duration::days(1)));
    }
    if let Some(ids) = &f.ids {
        q.push(" and m.id = any(").bind(ids.clone()).push(")");
    }
}

#[derive(Debug, FromQueryResult)]
struct MovementRow {
    id: Uuid,
    product_id: Uuid,
    sku: String,
    name: String,
    warehouse_id: Uuid,
    warehouse_code: String,
    direction: String,
    reason: String,
    quantity: Decimal,
    unit_cost: Decimal,
    total_cost: Decimal,
    balance_after: Decimal,
    average_cost_after: Decimal,
    source_type: Option<String>,
    source_id: Option<Uuid>,
    reversal_of: Option<Uuid>,
    notes: Option<String>,
    occurred_at: Instant,
    created_by: Option<Uuid>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = StockMovement)]
#[serde(rename_all = "camelCase")]
pub struct MovementView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub sku: String,
    pub name: String,
    pub warehouse_id: Uuid,
    pub warehouse_code: String,
    pub direction: String,
    pub reason: String,
    pub quantity: String,
    pub unit_cost: Option<String>,
    pub total_cost: Option<String>,
    pub balance_after: String,
    pub average_cost_after: Option<String>,
    pub source_type: Option<String>,
    pub source_id: Option<Uuid>,
    pub reversal_of: Option<Uuid>,
    pub notes: Option<String>,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub occurred_at: Instant,
    pub created_by: Option<Uuid>,
}

/// The movements of the filter, newest first: the page and the total
pub async fn movements(db: &impl ConnectionTrait, tenant: &str, f: &MovementFilter, page: Option<(u64, u64)>, with_cost: bool)
    -> Result<(Vec<MovementView>, u64)> {
    let mut c = Query::new(&format!("select count(*){MOVEMENTS_FROM}"));
    movement_where(&mut c, tenant, f);
    let total = count(db, &c).await?;
    let mut q = Query::new(&format!("select m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code as warehouse_code, \
        m.direction, m.reason, m.quantity, m.unit_cost, m.total_cost, m.balance_after, m.average_cost_after, m.source_type, \
        m.source_id, m.reversal_of, m.notes, m.occurred_at, m.created_by{MOVEMENTS_FROM}"));
    movement_where(&mut q, tenant, f);
    q.push(" order by m.occurred_at desc, m.id desc");
    page_of(&mut q, page);
    let rows = MovementRow::find_by_statement(q.statement()).all(db).await?;
    let items = rows
        .into_iter()
        .map(|r| MovementView {
            id: r.id, product_id: r.product_id, sku: r.sku, name: r.name, warehouse_id: r.warehouse_id,
            warehouse_code: r.warehouse_code, direction: r.direction, reason: r.reason, quantity: scaled(r.quantity, 4),
            unit_cost: cost(r.unit_cost, 4, with_cost), total_cost: cost(r.total_cost, 2, with_cost),
            balance_after: scaled(r.balance_after, 4), average_cost_after: cost(r.average_cost_after, 4, with_cost),
            source_type: r.source_type, source_id: r.source_id, reversal_of: r.reversal_of, notes: r.notes,
            occurred_at: r.occurred_at, created_by: r.created_by,
        })
        .collect();
    Ok((items, total))
}

type Page<T> = (Vec<T>, u64, u64, u64);

pub fn balance_filter(params: &[(String, String)]) -> Result<BalanceFilter> {
    Ok(BalanceFilter {
        warehouse: filters::uuid_param(params, "warehouseId")?,
        store: filters::uuid_param(params, "storeId")?,
        product: filters::uuid_param(params, "productId")?,
        category: filters::uuid_param(params, "categoryId")?,
        q: filters::text_param(params, "q"),
        below_min: filters::flag(params, "belowMin"),
        non_zero: filters::flag(params, "nonZero"),
    })
}

/// The balance of each product in each warehouse, by product name
pub async fn list_balances(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Page<BalanceView>> {
    actor.require("stock.read")?;
    let (page, size) = filters::paging(params)?;
    let f = balance_filter(params)?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let (items, total) = balances(&txn, &actor.tenant, &f, Some((page, size)), actor.access.can(VIEW_COST)).await?;
    Ok((items, total, page, size))
}

/// The stock movements, newest first
pub async fn list_movements(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<Page<MovementView>> {
    actor.require("stock.read")?;
    let (page, size) = filters::paging(params)?;
    let f = MovementFilter {
        product: filters::uuid_param(params, "productId")?,
        warehouse: filters::uuid_param(params, "warehouseId")?,
        reason: filters::text_param(params, "reason"),
        direction: filters::text_param(params, "direction"),
        source_type: filters::text_param(params, "sourceType"),
        source: filters::uuid_param(params, "sourceId")?,
        from: filters::date_param(params, "dateFrom")?,
        to: filters::date_param(params, "dateTo")?,
        ids: None,
    };
    let txn = tenant::read(db, &actor.tenant).await?;
    let (items, total) = movements(&txn, &actor.tenant, &f, Some((page, size)), actor.access.can(VIEW_COST)).await?;
    Ok((items, total, page, size))
}

async fn require_product(txn: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<()> {
    if crud::exists::<Products>(txn, tenant, id).await? { Ok(()) } else { Err(Error::NotFound) }
}

/// The balance of the product in each warehouse
pub async fn product_stock(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<BalanceView>> {
    actor.require("stock.read")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    require_product(&txn, &actor.tenant, id).await?;
    let f = BalanceFilter { product: Some(id), ..Default::default() };
    let (items, _) = balances(&txn, &actor.tenant, &f, None, actor.access.can(VIEW_COST)).await?;
    Ok(items)
}

/// The kardex: the movements of the product, newest first
pub async fn product_movements(db: &DatabaseConnection, actor: &Actor, id: Uuid, params: &[(String, String)]) -> Result<Page<MovementView>> {
    actor.require("stock.read")?;
    let (page, size) = filters::paging(params)?;
    let f = MovementFilter {
        product: Some(id),
        warehouse: filters::uuid_param(params, "warehouseId")?,
        reason: filters::text_param(params, "reason"),
        from: filters::date_param(params, "dateFrom")?,
        to: filters::date_param(params, "dateTo")?,
        ..Default::default()
    };
    let txn = tenant::read(db, &actor.tenant).await?;
    require_product(&txn, &actor.tenant, id).await?;
    let (items, total) = movements(&txn, &actor.tenant, &f, Some((page, size)), actor.access.can(VIEW_COST)).await?;
    Ok((items, total, page, size))
}

/// The given movements, in the given order
async fn views(db: &DatabaseConnection, actor: &Actor, ids: Vec<Uuid>) -> Result<Vec<MovementView>> {
    if ids.is_empty() {
        return Ok(Vec::new());
    }
    let txn = tenant::read(db, &actor.tenant).await?;
    let f = MovementFilter { ids: Some(ids.clone()), ..Default::default() };
    let (mut items, _) = movements(&txn, &actor.tenant, &f, None, actor.access.can(VIEW_COST)).await?;
    let mut ordered = Vec::with_capacity(ids.len());
    for id in ids {
        if let Some(n) = items.iter().position(|m| m.id == id) {
            ordered.push(items.swap_remove(n));
        }
    }
    Ok(ordered)
}

// ---- Adjustments ----

#[derive(Debug, Deserialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AdjustmentItem {
    pub product_id: Option<Uuid>,
    pub direction: Option<String>,
    pub quantity: Option<Decimal>,
    pub new_quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct Adjustment {
    pub warehouse_id: Option<Uuid>,
    pub reason: Option<String>,
    pub items: Option<Vec<Option<AdjustmentItem>>>,
}

/// The messages of a body checked by hand
#[derive(Default)]
pub struct Errors(BTreeMap<String, Vec<String>>);

impl Errors {
    pub fn add(&mut self, field: impl Into<String>, message: impl Into<String>) {
        self.0.entry(field.into()).or_default().push(message.into());
    }
    pub fn rule(&mut self, field: impl Into<String>, check: std::result::Result<(), validator::ValidationError>) {
        if let Err(e) = check {
            self.add(field, e.message.unwrap_or_default().into_owned());
        }
    }
    pub fn check(self) -> Result<()> {
        if self.0.is_empty() { Ok(()) } else { Err(Error::Invalid(self.0)) }
    }
}

pub fn at_least_zero(v: &Decimal) -> std::result::Result<(), validator::ValidationError> {
    if *v < Decimal::ZERO {
        return Err(rules::error("range", "deve ser maior que ou igual à 0"));
    }
    Ok(())
}

pub fn above_zero(v: &Decimal) -> std::result::Result<(), validator::ValidationError> {
    if *v <= Decimal::ZERO {
        return Err(rules::error("range", "deve ser maior que 0"));
    }
    Ok(())
}

impl Adjustment {
    fn check(&self) -> Result<()> {
        let mut errs = Errors::default();
        if self.warehouse_id.is_none() {
            errs.add("warehouseId", rules::NULL);
        }
        match &self.reason {
            None => errs.add("reason", rules::NULL),
            Some(r) => errs.rule("reason", rules::one_of(r, "adjustment|loss|internal_use|initial")),
        }
        match &self.items {
            None => errs.add("items", rules::EMPTY),
            Some(items) if items.is_empty() => errs.add("items", rules::EMPTY),
            Some(items) if items.len() > 500 => errs.add("items", "tamanho deve ser entre 0 e 500"),
            _ => {}
        }
        for (i, item) in self.items.iter().flatten().enumerate() {
            let path = format!("items[{i}]");
            let Some(item) = item else {
                errs.add(path, rules::NULL);
                continue;
            };
            if item.product_id.is_none() {
                errs.add(format!("{path}.productId"), rules::NULL);
            }
            if let Some(d) = &item.direction {
                errs.rule(format!("{path}.direction"), rules::one_of(d, "in|out"));
            }
            if let Some(q) = &item.quantity {
                errs.rule(format!("{path}.quantity"), above_zero(q));
            }
            if let Some(q) = &item.new_quantity {
                errs.rule(format!("{path}.newQuantity"), at_least_zero(q));
            }
            if let Some(c) = &item.unit_cost {
                errs.rule(format!("{path}.unitCost"), at_least_zero(c));
            }
            if item.notes.as_ref().is_some_and(|n| n.chars().count() > 5000) {
                errs.add(format!("{path}.notes"), "tamanho deve ser entre 0 e 5000");
            }
        }
        errs.check()
    }
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = StockAdjusted)]
pub struct Adjusted {
    pub id: Uuid,
    pub movements: Vec<MovementView>,
}

/// A manual adjustment: newQuantity moves the difference to the current balance; otherwise
/// direction and quantity (loss and internal_use only go out, initial only in). The
/// movements share the id of the adjustment as sourceId (sourceType manual).
pub async fn adjust(db: &DatabaseConnection, actor: &Actor, a: Adjustment) -> Result<Adjusted> {
    a.check()?;
    actor.require("stock.adjust")?;
    let id = Uuid::now_v7();
    let mut tx = Tx::begin(db, actor).await?;
    require_warehouse(&tx, a.warehouse_id, "warehouseId").await?;
    let warehouse = a.warehouse_id.unwrap_or_default();
    let reason = a.reason.clone().unwrap_or_default();
    let items: Vec<AdjustmentItem> = a.items.unwrap_or_default().into_iter().flatten().collect();
    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|i| items[*i].product_id);
    let mut made = Vec::new();
    let mut shortages = BTreeMap::new();
    for i in order {
        match adjust_one(&mut tx, &reason, warehouse, &items[i], i, id).await {
            Ok(Some(moved)) => made.push(moved),
            Ok(None) => {}
            Err(Error::Shortage(mut s)) => {
                if let Some((_, messages)) = s.pop_first() {
                    shortages.insert(format!("items[{i}]"), messages);
                }
            }
            Err(e) => return Err(e),
        }
    }
    if !shortages.is_empty() {
        return Err(Error::Shortage(shortages));
    }
    tx.commit().await?;
    Ok(Adjusted { id, movements: views(db, actor, made).await? })
}

async fn adjust_one(tx: &mut Tx<'_>, reason: &str, warehouse: Uuid, item: &AdjustmentItem, index: usize, id: Uuid) -> Result<Option<Uuid>> {
    let field = format!("items[{index}]");
    let Some(product) = product(tx, item.product_id.unwrap_or_default()).await? else {
        return Err(Error::invalid(&format!("{field}.productId"), "Produto não encontrado."));
    };
    if !product.controls_stock {
        return Err(Error::invalid(&format!("{field}.productId"), format!("{} não controla estoque.", product.sku)));
    }
    let mut direction = match reason {
        "loss" | "internal_use" => OUT.to_string(),
        "initial" => IN.to_string(),
        _ => item.direction.clone().unwrap_or_default(),
    };
    if let Some(given) = &item.direction
        && !direction.is_empty() && *given != direction {
            return Err(Error::invalid(&format!("{field}.direction"), format!("Este motivo só permite {direction}.")));
        }
    let mut quantity = item.quantity;
    if let Some(new_quantity) = item.new_quantity {
        let balance = lock_balance(tx, product.id, warehouse).await?;
        let difference = new_quantity - balance.quantity;
        if difference.is_zero() {
            return Ok(None);
        }
        let by_difference = if difference > Decimal::ZERO { IN } else { OUT };
        if !direction.is_empty() && direction != by_difference {
            return Err(Error::invalid(&format!("{field}.newQuantity"), format!("Este motivo só permite {direction}.")));
        }
        direction = by_difference.to_string();
        quantity = Some(difference.abs());
    } else if direction.is_empty() || quantity.is_none() {
        return Err(Error::invalid(&field, "Informe newQuantity, ou direction e quantity."));
    }
    let mut unit_cost = item.unit_cost;
    if unit_cost.is_none() && direction == IN {
        let balance = lock_balance(tx, product.id, warehouse).await?;
        unit_cost = Some(if balance.average_cost > Decimal::ZERO { balance.average_cost } else { product.cost_price });
    }
    let line = Line { product: product.id, quantity, unit_cost, notes: item.notes.clone() };
    let moved = move_lines(tx, warehouse, &direction, &Source::of(reason, "manual", id), &[line], false).await?;
    Ok(moved.into_iter().next().flatten().map(|m| m.id))
}

#[derive(Debug, FromQueryResult)]
struct Reversible {
    product_id: Uuid,
    warehouse_id: Uuid,
    direction: String,
    reason: String,
    quantity: Decimal,
    unit_cost: Decimal,
    source_type: Option<String>,
    source_id: Option<Uuid>,
}

/// Reverses a manual movement with the opposite one (reason reversal), once
pub async fn reverse(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<MovementView> {
    actor.require("stock.adjust")?;
    let mut tx = Tx::begin(db, actor).await?;
    let m = Reversible::find_by_statement(stmt(
        "select product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id \
         from stock_movement where tenant_id = $1 and id = $2",
        vec![actor.tenant.clone().into(), id.into()],
    ))
    .one(&tx.txn)
    .await?
    .ok_or(Error::NotFound)?;
    if m.source_type.as_deref() != Some("manual") || m.reason == "reversal" {
        return Err(Error::Conflict("not_reversible",
            "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.".into()));
    }
    let reversed = tx.txn.query_one_raw(stmt("select exists (select 1 from stock_movement where tenant_id = $1 and reversal_of = $2)",
        vec![actor.tenant.clone().into(), id.into()])).await?.map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false);
    if reversed {
        return Err(Error::Conflict("already_reversed", "Este movimento já foi estornado.".into()));
    }
    let opposite = if m.direction == IN { OUT } else { IN };
    let line = Line { product: m.product_id, quantity: Some(m.quantity), unit_cost: Some(m.unit_cost), notes: Some("Estorno".into()) };
    let source = Source { reason: "reversal".into(), source_type: Some("manual".into()), source_id: m.source_id, reversal_of: Some(id) };
    let moved = move_lines(&mut tx, m.warehouse_id, opposite, &source, &[line], false).await?;
    tx.commit().await?;
    let made: Vec<Uuid> = moved.into_iter().flatten().map(|m| m.id).collect();
    views(db, actor, made).await?.pop().ok_or(Error::NotFound)
}
