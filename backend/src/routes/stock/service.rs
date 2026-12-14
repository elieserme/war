use std::collections::{BTreeMap, HashMap};

use axum::http::StatusCode;
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use sqlx::{FromRow, Postgres, Transaction};
use uuid::Uuid;

use crate::core::{
    company_settings::CompanySettings,
    error::{AppError, AppResult},
    ids::new_id,
};

pub const DIR_IN: &str = "in";
pub const DIR_OUT: &str = "out";

#[derive(Debug, Clone)]
pub struct StockLine {
    pub product_id: Uuid,
    pub quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub notes: Option<String>,
}

impl StockLine {
    pub fn simple(product_id: Uuid, quantity: Decimal) -> Self {
        Self {
            product_id,
            quantity: Some(quantity),
            unit_cost: None,
            notes: None,
        }
    }
}

#[derive(Debug, Clone)]
pub struct StockSource {
    pub reason: String,
    pub source_type: String,
    pub source_id: Option<Uuid>,
    pub reversal_of: Option<Uuid>,
}

impl StockSource {
    pub fn of(reason: impl Into<String>, source_type: impl Into<String>, id: Uuid) -> Self {
        Self {
            reason: reason.into(),
            source_type: source_type.into(),
            source_id: Some(id),
            reversal_of: None,
        }
    }
}

#[derive(Debug, Clone)]
pub struct MovedLine {
    pub id: Uuid,
    pub unit_cost: Decimal,
}

#[derive(Debug, Clone, FromRow)]
pub struct ProductStockInfo {
    pub id: Uuid,
    pub sku: String,
    pub kind: String,
    pub controls_stock: bool,
    pub cost_price: Decimal,
}

impl ProductStockInfo {
    pub fn stocked(&self) -> bool {
        self.controls_stock && self.kind != "service"
    }
}

#[derive(Debug, Clone)]
pub struct BalanceRow {
    pub id: Uuid,
    pub product_id: Uuid,
    pub warehouse_id: Uuid,
    pub quantity: Decimal,
    pub reserved: Decimal,
    pub average_cost: Decimal,
}

