//! Transfers between warehouses and inventory counts (04 §6, §11.2): documents with a
//! number and a status, each guarded by one permission for every action (stock.transfer,
//! stock.inventory).

use crate::core::db::sql::*;
use crate::entities::company::{product, stock_balance};
use std::collections::{HashMap, HashSet};

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{post, put};
use rust_decimal::Decimal;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use uuid::Uuid;

use super::service::{self, IN, Line, OUT, Source};
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::document;
use crate::core::http::JsonBody;
use crate::core::json::decimal;
use crate::core::model::{Child, ChildRecord, Default, Kind, Mode, Record, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::registers::catalog::{self, CATEGORY};
use crate::state::AppState;

const TRANSFER_GUARD: &str = "stock.transfer";
const INVENTORY_GUARD: &str = "stock.inventory";

pub static TRANSFER: Spec = Spec {
    entity: "StockTransfer",
    table: "stock_transfer",
    permission: "stock",
    trash_permission: None,
    guard: Some(TRANSFER_GUARD),
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // TRF-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        field("fromWarehouseId", "from_warehouse_id", Kind::Uuid).rules(&[Rule::NotNull]),
        field("toWarehouseId", "to_warehouse_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // draft, completed or cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("draft")),
        field("completedAt", "completed_at", Kind::Instant).mode(Mode::ReadOnly),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
    ],
    children: &[Child {
        name: "items",
        table: "stock_transfer_item",
        parent_column: "transfer_id",
        order: "id",
        fields: &[
            field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
            field("quantity", "quantity", Kind::Decimal(4)).rules(&[
                Rule::NotNull,
                Rule::DecimalMin("0", false),
                Rule::Digits(11, 4),
            ]),
        ],
        rules: &[Rule::NotEmpty, max(500)],
    }],
    search: &["code", "notes"],
    extra: &[],
    hooks: &TransferHooks,
};

/// The product of each item is stocked and not repeated
async fn check_items(tx: &mut Tx, record: &Record, document: &str) -> ApiResult<()> {
    let product_at = record.spec.children[0]
        .fields
        .iter()
        .position(|f| f.name == "productId")
        .expect("productId");
    let mut seen = HashSet::new();
    for (i, item) in record.children[0].iter().enumerate() {
        let id = item.values[product_at].as_uuid().unwrap_or_default();
        let field = format!("items[{i}].productId");
        match service::product(tx, id).await? {
            None => return Err(Problem::field(field, "Produto não encontrado.").into()),
            Some(product) if !product.controls_stock => {
                return Err(Problem::field(
                    field,
                    format!("{} não controla estoque.", product.sku),
                )
                .into());
            }
            Some(_) => {}
        }
        if !seen.insert(id) {
            return Err(Problem::field(field, format!("Produto repetido na {document}.")).into());
        }
    }
    Ok(())
}

fn value_of(child: &Child, row: &ChildRecord, name: &str) -> Val {
    child
        .fields
        .iter()
        .position(|f| f.name == name)
        .map(|i| row.values[i].clone())
        .unwrap_or(Val::Null)
}

fn set_value(child: &Child, row: &mut ChildRecord, name: &str, value: Val) {
    if let Some(i) = child.fields.iter().position(|f| f.name == name) {
        row.values[i] = value;
    }
}

struct TransferHooks;

#[async_trait]
impl Hooks for TransferHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(existing) = existing {
            document::require_editable(existing, &["draft"])?;
        } else if document::number(tx, record, "stock_transfer").await? {
            record.set("status", Val::Text("draft".into()));
            record.set("completedAt", Val::Null);
        }
        let (from, to) = (record.uuid("fromWarehouseId"), record.uuid("toWarehouseId"));
        service::require_warehouse(tx, from, "fromWarehouseId").await?;
        service::require_warehouse(tx, to, "toWarehouseId").await?;
        if from == to {
            return Err(
                Problem::field("toWarehouseId", "O destino deve ser outro depósito.").into(),
            );
        }
        check_items(tx, record, "transferência").await
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        document::require_editable(record, &["draft"])
    }
}

