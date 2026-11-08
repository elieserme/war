//! Transfers between warehouses and inventory counts (04 §6, §11.2): documents with a number
//! and a status, each guarded by one permission for every action (stock.transfer,
//! stock.inventory)

use std::collections::{HashMap, HashSet};

use entity::{inventory_count, inventory_count_item, stock_transfer, stock_transfer_item};
use rust_decimal::Decimal;
use sea_orm::ActiveValue::Set;
use sea_orm::{ActiveModelTrait, ColumnTrait, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait, IntoActiveModel, QueryFilter, QueryOrder};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::categories::Categories;
use crate::clock::{self, Instant};
use crate::crud::{self, Actor, Child, Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::json::scaled;
use crate::rules;
use crate::stock::{self, Errors, IN, Line, OUT, Source, stmt};

const TRANSFER_GUARD: &str = "stock.transfer";
const INVENTORY_GUARD: &str = "stock.inventory";

/// What a document keeps that its body does not carry: set on create, kept on a PUT, taken
/// from the snapshot on a restore
#[derive(Debug, Default, Clone)]
pub struct Kept {
    pub number: Option<i64>,
    pub code: Option<String>,
    pub status: Option<String>,
    pub at: [Option<Instant>; 2],
}

impl Kept {
    pub(crate) fn of(snapshot: &serde_json::Value, at: [&str; 2]) -> Self {
        let instant = |name: &str| snapshot[name].as_str().and_then(|t| chrono::DateTime::parse_from_rfc3339(t).ok());
        Kept {
            number: snapshot["number"].as_i64(),
            code: snapshot["code"].as_str().map(str::to_string),
            status: snapshot["status"].as_str().map(str::to_string),
            at: [instant(at[0]), instant(at[1])],
        }
    }

    /// A new document takes the next number of its sequence, in its first status; a restored
    /// one keeps them
    pub(crate) async fn number(&mut self, tx: &Tx<'_>, key: &str, status: &str) -> Result<()> {
        if self.number.is_some() {
            return Ok(());
        }
        let (number, code) = crud::next_number(tx, key).await?;
        *self = Kept { number: Some(number), code: Some(code), status: Some(status.into()), at: [None, None] };
        Ok(())
    }
}

fn check_quantity(v: &Decimal) -> std::result::Result<(), ValidationError> {
    stock::above_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_scope(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "full|category|selected")
}
fn not_empty_500<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    if list.is_empty() {
        return Err(rules::error("not_empty", rules::EMPTY));
    }
    rules::at_most(list, 500)
}
fn at_most_20000<T>(list: &[T]) -> std::result::Result<(), ValidationError> {
    rules::at_most(list, 20000)
}

/// 422 unless the product of each item is stocked and not repeated
async fn check_items(tx: &Tx<'_>, products: &[Option<Uuid>], document: &str) -> Result<()> {
    let mut seen = HashSet::new();
    for (i, id) in products.iter().enumerate() {
        let field = format!("items[{i}].productId");
        let Some(product) = stock::product(tx, id.unwrap_or_default()).await? else {
            return Err(Error::invalid(&field, "Produto não encontrado."));
        };
        if !product.controls_stock {
            return Err(Error::invalid(&field, format!("{} não controla estoque.", product.sku)));
        }
        if !seen.insert(product.id) {
            return Err(Error::invalid(&field, format!("Produto repetido na {document}.")));
        }
    }
    Ok(())
}

// ---- Transfers ----

pub struct Transfers;
pub struct TransferItems;

#[derive(Debug, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = StockTransferItemBody)]
#[serde(rename_all = "camelCase")]
pub struct TransferItemBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_quantity"))]
    pub quantity: Option<Decimal>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = StockTransferItem)]
