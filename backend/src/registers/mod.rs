//! The registers of the catalog (03 §5): stores, units, brands with their models, colors,
//! and the warehouses of the stores (03 §6).

pub mod catalog;
pub mod partners;
pub mod products;

use async_trait::async_trait;
use axum::Router;
use sqlx::Row;

use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::documents;
use crate::core::model::{Child, Default, Field, Kind, Record, Transform, Val, field};
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource::{self, Hooks, NoHooks, Spec};
use crate::core::validation::{Rule, max};
use crate::state::AppState;

const NAME: Field = field("name", "name", Kind::Text)
    .rules(&[Rule::NotBlank, max(255)])
    .transform(Transform::Upper);

pub static STORE: Spec = Spec {
    entity: "Store",
    table: "store",
    permission: "stores",
    trash_permission: None,
    guard: None,
    fields: &[
        NAME,
        // Optional; checked by the hooks and kept without punctuation
        field("cnpj", "cnpj", Kind::Text).transform(Transform::Cnpj),
    ],
    children: &[],
    search: &[],
    extra: &[],
    hooks: &StoreHooks,
};

struct StoreHooks;

#[async_trait]
impl Hooks for StoreHooks {
    // A branch may have its own CNPJ; when given, it must be valid (numeric or alphanumeric)
    async fn validate(
        &self,
        _: &mut Tx,
        _: &Caller,
        record: &mut Record,
        _: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(cnpj) = record.text("cnpj")
            && !documents::is_valid_cnpj(cnpj)
        {
            return Err(Problem::field("cnpj", "CNPJ inválido.").into());
        }
        Ok(())
    }

    // A new or restored store gets its default warehouse (04 §4) when it has none
    async fn after_create(&self, tx: &mut Tx, store: &Record) -> ApiResult<()> {
        let tenant = tx.tenant.clone();
        let any: bool = sqlx::query_scalar(
            "select exists (select 1 from warehouse where tenant_id = $1 and store_id = $2)",
        )
        .bind(&tenant)
        .bind(store.id())
        .fetch_one(tx.db())
        .await?;
        if any {
            return Ok(());
        }
        let mut warehouse = Record::empty(&WAREHOUSE);
        warehouse.set("storeId", Val::Uuid(store.id()));
        warehouse.set("code", Val::Text(next_warehouse_code(tx).await?));
        warehouse.set("name", Val::Text("Principal".into()));
        warehouse.set("isDefault", Val::Bool(true));
        resource::insert(tx, &mut warehouse).await
    }

    // The warehouses go with the store, when they never had stock (the FKs keep the others: 409)
    async fn before_delete(&self, tx: &mut Tx, store: &Record) -> ApiResult<()> {
        let tenant = tx.tenant.clone();
        let ids: Vec<uuid::Uuid> = sqlx::query_scalar(
            "select id from warehouse where tenant_id = $1 and store_id = $2 order by id",
        )
        .bind(&tenant)
        .bind(store.id())
        .fetch_all(tx.db())
        .await?;
        for id in ids {
            if let Some(warehouse) = resource::find(tx.db(), &WAREHOUSE, &tenant, id, true).await? {
                resource::delete(tx, &warehouse).await?;
            }
        }
        Ok(())
    }
}

// D01, D02, ...: the first code no warehouse of the company uses
async fn next_warehouse_code(tx: &mut Tx) -> ApiResult<String> {
    let tenant = tx.tenant.clone();
    let rows = sqlx::query("select code from warehouse where tenant_id = $1")
        .bind(&tenant)
        .fetch_all(tx.db())
        .await?;
    let used: Vec<String> = rows.iter().map(|r| r.get::<String, _>(0)).collect();
    Ok((1..)
        .map(|n| format!("D{n:02}"))
        .find(|code| !used.contains(code))
        .expect("a free code"))
}