/// The lines of the items of a transfer
fn transfer_lines(record: &Record) -> Vec<Line> {
    let child = &TRANSFER.children[0];
    record.children[0]
        .iter()
        .map(|row| {
            Line::new(
                value_of(child, row, "productId")
                    .as_uuid()
                    .unwrap_or_default(),
                value_of(child, row, "quantity").as_decimal(),
            )
        })
        .collect()
}

// Moves the stock out of the origin at its average cost and into the destination with that
// cost: draft -> completed
async fn complete(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut transfer) =
        document::begin(&state, &caller, &TRANSFER, &id, TRANSFER_GUARD).await?;
    let status = transfer.text("status").unwrap_or("").to_string();
    if status != "draft" {
        return Err(document::invalid_status(&status, "concluir").into());
    }
    let (from, to) = (
        transfer.uuid("fromWarehouseId"),
        transfer.uuid("toWarehouseId"),
    );
    service::require_warehouse(&mut tx, from, "fromWarehouseId").await?;
    service::require_warehouse(&mut tx, to, "toWarehouseId").await?;
    let lines = transfer_lines(&transfer);
    let source_id = transfer.id();
    let out_source = Source::of("transfer_out", "stock_transfer", source_id);
    let outs = service::move_lines(
        &mut tx,
        from.unwrap_or_default(),
        OUT,
        out_source,
        &lines,
        false,
    )
    .await?;
    // The destination gets the cost the origin had
    let ins: Vec<Line> = lines
        .iter()
        .zip(&outs)
        .map(|(line, out)| Line {
            unit_cost: out.map(|o| o.unit_cost),
            ..line.clone()
        })
        .collect();
    let in_source = Source::of("transfer_in", "stock_transfer", source_id);
    service::move_lines(&mut tx, to.unwrap_or_default(), IN, in_source, &ins, false).await?;
    transfer.set("status", Val::Text("completed".into()));
    transfer.set("completedAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, transfer).await
}

// draft -> cancelled
async fn cancel_transfer(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (tx, existing, mut transfer) =
        document::begin(&state, &caller, &TRANSFER, &id, TRANSFER_GUARD).await?;
    let status = transfer.text("status").unwrap_or("").to_string();
    if status != "draft" {
        return Err(document::invalid_status(&status, "cancelar").into());
    }
    transfer.set("status", Val::Text("cancelled".into()));
    document::finish(&state, &caller, tx, existing, transfer).await
}

pub fn transfer_routes() -> Router<AppState> {
    Router::new()
        .route("/{id}/complete", post(complete))
        .route("/{id}/cancel", post(cancel_transfer))
        .merge(resource::routes(&TRANSFER))
}

