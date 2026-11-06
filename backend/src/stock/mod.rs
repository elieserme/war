//! Balances, movements and manual adjustments of the stock (04 §6); every change goes
//! through the stock service. Costs are left null for whoever cannot see them
//! (products.view_cost).

pub mod documents;
pub mod service;

use crate::core::db::sql::*;
use crate::entities::company::{product, stock_balance, stock_movement, warehouse};
use std::collections::BTreeMap;

use axum::Router;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::Response;
use axum::routing::{get, post};
use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Value, json};
use uuid::Uuid;

use self::service::{IN, Line, OUT, Source};
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::ids;
use crate::core::json::{decimal, instant};
use crate::core::model::Val;
use crate::core::problem::{ApiError, ApiResult, Errors, Problem};
use crate::core::resource;
use crate::core::validation::{self, Rule, max};
use crate::registers::products::{PRODUCT, VIEW_COST};
use crate::state::AppState;

#[derive(Default)]
pub struct BalanceFilter {
    pub warehouse: Option<Uuid>,
    pub store: Option<Uuid>,
    pub product: Option<Uuid>,
    pub category: Option<Uuid>,
    pub q: Option<String>,
    pub below_min: bool,
    pub non_zero: bool,
}

#[derive(Default)]
pub struct MovementFilter {
    pub product: Option<Uuid>,
    pub warehouse: Option<Uuid>,
    pub reason: Option<String>,
    pub direction: Option<String>,
    pub source_type: Option<String>,
    pub source: Option<Uuid>,
    pub from: Option<NaiveDate>,
    pub to: Option<NaiveDate>,
    pub ids: Option<Vec<Uuid>>,
}

fn cost(value: Decimal, places: u32, with_cost: bool) -> Value {
    if with_cost {
        json!(decimal(&value, places))
    } else {
        Value::Null
    }
}

fn opt_instant(value: Option<DateTime<Utc>>) -> Value {
    value.map(|v| json!(instant(&v))).unwrap_or(Value::Null)
}

fn balance_select(filter: &BalanceFilter) -> sea_orm::Select<stock_balance::Entity> {
    let mut query = stock_balance::Entity::find()
        .join(JoinType::InnerJoin, stock_balance::Relation::Product.def())
        .join(
            JoinType::InnerJoin,
            stock_balance::Relation::Warehouse.def(),
        );
    if let Some(warehouse) = filter.warehouse {
        query = query.filter(stock_balance::Column::WarehouseId.eq(warehouse));
    }
    if let Some(store) = filter.store {
        query = query.filter(warehouse::Column::StoreId.eq(store));
    }
    if let Some(product) = filter.product {
        query = query.filter(stock_balance::Column::ProductId.eq(product));
    }
    if let Some(category) = filter.category {
        query = query.filter(crate::registers::catalog::in_subcategories(
            (product::Entity, product::Column::CategoryId),
            category,
        ));
    }
    if let Some(q) = filter.q.as_deref().map(str::trim).filter(|q| !q.is_empty()) {
        use crate::core::filters::{search_expr, search_pattern};
        let pattern = search_pattern(q);
        let matches =
            |column: product::Column| search_expr(Expr::col((product::Entity, column)), &pattern);
        query = query.filter(
            Condition::any()
                .add(matches(product::Column::Name))
                .add(matches(product::Column::Sku))
                .add(matches(product::Column::Barcode)),
        );
    }
    if filter.below_min {
        query = query.filter(
            Expr::col((stock_balance::Entity, stock_balance::Column::Quantity))
                .lt(Expr::col((product::Entity, product::Column::MinStock))),
        );
    }
    if filter.non_zero {
        query = query.filter(stock_balance::Column::Quantity.ne(Decimal::ZERO));
    }
    query
}

#[derive(sea_orm::FromQueryResult)]
struct Balance {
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
    last_movement_at: Option<DateTime<Utc>>,
}