pub static UNIT: Spec = Spec {
    entity: "Unit",
    table: "unit",
    permission: "units",
    trash_permission: None,
    guard: None,
    fields: &[
        // 'UN', 'KG': kept in upper case
        field("code", "code", Kind::Text)
            .rules(&[Rule::NotBlank, max(10)])
            .transform(Transform::TrimUpper),
        field("description", "description", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        // Decimal places of the quantities in this unit
        field("decimals", "decimals", Kind::SmallInt)
            .rules(&[Rule::Min(0), Rule::Max(4)])
            .value(Default::Int(0)),
    ],
    children: &[],
    search: &["code", "description"],
    extra: &[],
    hooks: &NoHooks,
};

pub static BRAND: Spec = Spec {
    entity: "Brand",
    table: "brand",
    permission: "brands",
    trash_permission: None,
    guard: None,
    fields: &[NAME],
    children: &[Child {
        name: "models",
        table: "brand_model",
        parent_column: "brand_id",
        order: "id",
        fields: &[NAME],
        rules: &[],
    }],
    search: &[],
    extra: &[],
    hooks: &NoHooks,
};

pub static COLOR: Spec = Spec {
    entity: "Color",
    table: "color",
    permission: "colors",
    trash_permission: None,
    guard: None,
    fields: &[
        NAME,
        // #rgb, #rrggbb or #rrggbbaa, as the admin's color input sends it
        field("rgb", "rgb", Kind::Text).rules(&[Rule::Pattern(
            "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})",
            None,
        )]),
    ],
    children: &[],
    search: &[],
    extra: &[],
    hooks: &NoHooks,
};

pub static WAREHOUSE: Spec = Spec {
    entity: "Warehouse",
    table: "warehouse",
    permission: "warehouses",
    trash_permission: None,
    guard: None,
    fields: &[
        field("storeId", "store_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // Kept in upper case
        field("code", "code", Kind::Text)
            .rules(&[Rule::NotBlank, max(20)])
            .transform(Transform::TrimUpper),
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        // Setting a default unsets the previous one of the store
        field("isDefault", "is_default", Kind::Bool).value(Default::Bool(false)),
        // Sales may take from it
        field("allowSale", "allow_sale", Kind::Bool).value(Default::Bool(true)),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["code", "name"],
    extra: &[],
    hooks: &WarehouseHooks,
};

struct WarehouseHooks;

#[async_trait]
impl Hooks for WarehouseHooks {
    // The store exists; a new default replaces the previous one of the store
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        let tenant = tx.tenant.clone();
        let store = record.uuid("storeId").unwrap_or_default();
        if !resource::exists(tx.db(), &STORE, &tenant, store).await? {
            return Err(Problem::field("storeId", "Loja não encontrada.").into());
        }
        if existing.is_some_and(|e| e.bool("isDefault")) && !record.bool("isDefault") {
            return Err(Problem::field(
                "isDefault",
                "A loja precisa de um depósito padrão: marque outro como padrão.",
            )
            .into());
        }
        if record.bool("isDefault") {
            let others: Vec<uuid::Uuid> =
                sqlx::query_scalar("select id from warehouse where tenant_id = $1 and store_id = $2 and is_default and id <> $3")
                    .bind(&tenant)
                    .bind(store)
                    .bind(record.id.unwrap_or_default())
                    .fetch_all(tx.db())
                    .await?;
            for id in others {
                if let Some(other) = resource::find(tx.db(), &WAREHOUSE, &tenant, id, true).await? {
                    let mut unset = other.clone();
                    unset.set("isDefault", Val::Bool(false));
                    resource::update(tx, &other, &mut unset).await?;
                }
            }
        }
        Ok(())
    }

    // Never the default, nor one with stock; one with movements is kept by the FKs (409)
    async fn before_delete(&self, tx: &mut Tx, record: &Record) -> ApiResult<()> {
        if record.bool("isDefault") {
            return Err(Problem::conflict(
                "default_warehouse",
                "O depósito padrão da loja não pode ser excluído.",
            )
            .into());
        }
        let tenant = tx.tenant.clone();
        let stocked: bool = sqlx::query_scalar(
            "select exists (select 1 from stock_balance where tenant_id = $1 and warehouse_id = $2 and quantity <> 0)",
        )
        .bind(&tenant)
        .bind(record.id())
        .fetch_one(tx.db())
        .await?;
        if stocked {
            return Err(Problem::conflict(
                "warehouse_not_empty",
                "O depósito ainda tem saldo de estoque.",
            )
            .into());
        }
        Ok(())
    }
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .nest("/v1/stores", resource::routes(&STORE))
        .nest("/v1/units", resource::routes(&UNIT))
        .nest("/v1/brands", resource::routes(&BRAND))
        .nest("/v1/colors", resource::routes(&COLOR))
        .nest("/v1/warehouses", resource::routes(&WAREHOUSE))
        .merge(catalog::routes())
        .merge(partners::routes())
        .merge(products::routes())
}