#[serde(rename_all = "camelCase")]
pub struct TransferItemView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub quantity: String,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = StockTransferBody)]
#[serde(rename_all = "camelCase")]
pub struct TransferBody {
    #[validate(required(message = "não deve ser nulo"))]
    pub from_warehouse_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub to_warehouse_id: Option<Uuid>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    #[validate(custom(function = "not_empty_500"), nested)]
    #[serde(default)]
    pub items: Vec<TransferItemBody>,
    #[serde(skip)]
    pub kept: Kept,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = StockTransfer)]
#[serde(rename_all = "camelCase")]
pub struct TransferView {
    pub id: Uuid,
    pub number: i64,
    /// TRF-000001
    pub code: String,
    pub from_warehouse_id: Uuid,
    pub to_warehouse_id: Uuid,
    /// draft, completed or cancelled
    pub status: String,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub completed_at: Option<Instant>,
    pub notes: Option<String>,
    pub items: Vec<TransferItemView>,
}

impl Child for TransferItems {
    type Entity = stock_transfer_item::Entity;
    type Model = stock_transfer_item::Model;
    type Active = stock_transfer_item::ActiveModel;
    type Body = TransferItemBody;
    type View = TransferItemView;
    const PARENT: &'static str = "transfer_id";

    fn id(b: &TransferItemBody) -> Option<Uuid> {
        b.id
    }
    fn fill(b: &TransferItemBody, a: &mut stock_transfer_item::ActiveModel) {
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.quantity = Set(stock::scale(b.quantity.unwrap_or_default(), 4));
    }
    fn view(m: &stock_transfer_item::Model) -> TransferItemView {
        TransferItemView { id: m.id, product_id: m.product_id, quantity: scaled(m.quantity, 4) }
    }
}

impl Resource for Transfers {
    type Entity = stock_transfer::Entity;
    type Model = stock_transfer::Model;
    type Active = stock_transfer::ActiveModel;
    type Body = TransferBody;
    type View = TransferView;

    const ENTITY: &'static str = "StockTransfer";
    const PERMISSION: &'static str = "stock";
    const GUARD: Option<&'static str> = Some(TRANSFER_GUARD);
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("fromWarehouseId", "from_warehouse_id", Kind::Uuid, false),
        col("toWarehouseId", "to_warehouse_id", Kind::Uuid, false),
        col("status", "status", Kind::Text, false),
        col("completedAt", "completed_at", Kind::Instant, true),
        col("notes", "notes", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "notes"];

    fn view(m: &stock_transfer::Model) -> TransferView {
        TransferView {
            id: m.id, number: m.number, code: m.code.clone(), from_warehouse_id: m.from_warehouse_id, to_warehouse_id: m.to_warehouse_id,
            status: m.status.clone(), completed_at: m.completed_at, notes: m.notes.clone(), items: Vec::new(),
        }
    }

    fn restore(b: &mut TransferBody, snapshot: &serde_json::Value) {
        b.kept = Kept::of(snapshot, ["completedAt", "completedAt"]);
    }