/// The balances of the filter, by product name: (the page, the total)
pub async fn balances(
    state: &AppState,
    tenant: &str,
    filter: &BalanceFilter,
    page: Option<(i64, i64)>,
    with_cost: bool,
) -> ApiResult<(Vec<Value>, i64)> {
    let conn = state.db.read(tenant).await?;
    let total = balance_select(filter).total(&*conn).await? as i64;
    let mut select = balance_select(filter)
        .select_only()
        .columns([
            stock_balance::Column::ProductId,
            stock_balance::Column::WarehouseId,
            stock_balance::Column::Quantity,
            stock_balance::Column::ReservedQuantity,
            stock_balance::Column::AverageCost,
            stock_balance::Column::LastMovementAt,
        ])
        .column(product::Column::Sku)
        .column(product::Column::Name)
        .column(product::Column::MinStock)
        .column(warehouse::Column::StoreId)
        .column_as(warehouse::Column::Code, "warehouse_code")
        .column_as(warehouse::Column::Name, "warehouse_name")
        .order_by_asc(product::Column::Name)
        .order_by_asc(warehouse::Column::Code)
        .order_by_asc(stock_balance::Column::Id);
    if let Some((page, size)) = page {
        select = select.limit(size as u64).offset((page * size) as u64);
    }
    let rows = select.into_model::<Balance>().all(&*conn).await?;
    let items = rows
        .into_iter()
        .map(|row| {
            json!({
                "productId": row.product_id,
                "sku": row.sku,
                "name": row.name,
                "warehouseId": row.warehouse_id,
                "warehouseCode": row.warehouse_code,
                "warehouseName": row.warehouse_name,
                "storeId": row.store_id,
                "quantity": decimal(&row.quantity, 4),
                "reserved": decimal(&row.reserved_quantity, 4),
                "available": decimal(&(row.quantity - row.reserved_quantity), 4),
                "averageCost": cost(row.average_cost, 4, with_cost),
                "minStock": decimal(&row.min_stock, 4),
                "lastMovementAt": opt_instant(row.last_movement_at),
            })
        })
        .collect();
    Ok((items, total))
}

fn movement_select(filter: &MovementFilter) -> sea_orm::Select<stock_movement::Entity> {
    use stock_movement::Column;
    let mut query = stock_movement::Entity::find();
    for (column, value) in [
        (Column::ProductId, filter.product),
        (Column::WarehouseId, filter.warehouse),
        (Column::SourceId, filter.source),
    ] {
        if let Some(value) = value {
            query = query.filter(column.eq(value));
        }
    }
    for (column, value) in [
        (Column::Reason, &filter.reason),
        (Column::Direction, &filter.direction),
        (Column::SourceType, &filter.source_type),
    ] {
        if let Some(value) = value {
            query = query.filter(column.eq(value.clone()));
        }
    }
    if let Some(from) = filter.from {
        query = query.filter(Column::OccurredAt.gte(ids::start_of_day(from)));
    }
    if let Some(to) = filter.to.and_then(|to| to.succ_opt()) {
        query = query.filter(Column::OccurredAt.lt(ids::start_of_day(to)));
    }
    if let Some(ids) = &filter.ids {
        query = query.filter(Column::Id.is_in(ids.iter().copied()));
    }
    query
}

/// The movements of the filter, newest first: (the page, the total)
pub async fn movements(
    state: &AppState,
    tenant: &str,
    filter: &MovementFilter,
    page: Option<(i64, i64)>,
    with_cost: bool,
) -> ApiResult<(Vec<Value>, i64)> {
    let conn = state.db.read(tenant).await?;
    let total = movement_select(filter).total(&*conn).await? as i64;
    let mut select = movement_select(filter)
        .order_by_desc(stock_movement::Column::OccurredAt)
        .order_by_desc(stock_movement::Column::Id);
    if let Some((page, size)) = page {
        select = select.limit(size as u64).offset((page * size) as u64);
    }
    let rows = select.all(&*conn).await?;
    // The sku and name of the products and the code of the warehouses on the page
    let products: BTreeMap<Uuid, (String, String)> = product::Entity::find()
        .select_only()
        .columns([
            product::Column::Id,
            product::Column::Sku,
            product::Column::Name,
        ])
        .filter(product::Column::Id.is_in(rows.iter().map(|m| m.product_id)))
        .into_tuple::<(Uuid, String, String)>()
        .all(&*conn)
        .await?
        .into_iter()
        .map(|(id, sku, name)| (id, (sku, name)))
        .collect();
    let warehouses: BTreeMap<Uuid, String> = warehouse::Entity::find()
        .select_only()
        .columns([warehouse::Column::Id, warehouse::Column::Code])
        .filter(warehouse::Column::Id.is_in(rows.iter().map(|m| m.warehouse_id)))
        .into_tuple::<(Uuid, String)>()
        .all(&*conn)
        .await?
        .into_iter()
        .collect();
    let items = rows
        .into_iter()
        .map(|m| {
            let (sku, name) = products.get(&m.product_id).cloned().unwrap_or_default();
            json!({
                "id": m.id,
                "productId": m.product_id,
                "sku": sku,
                "name": name,
                "warehouseId": m.warehouse_id,
                "warehouseCode": warehouses.get(&m.warehouse_id),
                "direction": m.direction,
                "reason": m.reason,
                "quantity": decimal(&m.quantity, 4),
                "unitCost": cost(m.unit_cost, 4, with_cost),
                "totalCost": cost(m.total_cost, 2, with_cost),
                "balanceAfter": decimal(&m.balance_after, 4),
                "averageCostAfter": cost(m.average_cost_after, 4, with_cost),
                "sourceType": m.source_type,
                "sourceId": m.source_id,
                "reversalOf": m.reversal_of,
                "notes": m.notes,
                "occurredAt": instant(&m.occurred_at),
                "createdBy": m.created_by,
            })
        })
        .collect();
    Ok((items, total))
}