/// Inventory count of a warehouse: open, counting (after the snapshot of the balances), then
/// closed (adjusts the differences) or cancelled
pub static INVENTORY: Spec = Spec {
    entity: "InventoryCount",
    table: "inventory_count",
    permission: "inventory",
    trash_permission: None,
    guard: Some(INVENTORY_GUARD),
    fields: &[
        field("number", "number", Kind::BigInt).mode(Mode::ReadOnly),
        // INV-000001
        field("code", "code", Kind::Text).mode(Mode::ReadOnly),
        field("warehouseId", "warehouse_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // full: every product with stock control; category: those of categoryId and below;
        // selected: the items given
        field("scope", "scope", Kind::Text)
            .rules(&[Rule::NotNull, Rule::Pattern("full|category|selected", None)])
            .or(Default::Text("full")),
        field("categoryId", "category_id", Kind::Uuid),
        // open, counting, closed or cancelled
        field("status", "status", Kind::Text)
            .mode(Mode::ReadOnly)
            .or(Default::Text("open")),
        field("startedAt", "started_at", Kind::Instant).mode(Mode::ReadOnly),
        field("closedAt", "closed_at", Kind::Instant).mode(Mode::ReadOnly),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
    ],
    // Expected when the count starts, counted by PUT /items
    children: &[Child {
        name: "items",
        table: "inventory_count_item",
        parent_column: "inventory_count_id",
        order: "id",
        fields: &[
            field("productId", "product_id", Kind::Uuid).rules(&[Rule::NotNull]),
            // Snapshot of the balance when the count started
            field("expectedQuantity", "expected_quantity", Kind::Decimal(4)).mode(Mode::ReadOnly),
            field("countedQuantity", "counted_quantity", Kind::Decimal(4)).mode(Mode::ReadOnly),
            field("countedBy", "counted_by", Kind::Uuid).mode(Mode::ReadOnly),
            field("countedAt", "counted_at", Kind::Instant).mode(Mode::ReadOnly),
        ],
        rules: &[max(20000)],
    }],
    search: &["code", "notes"],
    extra: &[],
    hooks: &InventoryHooks,
};

struct InventoryHooks;

#[async_trait]
impl Hooks for InventoryHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(existing) = existing {
            document::require_editable(existing, &["open"])?;
        } else if document::number(tx, record, "inventory_count").await? {
            record.set("status", Val::Text("open".into()));
            record.set("startedAt", Val::Null);
            record.set("closedAt", Val::Null);
        }
        // Nothing is counted before the count starts
        let child = &INVENTORY.children[0];
        for row in record.children[0].iter_mut() {
            for name in [
                "expectedQuantity",
                "countedQuantity",
                "countedBy",
                "countedAt",
            ] {
                set_value(child, row, name, Val::Null);
            }
        }
        service::require_warehouse(tx, record.uuid("warehouseId"), "warehouseId").await?;
        let scope = record.text("scope").unwrap_or("").to_string();
        if scope == "category" {
            let found = match record.uuid("categoryId") {
                Some(category) => resource::exists(tx.db(), &CATEGORY, category).await?,
                None => false,
            };
            if !found {
                return Err(
                    Problem::field("categoryId", "Informe uma categoria existente.").into(),
                );
            }
        }
        let selected = scope == "selected";
        if selected == record.children[0].is_empty() {
            let message = if selected {
                "Informe os produtos da contagem."
            } else {
                "Os itens vêm dos saldos ao iniciar a contagem."
            };
            return Err(Problem::field("items", message).into());
        }
        check_items(tx, record, "contagem").await
    }

    async fn before_delete(&self, _: &mut Tx, record: &Record) -> ApiResult<()> {
        document::require_editable(record, &["open"])
    }

    // difference = counted - expected; null while not counted
    async fn present(
        &self,
        _: &AppState,
        _: &Caller,
        _: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        if let Some(Value::Array(items)) = view.get_mut("items") {
            for item in items.iter_mut().filter_map(Value::as_object_mut) {
                let read = |name: &str| {
                    item.get(name)
                        .and_then(Value::as_str)
                        .and_then(|t| t.parse::<Decimal>().ok())
                };
                let difference = match (read("countedQuantity"), read("expectedQuantity")) {
                    (Some(counted), Some(expected)) => json!(decimal(&(counted - expected), 4)),
                    _ => Value::Null,
                };
                item.insert("difference".into(), difference);
            }
        }
        Ok(())
    }
}

/// Quantity of each product in the warehouse
async fn warehouse_balances(tx: &mut Tx, warehouse: Uuid) -> ApiResult<HashMap<Uuid, Decimal>> {
    let rows: Vec<(Uuid, Decimal)> = stock_balance::Entity::find()
        .select_only()
        .columns([
            stock_balance::Column::ProductId,
            stock_balance::Column::Quantity,
        ])
        .filter(stock_balance::Column::WarehouseId.eq(warehouse))
        .into_tuple()
        .all(tx.db())
        .await?;
    Ok(rows.into_iter().collect())
}

fn zero() -> Decimal {
    service::scale(Decimal::ZERO, 4)
}