impl BalanceRow {
    pub fn available(&self) -> Decimal {
        self.quantity - self.reserved
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub struct BalanceKey {
    pub warehouse_id: Uuid,
    pub product_id: Uuid,
}

pub fn insufficient_stock_err(shortages: BTreeMap<String, Vec<String>>) -> AppError {
    AppError::Problem {
        status: StatusCode::CONFLICT,
        code: "insufficient_stock".to_string(),
        title: "Estoque insuficiente".to_string(),
        detail: "Um ou mais itens não têm saldo disponível.".to_string(),
        errors: Some(shortages),
    }
}

fn shortage_msg(p: &ProductStockInfo, b: &BalanceRow, qty: Decimal) -> String {
    format!(
        "{}: disponível {}, necessário {}.",
        p.sku,
        b.available().normalize(),
        qty.normalize()
    )
}

pub async fn negative_allowed(tx: &mut Transaction<'_, Postgres>, tenant: &str) -> AppResult<bool> {
    let settings = CompanySettings::load(&mut **tx, tenant).await?;
    Ok(settings.allow_negative_stock)
}

pub async fn load_products(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    ids: &[Uuid],
) -> AppResult<HashMap<Uuid, ProductStockInfo>> {
    let mut map = HashMap::new();
    if ids.is_empty() {
        return Ok(map);
    }
    let rows: Vec<ProductStockInfo> = sqlx::query_as(
        r#"
        SELECT id, sku, kind, controls_stock, cost_price
        FROM public.product
        WHERE tenant_id = $1 AND id = ANY($2)
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(&mut **tx)
    .await?;
    for r in rows {
        map.insert(r.id, r);
    }
    Ok(map)
}

pub async fn load_product(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Uuid,
) -> AppResult<Option<ProductStockInfo>> {
    let mut map = load_products(tx, tenant, &[id]).await?;
    Ok(map.remove(&id))
}

pub async fn require_warehouse(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    id: Option<Uuid>,
    field: &str,
) -> AppResult<Uuid> {
    let Some(wid) = id else {
        return Err(AppError::invalid(field, "Depósito não encontrado."));
    };
    let active: Option<bool> = sqlx::query_scalar(
        "SELECT active FROM public.warehouse WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(wid)
    .fetch_optional(&mut **tx)
    .await?;
    match active {
        None => Err(AppError::invalid(field, "Depósito não encontrado.")),
        Some(false) => Err(AppError::invalid(field, "O depósito está inativo.")),
        Some(true) => Ok(wid),
    }
}

/// Validates store exists, fills default warehouse when omitted, and verifies warehouse is active,
/// belongs to the store, and (if requested) allows sales.
pub async fn resolve_store_warehouse(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    store_id: Option<Uuid>,
    warehouse_id: Option<Uuid>,
    require_allow_sale: bool,
    wrong_store_msg: &str,
) -> AppResult<(Uuid, Uuid)> {
    let Some(sid) = store_id else {
        return Err(AppError::invalid("storeId", "Loja não encontrada."));
    };
    let store_ok: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.store WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(sid)
    .fetch_one(&mut **tx)
    .await?;
    if !store_ok {
        return Err(AppError::invalid("storeId", "Loja não encontrada."));
    }

    let wid = match warehouse_id {
        Some(w) => w,
        None => sqlx::query_scalar(
            "SELECT id FROM public.warehouse WHERE tenant_id = $1 AND store_id = $2 AND is_default ORDER BY id LIMIT 1",
        )
        .bind(tenant)
        .bind(sid)
        .fetch_optional(&mut **tx)
        .await?
        .ok_or_else(|| AppError::invalid("warehouseId", "A loja não tem depósito padrão."))?,
    };

    let info: Option<(bool, Uuid, bool)> = sqlx::query_as(
        "SELECT active, store_id, allow_sale FROM public.warehouse WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(wid)
    .fetch_optional(&mut **tx)
    .await?;
    let Some((active, of_store, allow_sale)) = info else {
        return Err(AppError::invalid("warehouseId", "Depósito não encontrado."));
    };
    if !active {
        return Err(AppError::invalid("warehouseId", "O depósito está inativo."));
    }
    if of_store != sid {
        return Err(AppError::invalid("warehouseId", wrong_store_msg));
    }
    if require_allow_sale && !allow_sale {
        return Err(AppError::invalid(
            "warehouseId",
            "O depósito não permite venda.",
        ));
    }
    Ok((sid, wid))
}

/// Creates missing balance rows and locks every `(warehouse_id, product_id)` pair in deterministic
/// order so concurrent multi-warehouse transfers or rebalances never deadlock.
pub async fn lock_balance_keys(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    keys: &[BalanceKey],
) -> AppResult<HashMap<BalanceKey, BalanceRow>> {
    let mut sorted = keys.to_vec();
    sorted.sort();
    sorted.dedup();
    let mut balances = HashMap::with_capacity(sorted.len());
    if sorted.is_empty() {
        return Ok(balances);
    }

    let fresh: Vec<Uuid> = (0..sorted.len()).map(|_| new_id()).collect();
    let warehouses: Vec<Uuid> = sorted.iter().map(|k| k.warehouse_id).collect();
    let products: Vec<Uuid> = sorted.iter().map(|k| k.product_id).collect();

    sqlx::query(
        r#"
        INSERT INTO public.stock_balance (tenant_id, id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, updated_at)
        SELECT $1, n.id, n.product_id, n.warehouse_id, 0, 0, 0, now()
        FROM unnest($2::uuid[], $3::uuid[], $4::uuid[]) WITH ORDINALITY AS n(id, product_id, warehouse_id, pos)
        ORDER BY n.pos
        ON CONFLICT (tenant_id, product_id, warehouse_id) DO NOTHING
        "#,
    )
    .bind(tenant)
    .bind(&fresh)
    .bind(&products)
    .bind(&warehouses)
    .execute(&mut **tx)
    .await?;

    let rows: Vec<(Uuid, Uuid, Uuid, Decimal, Decimal, Decimal)> = sqlx::query_as(
        r#"
        SELECT b.id, b.product_id, b.warehouse_id, b.quantity, b.reserved_quantity, b.average_cost
        FROM public.stock_balance b
        JOIN unnest($2::uuid[], $3::uuid[]) AS k(warehouse_id, product_id)
          ON b.warehouse_id = k.warehouse_id AND b.product_id = k.product_id
        WHERE b.tenant_id = $1
        ORDER BY b.warehouse_id, b.product_id
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(&warehouses)
    .bind(&products)
    .fetch_all(&mut **tx)
    .await?;

    for (id, product_id, warehouse_id, quantity, reserved, average_cost) in rows {
        balances.insert(
            BalanceKey {
                warehouse_id,
                product_id,
            },
            BalanceRow {
                id,
                product_id,
                warehouse_id,
                quantity,
                reserved,
                average_cost,
            },
        );
    }
    Ok(balances)
}

pub async fn lock_balances(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    products: &[Uuid],
    warehouse_id: Uuid,
) -> AppResult<HashMap<Uuid, BalanceRow>> {
    let keys: Vec<BalanceKey> = products
        .iter()
        .map(|&product_id| BalanceKey {
            warehouse_id,
            product_id,
        })
        .collect();
    let map = lock_balance_keys(tx, tenant, &keys).await?;
    Ok(map
        .into_iter()
        .map(|(k, v)| (k.product_id, v))
        .collect())
}

pub async fn lock_balance(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    product_id: Uuid,
    warehouse_id: Uuid,
) -> AppResult<BalanceRow> {
    let mut map = lock_balances(tx, tenant, &[product_id], warehouse_id).await?;
    Ok(map.remove(&product_id).expect("balance row locked"))
}

/// Executes stock movements for `lines` into or out of `warehouse_id`.
#[allow(clippy::too_many_arguments)]
pub async fn move_lines(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    actor: Option<Uuid>,
    now: DateTime<Utc>,
    warehouse_id: Uuid,
    direction: &str,
    source: &StockSource,
    lines: &[StockLine],
    mut allow_negative: bool,
) -> AppResult<Vec<Option<MovedLine>>> {
    let mut moved: Vec<Option<MovedLine>> = vec![None; lines.len()];
    if lines.is_empty() {
        return Ok(moved);
    }

    let product_ids: Vec<Uuid> = lines.iter().map(|l| l.product_id).collect();
    let products = load_products(tx, tenant, &product_ids).await?;

    let mut order: Vec<usize> = (0..lines.len()).collect();
    order.sort_by_key(|&i| lines[i].product_id);

    let mut stocked = Vec::new();
    for &i in &order {
        let line = &lines[i];
        let Some(p) = products.get(&line.product_id) else {
            return Err(AppError::invalid(
                format!("items[{i}].productId"),
                "Produto não encontrado.",
            ));
        };
        if !p.stocked() {
            continue;
        }
        let qty = line.quantity.unwrap_or(Decimal::ZERO);
        if !qty.is_sign_positive() || qty.is_zero() {
            return Err(AppError::invalid(
                format!("items[{i}].quantity"),
                "A quantidade deve ser maior que zero.",
            ));
        }
        stocked.push(p.id);
    }

    if direction == DIR_OUT && !allow_negative && !stocked.is_empty() {
        allow_negative = negative_allowed(tx, tenant).await?;
    }

    let mut balances = lock_balances(tx, tenant, &stocked, warehouse_id).await?;
    let mut shortages: BTreeMap<String, Vec<String>> = BTreeMap::new();
    let mut entries: HashMap<Uuid, Decimal> = HashMap::new();
    let mut queued_movements = Vec::new();

    for &i in &order {
        let line = &lines[i];
        let p = &products[&line.product_id];
        if !p.stocked() {
            continue;
        }
        let qty = line.quantity.unwrap().round_dp(4);
        let balance = balances.get_mut(&p.id).expect("balance locked");
        if direction == DIR_OUT && !allow_negative && balance.available() < qty {
            shortages.insert(format!("items[{i}]"), vec![shortage_msg(p, balance, qty)]);
            continue;
        }

        let unit_cost = if direction == DIR_IN {
            let uc = line.unit_cost.unwrap_or(balance.average_cost).round_dp(4);
            if !balance.quantity.is_sign_positive() || balance.quantity.is_zero() {
                balance.average_cost = uc;
            } else {
                let total_val = balance.quantity * balance.average_cost + qty * uc;
                let next_qty = balance.quantity + qty;
                balance.average_cost = (total_val / next_qty).round_dp(4);
            }
            balance.quantity += qty;
            entries.insert(p.id, balance.average_cost);
            uc
        } else {
            let uc = balance.average_cost;
            balance.quantity -= qty;
            uc
        };

        let mid = new_id();
        let total_cost = (qty * unit_cost).round_dp(2);
        let notes = line
            .notes
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(ToOwned::to_owned);

        queued_movements.push((
            mid,
            p.id,
            balance.warehouse_id,
            qty,
            unit_cost,
            total_cost,
            balance.quantity,
            balance.average_cost,
            notes,
        ));
        moved[i] = Some(MovedLine { id: mid, unit_cost });
    }

    if !shortages.is_empty() {
        return Err(insufficient_stock_err(shortages));
    }

    for (mid, pid, wid, qty, uc, tc, bal_after, avg_after, notes) in queued_movements {
        sqlx::query(
            r#"
            INSERT INTO public.stock_movement (
                tenant_id, id, created_at, created_by, product_id, warehouse_id, direction, reason,
                quantity, unit_cost, total_cost, balance_after, average_cost_after, source_type,
                source_id, reversal_of, notes, occurred_at
            )
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,clock_timestamp())
            "#,
        )
        .bind(tenant)
        .bind(mid)
        .bind(now)
        .bind(actor)
        .bind(pid)
        .bind(wid)
        .bind(direction)
        .bind(&source.reason)
        .bind(qty)
        .bind(uc)
        .bind(tc)
        .bind(bal_after)
        .bind(avg_after)
        .bind(&source.source_type)
        .bind(source.source_id)
        .bind(source.reversal_of)
        .bind(&notes)
        .execute(&mut **tx)
        .await?;
    }

    stocked.sort();
    stocked.dedup();
    for pid in &stocked {
        let b = &balances[pid];
        sqlx::query(
            r#"
            UPDATE public.stock_balance
            SET quantity = $1, average_cost = $2, last_movement_at = $3, updated_at = $3
            WHERE tenant_id = $4 AND id = $5
            "#,
        )
        .bind(b.quantity)
        .bind(b.average_cost)
        .bind(now)
        .bind(tenant)
        .bind(b.id)
        .execute(&mut **tx)
        .await?;
    }

    update_product_average_costs(tx, tenant, &entries, now).await?;
    Ok(moved)
}

async fn update_product_average_costs(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    fallbacks: &HashMap<Uuid, Decimal>,
    now: DateTime<Utc>,
) -> AppResult<()> {
    if fallbacks.is_empty() {
        return Ok(());
    }
    let mut ids: Vec<Uuid> = fallbacks.keys().copied().collect();
    ids.sort();

    // Lock products in deterministic id order before computing cross-warehouse average.
    let _locked: Vec<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.product WHERE tenant_id = $1 AND id = ANY($2) ORDER BY id FOR UPDATE",
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&mut **tx)
    .await?;

    let mut averages = fallbacks.clone();
    let rows: Vec<(Uuid, Option<Decimal>, Option<Decimal>)> = sqlx::query_as(
        r#"
        SELECT product_id, SUM(quantity * average_cost), SUM(quantity)
        FROM public.stock_balance
        WHERE tenant_id = $1 AND product_id = ANY($2) AND quantity > 0
        GROUP BY product_id
        "#,
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&mut **tx)
    .await?;

    for (pid, val, qty) in rows {
        if let (Some(v), Some(q)) = (val, qty) {
            if !q.is_zero() {
                averages.insert(pid, (v / q).round_dp(4));
            }
        }
    }

    for pid in ids {
        if let Some(&avg) = averages.get(&pid) {
            sqlx::query(
                "UPDATE public.product SET average_cost = $3, updated_at = $4 WHERE tenant_id = $1 AND id = $2",
            )
            .bind(tenant)
            .bind(pid)
            .bind(avg)
            .bind(now)
            .execute(&mut **tx)
            .await?;
        }
    }
    Ok(())
}

/// Reserves stock for a confirmed sale order.
pub async fn reserve_lines(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    now: DateTime<Utc>,
    warehouse_id: Uuid,
    lines: &[StockLine],
) -> AppResult<()> {
    let ids: Vec<Uuid> = lines.iter().map(|l| l.product_id).collect();
    let products = load_products(tx, tenant, &ids).await?;
    let stocked: Vec<Uuid> = products
        .values()
        .filter(|p| p.stocked())
        .map(|p| p.id)
        .collect();
    if stocked.is_empty() {
        return Ok(());
    }
    let mut balances = lock_balances(tx, tenant, &stocked, warehouse_id).await?;
    let allow_neg = negative_allowed(tx, tenant).await?;

    let mut order: Vec<usize> = (0..lines.len()).collect();
    order.sort_by_key(|&i| lines[i].product_id);
    let mut shortages: BTreeMap<String, Vec<String>> = BTreeMap::new();

    for &i in &order {
        let line = &lines[i];
        let Some(p) = products.get(&line.product_id) else {
            continue;
        };
        if !p.stocked() {
            continue;
        }
        let qty = line.quantity.unwrap_or(Decimal::ZERO);
        let b = balances.get_mut(&p.id).expect("balance locked");
        if !allow_neg && b.available() < qty {
            shortages.insert(format!("items[{i}]"), vec![shortage_msg(p, b, qty)]);
            continue;
        }
        b.reserved += qty;
    }

    if !shortages.is_empty() {
        return Err(insufficient_stock_err(shortages));
    }
    for b in balances.values() {
        sqlx::query(
            "UPDATE public.stock_balance SET reserved_quantity = $1, updated_at = $2 WHERE tenant_id = $3 AND id = $4",
        )
        .bind(b.reserved)
        .bind(now)
        .bind(tenant)
        .bind(b.id)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

/// Releases previously reserved stock.
pub async fn release_lines(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    now: DateTime<Utc>,
    warehouse_id: Uuid,
    lines: &[StockLine],
) -> AppResult<()> {
    let ids: Vec<Uuid> = lines.iter().map(|l| l.product_id).collect();
    let products = load_products(tx, tenant, &ids).await?;
    let stocked: Vec<Uuid> = products
        .values()
        .filter(|p| p.stocked())
        .map(|p| p.id)
        .collect();
    if stocked.is_empty() {
        return Ok(());
    }
    let mut balances = lock_balances(tx, tenant, &stocked, warehouse_id).await?;
    for line in lines {
        if let Some(b) = balances.get_mut(&line.product_id) {
            let qty = line.quantity.unwrap_or(Decimal::ZERO);
            b.reserved = (b.reserved - qty).max(Decimal::ZERO);
        }
    }
    for b in balances.values() {
        sqlx::query(
            "UPDATE public.stock_balance SET reserved_quantity = $1, updated_at = $2 WHERE tenant_id = $3 AND id = $4",
        )
        .bind(b.reserved)
        .bind(now)
        .bind(tenant)
        .bind(b.id)
        .execute(&mut **tx)
        .await?;
    }
    Ok(())
}

/// Locks union of old & new `(warehouse_id, product_id)` deterministically, then releases old and reserves new.
pub async fn rebalance_reservation(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    now: DateTime<Utc>,
    old_warehouse: Uuid,
    old_lines: &[StockLine],
    new_warehouse: Uuid,
    new_lines: &[StockLine],
) -> AppResult<()> {
    let mut ids = Vec::with_capacity(old_lines.len() + new_lines.len());
    ids.extend(old_lines.iter().map(|l| l.product_id));
    ids.extend(new_lines.iter().map(|l| l.product_id));
    let products = load_products(tx, tenant, &ids).await?;

    let mut keys = Vec::new();
    for l in old_lines {
        if products.get(&l.product_id).is_some_and(|p| p.stocked()) {
            keys.push(BalanceKey {
                warehouse_id: old_warehouse,
                product_id: l.product_id,
            });
        }
    }
    for l in new_lines {
        if products.get(&l.product_id).is_some_and(|p| p.stocked()) {
            keys.push(BalanceKey {
                warehouse_id: new_warehouse,
                product_id: l.product_id,
            });
        }
    }
    let _ = lock_balance_keys(tx, tenant, &keys).await?;
    release_lines(tx, tenant, now, old_warehouse, old_lines).await?;
    reserve_lines(tx, tenant, now, new_warehouse, new_lines).await
}