/// The given movements, in the given order
async fn views(state: &AppState, caller: &Caller, ids: &[Uuid]) -> ApiResult<Vec<Value>> {
    if ids.is_empty() {
        return Ok(vec![]);
    }
    let filter = MovementFilter {
        ids: Some(ids.to_vec()),
        ..MovementFilter::default()
    };
    let with_cost = caller.can(state, VIEW_COST).await?;
    let (items, _) = movements(state, caller.company()?, &filter, None, with_cost).await?;
    Ok(ids
        .iter()
        .filter_map(|id| items.iter().find(|i| i["id"] == json!(id)).cloned())
        .collect())
}

fn text(origin: &Origin, name: &str) -> Option<String> {
    origin
        .param(name)
        .filter(|t| !t.trim().is_empty())
        .map(str::to_string)
}

// Balance of each product in each warehouse, by product name
async fn list_balances(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "stock.read").await?;
    let (page, size) = http::paging(&origin)?;
    let filter = BalanceFilter {
        warehouse: origin.uuid("warehouseId")?,
        store: origin.uuid("storeId")?,
        product: origin.uuid("productId")?,
        category: origin.uuid("categoryId")?,
        q: text(&origin, "q"),
        below_min: origin.flag("belowMin"),
        non_zero: origin.flag("nonZero"),
    };
    let with_cost = caller.can(&state, VIEW_COST).await?;
    let (items, total) = balances(
        &state,
        caller.company()?,
        &filter,
        Some((page, size)),
        with_cost,
    )
    .await?;
    Ok(http::page(&origin, items, page, size, total))
}

// Stock movements, newest first
async fn list_movements(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, "stock.read").await?;
    let (page, size) = http::paging(&origin)?;
    let filter = MovementFilter {
        product: origin.uuid("productId")?,
        warehouse: origin.uuid("warehouseId")?,
        reason: text(&origin, "reason"),
        direction: text(&origin, "direction"),
        source_type: text(&origin, "sourceType"),
        source: origin.uuid("sourceId")?,
        from: origin.date("dateFrom")?,
        to: origin.date("dateTo")?,
        ids: None,
    };
    let with_cost = caller.can(&state, VIEW_COST).await?;
    let (items, total) = movements(
        &state,
        caller.company()?,
        &filter,
        Some((page, size)),
        with_cost,
    )
    .await?;
    Ok(http::page(&origin, items, page, size, total))
}

async fn require_product(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<()> {
    if !resource::exists(&*state.db.read(caller.company()?).await?, &PRODUCT, id).await? {
        return Err(Problem::not_found().into());
    }
    Ok(())
}

// Balance of the product in each warehouse
pub async fn product_stock(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "stock.read").await?;
    require_product(&state, &caller, id).await?;
    let filter = BalanceFilter {
        product: Some(id),
        ..BalanceFilter::default()
    };
    let with_cost = caller.can(&state, VIEW_COST).await?;
    let (items, _) = balances(&state, caller.company()?, &filter, None, with_cost).await?;
    Ok(http::ok(Value::Array(items)))
}