// Snapshot of the balances: open -> counting
async fn start(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut count) =
        document::begin(&state, &caller, &INVENTORY, &id, INVENTORY_GUARD).await?;
    let status = count.text("status").unwrap_or("").to_string();
    if status != "open" {
        return Err(document::invalid_status(&status, "iniciar").into());
    }
    let warehouse = count.uuid("warehouseId");
    service::require_warehouse(&mut tx, warehouse, "warehouseId").await?;
    let child = &INVENTORY.children[0];
    let products: Vec<Uuid> = match count.text("scope") {
        Some("selected") => count.children[0]
            .iter()
            .filter_map(|row| value_of(child, row, "productId").as_uuid())
            .collect(),
        scope => {
            let mut query = product::Entity::find()
                .select_only()
                .column(product::Column::Id)
                .filter(product::Column::ControlsStock.eq(true))
                .filter(product::Column::Active.eq(true));
            if scope == Some("category") {
                query = query.filter(catalog::in_subcategories(
                    product::Column::CategoryId,
                    count.uuid("categoryId").unwrap_or_default(),
                ));
            }
            query
                .order_by_asc(product::Column::Name)
                .into_tuple()
                .all(tx.db())
                .await?
        }
    };
    let balances = warehouse_balances(&mut tx, warehouse.unwrap_or_default()).await?;
    let mut items = vec![];
    for product in products {
        let mut item = count.children[0]
            .iter()
            .find(|row| value_of(child, row, "productId").as_uuid() == Some(product))
            .cloned()
            .unwrap_or_else(|| ChildRecord {
                id: None,
                values: child.fields.iter().map(|f| f.default_value()).collect(),
            });
        set_value(child, &mut item, "productId", Val::Uuid(product));
        let expected = balances.get(&product).copied().unwrap_or_else(zero);
        set_value(child, &mut item, "expectedQuantity", Val::Decimal(expected));
        items.push(item);
    }
    count.children[0] = items;
    count.set("status", Val::Text("counting".into()));
    count.set("startedAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, count).await
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct CountLine {
    product_id: Option<Uuid>,
    counted_quantity: Option<Decimal>,
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct Counts {
    items: Option<Vec<Option<CountLine>>>,
}

impl Counts {
    fn check(&self) -> ApiResult<()> {
        let mut errors = Errors::new();
        if self.items.as_ref().is_none_or(Vec::is_empty) {
            errors.add("items", "não deve estar vazio");
        }
        for (i, line) in self.items.iter().flatten().enumerate() {
            let Some(line) = line else {
                errors.add(format!("items[{i}]"), "não deve ser nulo");
                continue;
            };
            if line.product_id.is_none() {
                errors.add(format!("items[{i}].productId"), "não deve ser nulo");
            }
            let counted = line.counted_quantity.map(Val::Decimal).unwrap_or(Val::Null);
            let rules = [Rule::NotNull, Rule::DecimalMin("0", true)];
            validation::check(
                &mut errors,
                &format!("items[{i}].countedQuantity"),
                &counted,
                &rules,
            );
        }
        Ok(errors.check()?)
    }
}

// Records the counts; a product out of the snapshot (found on the shelf) joins the count
// with its current balance
async fn count_items(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let counts: Counts = body.parse("counts")?;
    counts.check()?;
    let (mut tx, existing, mut count) =
        document::begin(&state, &caller, &INVENTORY, &id, INVENTORY_GUARD).await?;
    let status = count.text("status").unwrap_or("").to_string();
    if status != "counting" {
        return Err(document::invalid_status(&status, "contar").into());
    }
    let child = &INVENTORY.children[0];
    let warehouse = count.uuid("warehouseId").unwrap_or_default();
    for (i, line) in counts.items.iter().flatten().flatten().enumerate() {
        let product = line.product_id.unwrap_or_default();
        let position = count.children[0]
            .iter()
            .position(|row| value_of(child, row, "productId").as_uuid() == Some(product));
        let position = match position {
            Some(position) => position,
            None => {
                let field = format!("items[{i}].productId");
                let found = service::product(&mut tx, product).await?;
                match &found {
                    None => return Err(Problem::field(field, "Produto não encontrado.").into()),
                    Some(p) if !p.controls_stock => {
                        return Err(Problem::field(
                            field,
                            format!("{} não controla estoque.", p.sku),
                        )
                        .into());
                    }
                    Some(_) => {}
                }
                let balances = warehouse_balances(&mut tx, warehouse).await?;
                let mut item = ChildRecord {
                    id: Some(crate::core::ids::new_id()),
                    values: child.fields.iter().map(|f| f.default_value()).collect(),
                };
                set_value(child, &mut item, "productId", Val::Uuid(product));
                let expected = balances.get(&product).copied().unwrap_or_else(zero);
                set_value(child, &mut item, "expectedQuantity", Val::Decimal(expected));
                count.children[0].push(item);
                count.children[0].len() - 1
            }
        };
        let item = &mut count.children[0][position];
        set_value(
            child,
            item,
            "countedQuantity",
            line.counted_quantity.map(Val::Decimal).unwrap_or(Val::Null),
        );
        set_value(child, item, "countedBy", Val::Uuid(caller.user_id));
        set_value(child, item, "countedAt", Val::Instant(tx.now));
    }
    document::finish(&state, &caller, tx, existing, count).await
}

// Adjusts the differences: counting -> closed; items not counted are left as they are
async fn close(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (mut tx, existing, mut count) =
        document::begin(&state, &caller, &INVENTORY, &id, INVENTORY_GUARD).await?;
    let status = count.text("status").unwrap_or("").to_string();
    if status != "counting" {
        return Err(document::invalid_status(&status, "fechar").into());
    }
    let child = &INVENTORY.children[0];
    let (mut ins, mut outs) = (vec![], vec![]);
    for row in &count.children[0] {
        let counted = value_of(child, row, "countedQuantity").as_decimal();
        let expected = value_of(child, row, "expectedQuantity").as_decimal();
        let (Some(counted), Some(expected)) = (counted, expected) else {
            continue;
        };
        let difference = counted - expected;
        if difference.is_zero() {
            continue;
        }
        let line = Line::new(
            value_of(child, row, "productId")
                .as_uuid()
                .unwrap_or_default(),
            Some(difference.abs()),
        );
        if difference > Decimal::ZERO {
            ins.push(line)
        } else {
            outs.push(line)
        }
    }
    let source = Source::of("inventory", "inventory_count", count.id());
    let warehouse = count.uuid("warehouseId").unwrap_or_default();
    // The count is the truth: it may take the balance below zero
    service::move_lines(&mut tx, warehouse, IN, source, &ins, true).await?;
    service::move_lines(&mut tx, warehouse, OUT, source, &outs, true).await?;
    count.set("status", Val::Text("closed".into()));
    count.set("closedAt", Val::Instant(tx.now));
    document::finish(&state, &caller, tx, existing, count).await
}

// open or counting -> cancelled
async fn cancel_count(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let (tx, existing, mut count) =
        document::begin(&state, &caller, &INVENTORY, &id, INVENTORY_GUARD).await?;
    let status = count.text("status").unwrap_or("").to_string();
    if status != "open" && status != "counting" {
        return Err(document::invalid_status(&status, "cancelar").into());
    }
    count.set("status", Val::Text("cancelled".into()));
    document::finish(&state, &caller, tx, existing, count).await
}

pub fn inventory_routes() -> Router<AppState> {
    let counts = Router::new()
        .route("/{id}/start", post(start))
        .route("/{id}/items", put(count_items))
        .route("/{id}/close", post(close))
        .route("/{id}/cancel", post(cancel_count))
        .merge(resource::routes(&INVENTORY));
    Router::new().nest("/v1/inventory-counts", counts)
}