    fn fill(b: &TransferBody, a: &mut stock_transfer::ActiveModel, existing: Option<&stock_transfer::Model>) {
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.completed_at = Set(e.completed_at);
            }
            None => {
                a.number = Set(b.kept.number.unwrap_or_default());
                a.code = Set(b.kept.code.clone().unwrap_or_default());
                a.status = Set(b.kept.status.clone().unwrap_or_else(|| "draft".into()));
                a.completed_at = Set(b.kept.at[0]);
            }
        }
        a.from_warehouse_id = Set(b.from_warehouse_id.unwrap_or_default());
        a.to_warehouse_id = Set(b.to_warehouse_id.unwrap_or_default());
        a.notes = Set(b.notes.clone());
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut TransferBody, existing: Option<&stock_transfer::Model>) -> Result<()> {
        match existing {
            Some(e) => crud::require_editable(&e.status, &["draft"])?,
            None => b.kept.number(tx, "stock_transfer", "draft").await?,
        }
        stock::require_warehouse(tx, b.from_warehouse_id, "fromWarehouseId").await?;
        stock::require_warehouse(tx, b.to_warehouse_id, "toWarehouseId").await?;
        if b.from_warehouse_id == b.to_warehouse_id {
            return Err(Error::invalid("toWarehouseId", "O destino deve ser outro depósito."));
        }
        let products: Vec<Option<Uuid>> = b.items.iter().map(|i| i.product_id).collect();
        check_items(tx, &products, "transferência").await
    }

    async fn before_delete(_: &mut Tx<'_>, m: &stock_transfer::Model) -> Result<()> {
        crud::require_editable(&m.status, &["draft"])
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [TransferView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<TransferItems>(txn, tenant, &ids).await?;
        for v in views {
            v.items = items.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &TransferBody) -> Result<()> {
        crud::sync_children::<TransferItems>(tx, parent, &b.items).await
    }
}

async fn transfer_items(tx: &Tx<'_>, id: Uuid) -> Result<Vec<stock_transfer_item::Model>> {
    Ok(stock_transfer_item::Entity::find()
        .filter(stock_transfer_item::Column::TenantId.eq(tx.tenant()))
        .filter(stock_transfer_item::Column::TransferId.eq(id))
        .order_by_asc(stock_transfer_item::Column::Id)
        .all(&tx.txn)
        .await?)
}

/// Moves the stock out of the origin at its average cost and into the destination with that
/// cost: draft → completed
pub async fn complete_transfer(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<TransferView> {
    crud::act::<Transfers>(db, actor, TRANSFER_GUARD, id, async |tx, transfer| {
        if transfer.status != "draft" {
            return Err(crud::invalid_status(&transfer.status, "concluir"));
        }
        stock::require_warehouse(tx, Some(transfer.from_warehouse_id), "fromWarehouseId").await?;
        stock::require_warehouse(tx, Some(transfer.to_warehouse_id), "toWarehouseId").await?;
        let lines: Vec<Line> = transfer_items(tx, id).await?.iter().map(|i| Line::new(i.product_id, Some(i.quantity))).collect();
        let outs = stock::move_lines(tx, transfer.from_warehouse_id, OUT, &Source::of("transfer_out", "stock_transfer", id), &lines, false).await?;
        // The destination gets the cost the origin had
        let ins: Vec<Line> = lines
            .iter()
            .zip(&outs)
            .map(|(line, out)| Line { unit_cost: out.as_ref().map(|o| o.unit_cost), ..line.clone() })
            .collect();
        stock::move_lines(tx, transfer.to_warehouse_id, IN, &Source::of("transfer_in", "stock_transfer", id), &ins, false).await?;
        let mut active = transfer.clone().into_active_model();
        active.status = Set("completed".into());
        active.completed_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

pub async fn cancel_transfer(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<TransferView> {
    crud::act::<Transfers>(db, actor, TRANSFER_GUARD, id, async |_, transfer| {
        if transfer.status != "draft" {
            return Err(crud::invalid_status(&transfer.status, "cancelar"));
        }
        let mut active = transfer.clone().into_active_model();
        active.status = Set("cancelled".into());
        Ok(active)
    })
    .await
}

// ---- Inventory counts ----

pub struct Inventories;
pub struct InventoryItems;

#[derive(Debug, Deserialize, Serialize, Validate, utoipa::ToSchema)]
#[schema(as = InventoryCountItemBody)]
#[serde(rename_all = "camelCase")]
pub struct InventoryItemBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub product_id: Option<Uuid>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = InventoryCountItem)]
#[serde(rename_all = "camelCase")]
pub struct InventoryItemView {
    pub id: Uuid,
    pub product_id: Uuid,
    /// Snapshot of the balance when the count started
    pub expected_quantity: Option<String>,
    pub counted_quantity: Option<String>,
    pub counted_by: Option<Uuid>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub counted_at: Option<Instant>,
    /// counted - expected; null while not counted
    pub difference: Option<String>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = InventoryCountBody)]
#[serde(rename_all = "camelCase")]
pub struct InventoryBody {
    #[validate(required(message = "não deve ser nulo"))]
    pub warehouse_id: Option<Uuid>,
    /// full: every product with stock control; category: those of categoryId and below;
    /// selected: the items given
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_scope"))]
    pub scope: Option<String>,
    pub category_id: Option<Uuid>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub notes: Option<String>,
    /// Expected when the count starts, counted by PUT /items
    #[validate(custom(function = "at_most_20000"), nested)]
    #[serde(default)]
    pub items: Vec<InventoryItemBody>,
    #[serde(skip)]
    pub kept: Kept,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = InventoryCount)]
#[serde(rename_all = "camelCase")]
pub struct InventoryView {
    pub id: Uuid,
    pub number: i64,
    /// INV-000001
    pub code: String,
    pub warehouse_id: Uuid,
    pub scope: String,
    pub category_id: Option<Uuid>,
    /// open, counting, closed or cancelled
    pub status: String,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub started_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub closed_at: Option<Instant>,
    pub notes: Option<String>,
    pub items: Vec<InventoryItemView>,
}

impl Child for InventoryItems {
    type Entity = inventory_count_item::Entity;
    type Model = inventory_count_item::Model;
    type Active = inventory_count_item::ActiveModel;
    type Body = InventoryItemBody;
    type View = InventoryItemView;
    const PARENT: &'static str = "inventory_count_id";

    fn id(b: &InventoryItemBody) -> Option<Uuid> {
        b.id
    }
    /// Nothing is counted before the count starts
    fn fill(b: &InventoryItemBody, a: &mut inventory_count_item::ActiveModel) {
        a.product_id = Set(b.product_id.unwrap_or_default());
        a.expected_quantity = Set(None);
        a.counted_quantity = Set(None);
        a.counted_by = Set(None);
        a.counted_at = Set(None);
    }
    fn view(m: &inventory_count_item::Model) -> InventoryItemView {
        let difference = match (m.counted_quantity, m.expected_quantity) {
            (Some(c), Some(e)) => Some(scaled(c - e, 4)),
            _ => None,
        };
        InventoryItemView {
            id: m.id, product_id: m.product_id, expected_quantity: m.expected_quantity.map(|d| scaled(d, 4)),
            counted_quantity: m.counted_quantity.map(|d| scaled(d, 4)), counted_by: m.counted_by, counted_at: m.counted_at, difference,
        }
    }
}

impl Resource for Inventories {
    type Entity = inventory_count::Entity;
    type Model = inventory_count::Model;
    type Active = inventory_count::ActiveModel;
    type Body = InventoryBody;
    type View = InventoryView;

    const ENTITY: &'static str = "InventoryCount";
    const PERMISSION: &'static str = "inventory";
    const GUARD: Option<&'static str> = Some(INVENTORY_GUARD);
    const COLUMNS: &'static [Column] = &[
        col("number", "number", Kind::Int, false),
        col("code", "code", Kind::Text, false),
        col("warehouseId", "warehouse_id", Kind::Uuid, false),
        col("scope", "scope", Kind::Text, false),
        col("categoryId", "category_id", Kind::Uuid, true),
        col("status", "status", Kind::Text, false),
        col("startedAt", "started_at", Kind::Instant, true),
        col("closedAt", "closed_at", Kind::Instant, true),
        col("notes", "notes", Kind::Text, true),
    ];
    const SEARCH: &'static [&'static str] = &["code", "notes"];

    fn view(m: &inventory_count::Model) -> InventoryView {
        InventoryView {
            id: m.id, number: m.number, code: m.code.clone(), warehouse_id: m.warehouse_id, scope: m.scope.clone(),
            category_id: m.category_id, status: m.status.clone(), started_at: m.started_at, closed_at: m.closed_at,
            notes: m.notes.clone(), items: Vec::new(),
        }
    }

    fn normalize(b: &mut InventoryBody) {
        b.scope.get_or_insert_with(|| "full".into());
    }

    fn restore(b: &mut InventoryBody, snapshot: &serde_json::Value) {
        b.kept = Kept::of(snapshot, ["startedAt", "closedAt"]);
    }

    fn fill(b: &InventoryBody, a: &mut inventory_count::ActiveModel, existing: Option<&inventory_count::Model>) {
        match existing {
            Some(e) => {
                a.number = Set(e.number);
                a.code = Set(e.code.clone());
                a.status = Set(e.status.clone());
                a.started_at = Set(e.started_at);
                a.closed_at = Set(e.closed_at);
            }
            None => {
                a.number = Set(b.kept.number.unwrap_or_default());
                a.code = Set(b.kept.code.clone().unwrap_or_default());
                a.status = Set(b.kept.status.clone().unwrap_or_else(|| "open".into()));
                a.started_at = Set(b.kept.at[0]);
                a.closed_at = Set(b.kept.at[1]);
            }
        }
        a.warehouse_id = Set(b.warehouse_id.unwrap_or_default());
        a.scope = Set(b.scope.clone().unwrap_or_default());
        a.category_id = Set(b.category_id);
        a.notes = Set(b.notes.clone());
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut InventoryBody, existing: Option<&inventory_count::Model>) -> Result<()> {
        match existing {
            Some(e) => crud::require_editable(&e.status, &["open"])?,
            None => b.kept.number(tx, "inventory_count", "open").await?,
        }
        stock::require_warehouse(tx, b.warehouse_id, "warehouseId").await?;
        let scope = b.scope.as_deref().unwrap_or_default();
        if scope == "category" {
            let found = match b.category_id {
                Some(c) => crud::exists::<Categories>(&tx.txn, tx.tenant(), c).await?,
                None => false,
            };
            if !found {
                return Err(Error::invalid("categoryId", "Informe uma categoria existente."));
            }
        }
        let selected = scope == "selected";
        if selected == b.items.is_empty() {
            let message = if selected { "Informe os produtos da contagem." } else { "Os itens vêm dos saldos ao iniciar a contagem." };
            return Err(Error::invalid("items", message));
        }
        let products: Vec<Option<Uuid>> = b.items.iter().map(|i| i.product_id).collect();
        check_items(tx, &products, "contagem").await
    }

    async fn before_delete(_: &mut Tx<'_>, m: &inventory_count::Model) -> Result<()> {
        crud::require_editable(&m.status, &["open"])
    }

    async fn load_children(txn: &DatabaseTransaction, tenant: &str, views: &mut [InventoryView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut items = crud::children_of::<InventoryItems>(txn, tenant, &ids).await?;
        for v in views {
            v.items = items.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, b: &InventoryBody) -> Result<()> {
        crud::sync_children::<InventoryItems>(tx, parent, &b.items).await
    }
}

async fn count_items(tx: &Tx<'_>, id: Uuid) -> Result<Vec<inventory_count_item::Model>> {
    Ok(inventory_count_item::Entity::find()
        .filter(inventory_count_item::Column::TenantId.eq(tx.tenant()))
        .filter(inventory_count_item::Column::InventoryCountId.eq(id))
        .order_by_asc(inventory_count_item::Column::Id)
        .all(&tx.txn)
        .await?)
}

/// The quantity of each product in the warehouse
async fn warehouse_balances(tx: &Tx<'_>, warehouse: Uuid) -> Result<HashMap<Uuid, Decimal>> {
    #[derive(sea_orm::FromQueryResult)]
    struct Row {
        product_id: Uuid,
        quantity: Decimal,
    }
    let rows = <Row as sea_orm::FromQueryResult>::find_by_statement(stmt(
        "select product_id, quantity from stock_balance where tenant_id = $1 and warehouse_id = $2",
        vec![tx.tenant().into(), warehouse.into()],
    ))
    .all(&tx.txn)
    .await?;
    Ok(rows.into_iter().map(|r| (r.product_id, r.quantity)).collect())
}

fn expected_of(balances: &HashMap<Uuid, Decimal>, product: Uuid) -> Decimal {
    balances.get(&product).copied().unwrap_or_else(|| Decimal::new(0, 4))
}

/// A new item of the count, with its expected quantity
async fn add_item(tx: &Tx<'_>, count: Uuid, product: Uuid, expected: Decimal) -> Result<inventory_count_item::Model> {
    let mut active = inventory_count_item::ActiveModel {
        tenant_id: Set(tx.tenant().to_string()),
        id: Set(Uuid::now_v7()),
        inventory_count_id: Set(count),
        product_id: Set(product),
        expected_quantity: Set(Some(expected)),
        counted_quantity: Set(None),
        counted_by: Set(None),
        counted_at: Set(None),
        ..Default::default()
    };
    crud::stamp(&mut active, true, tx.actor);
    Ok(active.insert(&tx.txn).await?)
}

async fn update_item(tx: &Tx<'_>, item: &inventory_count_item::Model, change: impl FnOnce(&mut inventory_count_item::ActiveModel)) -> Result<()> {
    let mut active = item.clone().into_active_model();
    change(&mut active);
    crud::stamp(&mut active, false, tx.actor);
    active.update(&tx.txn).await?;
    Ok(())
}

/// Takes the snapshot of the balances: open → counting
pub async fn start_count(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<InventoryView> {
    crud::act::<Inventories>(db, actor, INVENTORY_GUARD, id, async |tx, count| {
        if count.status != "open" {
            return Err(crud::invalid_status(&count.status, "iniciar"));
        }
        stock::require_warehouse(tx, Some(count.warehouse_id), "warehouseId").await?;
        let items = count_items(tx, id).await?;
        let products: Vec<Uuid> = if count.scope == "selected" {
            items.iter().map(|i| i.product_id).collect()
        } else {
            let mut sql = "select id from product where tenant_id = $1 and controls_stock and active".to_string();
            let mut values: Vec<sea_orm::Value> = vec![tx.tenant().into()];
            if count.scope == "category" {
                sql.push_str(" and category_id in (with recursive tree (id) as (select id from product_category where id = $2 \
                    union select c.id from product_category c join tree t on c.parent_id = t.id) select id from tree)");
                values.push(count.category_id.unwrap_or_default().into());
            }
            sql.push_str(" order by name");
            let rows = tx.txn.query_all_raw(stmt(&sql, values)).await?;
            rows.iter().map(|r| r.try_get_by_index::<Uuid>(0)).collect::<std::result::Result<_, _>>()?
        };
        let balances = warehouse_balances(tx, count.warehouse_id).await?;
        let wanted: HashSet<Uuid> = products.iter().copied().collect();
        for item in items.iter().filter(|i| !wanted.contains(&i.product_id)) {
            inventory_count_item::Entity::delete_many()
                .filter(inventory_count_item::Column::TenantId.eq(tx.tenant()))
                .filter(inventory_count_item::Column::Id.eq(item.id))
                .exec(&tx.txn)
                .await?;
        }
        for product in products {
            let expected = expected_of(&balances, product);
            match items.iter().find(|i| i.product_id == product) {
                Some(item) => update_item(tx, item, |a| a.expected_quantity = Set(Some(expected))).await?,
                None => {
                    add_item(tx, id, product, expected).await?;
                }
            }
        }
        let mut active = count.clone().into_active_model();
        active.status = Set("counting".into());
        active.started_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

#[derive(Debug, Deserialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CountLine {
    pub product_id: Option<Uuid>,
    pub counted_quantity: Option<Decimal>,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct Counts {
    pub items: Option<Vec<Option<CountLine>>>,
}

impl Counts {
    fn check(&self) -> Result<()> {
        let mut errs = Errors::default();
        if self.items.as_ref().is_none_or(Vec::is_empty) {
            errs.add("items", rules::EMPTY);
        }
        for (i, line) in self.items.iter().flatten().enumerate() {
            let path = format!("items[{i}]");
            let Some(line) = line else {
                errs.add(path, rules::NULL);
                continue;
            };
            if line.product_id.is_none() {
                errs.add(format!("{path}.productId"), rules::NULL);
            }
            match &line.counted_quantity {
                None => errs.add(format!("{path}.countedQuantity"), rules::NULL),
                Some(q) => errs.rule(format!("{path}.countedQuantity"), stock::at_least_zero(q)),
            }
        }
        errs.check()
    }
}

/// Records the counts; a product out of the snapshot (found on the shelf) joins the count
/// with its current balance
pub async fn count(db: &DatabaseConnection, actor: &Actor, id: Uuid, counts: Counts) -> Result<InventoryView> {
    counts.check()?;
    let lines: Vec<CountLine> = counts.items.unwrap_or_default().into_iter().flatten().collect();
    crud::act::<Inventories>(db, actor, INVENTORY_GUARD, id, async |tx, count| {
        if count.status != "counting" {
            return Err(crud::invalid_status(&count.status, "contar"));
        }
        let now = clock::now();
        let user = tx.actor.user;
        for (i, line) in lines.iter().enumerate() {
            let product = line.product_id.unwrap_or_default();
            let items = count_items(tx, id).await?;
            let item = match items.into_iter().find(|it| it.product_id == product) {
                Some(item) => item,
                None => {
                    let field = format!("items[{i}].productId");
                    let Some(found) = stock::product(tx, product).await? else {
                        return Err(Error::invalid(&field, "Produto não encontrado."));
                    };
                    if !found.controls_stock {
                        return Err(Error::invalid(&field, format!("{} não controla estoque.", found.sku)));
                    }
                    let balances = warehouse_balances(tx, count.warehouse_id).await?;
                    add_item(tx, id, product, expected_of(&balances, product)).await?
                }
            };
            let counted = stock::scale(line.counted_quantity.unwrap_or_default(), 4);
            update_item(tx, &item, |a| {
                a.counted_quantity = Set(Some(counted));
                a.counted_by = Set(Some(user));
                a.counted_at = Set(Some(now));
            })
            .await?;
        }
        Ok(count.clone().into_active_model())
    })
    .await
}

/// Adjusts the differences: counting → closed; items not counted are left as they are
pub async fn close_count(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<InventoryView> {
    crud::act::<Inventories>(db, actor, INVENTORY_GUARD, id, async |tx, count| {
        if count.status != "counting" {
            return Err(crud::invalid_status(&count.status, "fechar"));
        }
        let (mut ins, mut outs) = (Vec::new(), Vec::new());
        for item in count_items(tx, id).await? {
            let (Some(counted), Some(expected)) = (item.counted_quantity, item.expected_quantity) else { continue };
            let difference = counted - expected;
            if difference.is_zero() {
                continue;
            }
            let line = Line::new(item.product_id, Some(difference.abs()));
            if difference > Decimal::ZERO { ins.push(line) } else { outs.push(line) }
        }
        let source = Source::of("inventory", "inventory_count", id);
        // The count is the truth: it may take the balance below zero
        stock::move_lines(tx, count.warehouse_id, IN, &source, &ins, true).await?;
        stock::move_lines(tx, count.warehouse_id, OUT, &source, &outs, true).await?;
        let mut active = count.clone().into_active_model();
        active.status = Set("closed".into());
        active.closed_at = Set(Some(clock::now()));
        Ok(active)
    })
    .await
}

/// open or counting → cancelled
pub async fn cancel_count(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<InventoryView> {
    crud::act::<Inventories>(db, actor, INVENTORY_GUARD, id, async |_, count| {
        if count.status != "open" && count.status != "counting" {
            return Err(crud::invalid_status(&count.status, "cancelar"));
        }
        let mut active = count.clone().into_active_model();
        active.status = Set("cancelled".into());
        Ok(active)
    })
    .await
}