// Kardex: stock movements of the product, newest first
pub async fn product_movements(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "stock.read").await?;
    let (page, size) = http::paging(&origin)?;
    let filter = MovementFilter {
        product: Some(id),
        warehouse: origin.uuid("warehouseId")?,
        reason: text(&origin, "reason"),
        from: origin.date("dateFrom")?,
        to: origin.date("dateTo")?,
        ..MovementFilter::default()
    };
    require_product(&state, &caller, id).await?;
    let with_cost = caller.can(&state, VIEW_COST).await?;
    let (items, total) = movements(
        &state,
        caller.company()?,
        &filter,
        Some((page, size)),
        with_cost,
    )
    .await?;
    Ok(http::page(&origin, items, page, size, total))
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct AdjustmentItem {
    product_id: Option<Uuid>,
    direction: Option<String>,
    quantity: Option<Decimal>,
    new_quantity: Option<Decimal>,
    unit_cost: Option<Decimal>,
    notes: Option<String>,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct Adjustment {
    warehouse_id: Option<Uuid>,
    reason: Option<String>,
    items: Option<Vec<Option<AdjustmentItem>>>,
}

fn decimal_rules(errors: &mut Errors, path: &str, value: Option<Decimal>, rules: &[Rule]) {
    validation::check(
        errors,
        path,
        &value.map(Val::Decimal).unwrap_or(Val::Null),
        rules,
    );
}

impl Adjustment {
    fn check(&self) -> ApiResult<()> {
        let mut errors = Errors::new();
        if self.warehouse_id.is_none() {
            errors.add("warehouseId", "não deve ser nulo");
        }
        let reasons = Rule::Pattern("adjustment|loss|internal_use|initial", None);
        validation::text(
            &mut errors,
            "reason",
            &self.reason,
            &[Rule::NotNull, reasons],
        );
        match &self.items {
            None => errors.add("items", "não deve estar vazio"),
            Some(items) if items.is_empty() => errors.add("items", "não deve estar vazio"),
            Some(items) if items.len() > 500 => {
                errors.add("items", "tamanho deve ser entre 0 e 500")
            }
            Some(_) => {}
        }
        for (i, item) in self.items.iter().flatten().enumerate() {
            let Some(item) = item else {
                errors.add(format!("items[{i}]"), "não deve ser nulo");
                continue;
            };
            if item.product_id.is_none() {
                errors.add(format!("items[{i}].productId"), "não deve ser nulo");
            }
            let directions = Rule::Pattern("in|out", None);
            validation::text(
                &mut errors,
                &format!("items[{i}].direction"),
                &item.direction,
                &[directions],
            );
            decimal_rules(
                &mut errors,
                &format!("items[{i}].quantity"),
                item.quantity,
                &[Rule::DecimalMin("0", false)],
            );
            let at_least_zero = [Rule::DecimalMin("0", true)];
            decimal_rules(
                &mut errors,
                &format!("items[{i}].newQuantity"),
                item.new_quantity,
                &at_least_zero,
            );
            decimal_rules(
                &mut errors,
                &format!("items[{i}].unitCost"),
                item.unit_cost,
                &at_least_zero,
            );
            validation::text(
                &mut errors,
                &format!("items[{i}].notes"),
                &item.notes,
                &[max(5000)],
            );
        }
        Ok(errors.check()?)
    }
}

/// Manual adjustment: newQuantity moves the difference to the current balance; otherwise
/// direction and quantity (loss and internal_use only go out, initial only in). The
/// movements share the id of the adjustment as sourceId (sourceType manual).
async fn adjust(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let adjustment: Adjustment = body.parse("adjustment")?;
    adjustment.check()?;
    caller.require(&state, "stock.adjust").await?;
    let id = ids::new_id();
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let warehouse = adjustment.warehouse_id.unwrap_or_default();
    service::require_warehouse(&mut tx, Some(warehouse), "warehouseId").await?;
    let items: Vec<&AdjustmentItem> = adjustment.items.iter().flatten().flatten().collect();
    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|i| items[*i].product_id);
    let reason = adjustment.reason.as_deref().unwrap_or("");
    let mut made = vec![];
    let mut shortages = BTreeMap::new();
    for i in order {
        match adjust_one(&mut tx, reason, warehouse, items[i], i, id).await {
            Ok(Some(moved)) => made.push(moved),
            Ok(None) => {}
            Err(ApiError::Problem(problem)) if problem.code == "insufficient_stock" => {
                let message = problem
                    .errors
                    .into_iter()
                    .flat_map(|e| e.into_values())
                    .next()
                    .unwrap_or_default();
                shortages.insert(format!("items[{i}]"), message);
            }
            Err(error) => return Err(error),
        }
    }
    if !shortages.is_empty() {
        return Err(service::insufficient(shortages).into());
    }
    tx.commit().await?;
    let movements = views(&state, &caller, &made).await?;
    Ok(http::json_response(
        StatusCode::CREATED,
        json!({"id": id, "movements": movements}),
    ))
}

async fn adjust_one(
    tx: &mut Tx,
    reason: &str,
    warehouse: Uuid,
    item: &AdjustmentItem,
    index: usize,
    id: Uuid,
) -> ApiResult<Option<Uuid>> {
    let field = format!("items[{index}]");
    let product = service::product(tx, item.product_id.unwrap_or_default())
        .await?
        .ok_or_else(|| Problem::field(format!("{field}.productId"), "Produto não encontrado."))?;
    if !product.controls_stock {
        return Err(Problem::field(
            format!("{field}.productId"),
            format!("{} não controla estoque.", product.sku),
        )
        .into());
    }
    let mut direction = match reason {
        "loss" | "internal_use" => Some(OUT),
        "initial" => Some(IN),
        _ => item.direction.as_deref(),
    };
    if let (Some(given), Some(allowed)) = (item.direction.as_deref(), direction)
        && given != allowed
    {
        return Err(Problem::field(
            format!("{field}.direction"),
            format!("Este motivo só permite {allowed}."),
        )
        .into());
    }
    let mut quantity = item.quantity;
    if let Some(new_quantity) = item.new_quantity {
        let balance = service::lock_balance(tx, product.id, warehouse).await?;
        let difference = new_quantity - balance.quantity;
        if difference.is_zero() {
            return Ok(None);
        }
        let by_difference = if difference > Decimal::ZERO { IN } else { OUT };
        if let Some(allowed) = direction
            && allowed != by_difference
        {
            return Err(Problem::field(
                format!("{field}.newQuantity"),
                format!("Este motivo só permite {allowed}."),
            )
            .into());
        }
        direction = Some(by_difference);
        quantity = Some(difference.abs());
    } else if direction.is_none() || quantity.is_none() {
        return Err(Problem::field(field, "Informe newQuantity, ou direction e quantity.").into());
    }
    let direction = direction.unwrap_or(IN);
    let mut unit_cost = item.unit_cost;
    if unit_cost.is_none() && direction == IN {
        let average = service::lock_balance(tx, product.id, warehouse)
            .await?
            .average_cost;
        unit_cost = Some(if average > Decimal::ZERO {
            average
        } else {
            product.cost_price
        });
    }
    let line = Line {
        product: product.id,
        quantity,
        unit_cost,
        notes: item.notes.clone(),
    };
    let moved = service::move_lines(
        tx,
        warehouse,
        direction,
        Source::of(reason, "manual", id),
        &[line],
        false,
    )
    .await?;
    Ok(moved[0].map(|m| m.id))
}

// Reverses a manual movement with the opposite one (reason reversal), once
async fn reverse(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, "stock.adjust").await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let original = stock_movement::Entity::find_by_id(id)
        .one(tx.db())
        .await?
        .ok_or_else(Problem::not_found)?;
    if original.source_type.as_deref() != Some("manual") || original.reason == "reversal" {
        return Err(Problem::conflict(
            "not_reversible",
            "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.",
        )
        .into());
    }
    let reversed = exists(
        stock_movement::Entity::find().filter(stock_movement::Column::ReversalOf.eq(id)),
        tx.db(),
    )
    .await?;
    if reversed {
        return Err(
            Problem::conflict("already_reversed", "Este movimento já foi estornado.").into(),
        );
    }
    let direction = if original.direction == IN { OUT } else { IN };
    let line = Line {
        product: original.product_id,
        quantity: Some(original.quantity),
        unit_cost: Some(original.unit_cost),
        notes: Some("Estorno".into()),
    };
    let source = Source {
        reason: "reversal",
        source_type: "manual",
        source_id: original.source_id,
        reversal_of: Some(id),
    };
    let warehouse = original.warehouse_id;
    let moved = service::move_lines(&mut tx, warehouse, direction, source, &[line], false).await?;
    tx.commit().await?;
    let reversal = moved[0].map(|m| m.id).into_iter().collect::<Vec<_>>();
    let view = views(&state, &caller, &reversal)
        .await?
        .pop()
        .ok_or_else(Problem::not_found)?;
    Ok(http::ok(view))
}

pub fn routes() -> Router<AppState> {
    let stock = Router::new()
        .route("/balances", get(list_balances))
        .route("/movements", get(list_movements))
        .route("/adjustments", post(adjust))
        .route("/movements/{id}/reverse", post(reverse))
        .nest("/transfers", documents::transfer_routes());
    Router::new()
        .nest("/v1/stock", stock)
        .merge(documents::inventory_routes())
}
