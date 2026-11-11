//! The registers of the catalog (03 §5): stores, units, brands with their models, colors and
//! the warehouses of the stores (03 §6), on the generic CRUD

use entity::{brand, brand_model, color, stock_balance, store, unit, warehouse};
use sea_orm::ActiveValue::Set;
use sea_orm::{ColumnTrait, ConnectionTrait, EntityTrait, PaginatorTrait, QueryFilter, QuerySelect};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::Validate;

use crate::crud::{self, Child, Resource, Tx};
use crate::documents;
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::rules::{self, not_blank, upper, trim_upper};


// ---- stores

pub struct Stores;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StoreBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    /// Optional; checked by the hook and kept without punctuation
    pub cnpj: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StoreView {
    pub id: Uuid,
    pub name: String,
    pub cnpj: Option<String>,
}

impl Resource for Stores {
    type Entity = store::Entity;
    type Model = store::Model;
    type Active = store::ActiveModel;
    type Body = StoreBody;
    type View = StoreView;

    const ENTITY: &'static str = "Store";
    const PERMISSION: &'static str = "stores";
    const COLUMNS: &'static [Column] = &[col("name", "name", Kind::Text, false), col("cnpj", "cnpj", Kind::Text, true)];

    fn view(m: &store::Model) -> StoreView {
        StoreView { id: m.id, name: m.name.clone(), cnpj: m.cnpj.clone() }
    }

    fn normalize(body: &mut StoreBody) {
        upper(&mut body.name);
        body.cnpj = body.cnpj.take().filter(|c| !c.trim().is_empty()).map(|c| documents::normalize_cnpj(&c));
    }

    fn fill(body: &StoreBody, active: &mut store::ActiveModel, _: Option<&store::Model>) {
        active.name = Set(body.name.clone().unwrap_or_default());
        active.cnpj = Set(body.cnpj.clone());
    }

    /// A branch may have its own CNPJ; when given, it must be valid (numeric or alphanumeric)
    async fn validate(_: &mut Tx<'_>, body: &mut StoreBody, _: Option<&store::Model>) -> Result<()> {
        if body.cnpj.as_deref().is_some_and(|c| !documents::is_valid_cnpj(c)) {
            return Err(Error::invalid("cnpj", "CNPJ inválido."));
        }
        Ok(())
    }

    /// A new or restored store gets its default warehouse (04 §4) when it has none
    async fn after_create(tx: &mut Tx<'_>, store: &store::Model) -> Result<()> {
        let any = warehouse::Entity::find()
            .filter(warehouse::Column::TenantId.eq(tx.tenant()))
            .filter(warehouse::Column::StoreId.eq(store.id))
            .count(&tx.txn)
            .await?;
        if any > 0 {
            return Ok(());
        }
        let code = next_warehouse_code(&tx.txn, tx.tenant()).await?;
        let body = WarehouseBody {
            store_id: Some(store.id), code: Some(code), name: Some("Principal".into()), is_default: Some(true),
            allow_sale: None, active: None,
        };
        crud::insert::<Warehouses>(tx, Uuid::now_v7(), &body).await?;
        Ok(())
    }

    /// The warehouses go with the store, when they never had stock (the FKs keep the others: 409)
    async fn before_delete(tx: &mut Tx<'_>, store: &store::Model) -> Result<()> {
        let list = warehouse::Entity::find()
            .filter(warehouse::Column::TenantId.eq(tx.tenant()))
            .filter(warehouse::Column::StoreId.eq(store.id))
            .lock_exclusive()
            .all(&tx.txn)
            .await?;
        for w in list {
            crud::delete_row::<Warehouses>(tx, &w).await?;
        }
        Ok(())
    }
}

/// D01, D02, ...: the first code no warehouse of the company uses
async fn next_warehouse_code<C: ConnectionTrait + Sync>(txn: &C, tenant: &str) -> Result<String> {
    let used: Vec<String> = warehouse::Entity::find()
        .filter(warehouse::Column::TenantId.eq(tenant))
        .select_only()
        .column(warehouse::Column::Code)
        .into_tuple()
        .all(txn)
        .await?;
    Ok((1..).map(|n| format!("D{n:02}")).find(|c| !used.contains(c)).unwrap_or_default())
}

// ---- units

pub struct Units;

fn decimal_places(value: i16) -> std::result::Result<(), validator::ValidationError> {
    rules::between(&value, 0, 4)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UnitBody {
    /// 'UN', 'KG': kept in upper case
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 10, message = "tamanho deve ser entre 0 e 10"))]
    pub code: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub description: Option<String>,
    /// Decimal places of the quantities in this unit
    #[validate(custom(function = "decimal_places"))]
    pub decimals: Option<i16>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UnitView {
    pub id: Uuid,
    pub code: String,
    pub description: String,
    pub decimals: i16,
}

impl Resource for Units {
    type Entity = unit::Entity;
    type Model = unit::Model;
    type Active = unit::ActiveModel;
    type Body = UnitBody;
    type View = UnitView;

    const ENTITY: &'static str = "Unit";
    const PERMISSION: &'static str = "units";
    const COLUMNS: &'static [Column] = &[
        col("code", "code", Kind::Text, false),
        col("description", "description", Kind::Text, false),
        col("decimals", "decimals", Kind::Int, false),
    ];
    const SEARCH: &'static [&'static str] = &["code", "description"];

    fn view(m: &unit::Model) -> UnitView {
        UnitView { id: m.id, code: m.code.clone(), description: m.description.clone(), decimals: m.decimals }
    }

    fn normalize(body: &mut UnitBody) {
        trim_upper(&mut body.code);
    }

    fn fill(body: &UnitBody, active: &mut unit::ActiveModel, _: Option<&unit::Model>) {
        active.code = Set(body.code.clone().unwrap_or_default());
        active.description = Set(body.description.clone().unwrap_or_default());
        active.decimals = Set(body.decimals.unwrap_or(0));
    }
}

// ---- brands

pub struct Brands;
pub struct BrandModels;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BrandModelBody {
    pub id: Option<Uuid>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = BrandModel)]
pub struct BrandModelView {
    pub id: Uuid,
    pub name: String,
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BrandBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(nested)]
    #[serde(default)]
    pub models: Vec<BrandModelBody>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct BrandView {
    pub id: Uuid,
    pub name: String,
    pub models: Vec<BrandModelView>,
}

impl Child for BrandModels {
    type Entity = brand_model::Entity;
    type Model = brand_model::Model;
    type Active = brand_model::ActiveModel;
    type Body = BrandModelBody;
    type View = BrandModelView;

    const PARENT: &'static str = "brand_id";

    fn id(body: &BrandModelBody) -> Option<Uuid> {
        body.id
    }

    fn fill(body: &BrandModelBody, active: &mut brand_model::ActiveModel) {
        active.name = Set(body.name.clone().unwrap_or_default());
    }

    fn view(m: &brand_model::Model) -> BrandModelView {
        BrandModelView { id: m.id, name: m.name.clone() }
    }
}

impl Resource for Brands {
    type Entity = brand::Entity;
    type Model = brand::Model;
    type Active = brand::ActiveModel;
    type Body = BrandBody;
    type View = BrandView;

    const ENTITY: &'static str = "Brand";
    const PERMISSION: &'static str = "brands";
    const COLUMNS: &'static [Column] = &[col("name", "name", Kind::Text, false)];

    fn view(m: &brand::Model) -> BrandView {
        BrandView { id: m.id, name: m.name.clone(), models: Vec::new() }
    }

    fn normalize(body: &mut BrandBody) {
        upper(&mut body.name);
        for m in &mut body.models {
            upper(&mut m.name);
        }
    }

    fn fill(body: &BrandBody, active: &mut brand::ActiveModel, _: Option<&brand::Model>) {
        active.name = Set(body.name.clone().unwrap_or_default());
    }

    async fn load_children<C: ConnectionTrait + Sync>(txn: &C, tenant: &str, views: &mut [BrandView]) -> Result<()> {
        let ids: Vec<Uuid> = views.iter().map(|v| v.id).collect();
        let mut models = crud::children_of::<BrandModels>(txn, tenant, &ids).await?;
        for v in views {
            v.models = models.remove(&v.id).unwrap_or_default();
        }
        Ok(())
    }

    async fn write_children(tx: &mut Tx<'_>, parent: Uuid, body: &BrandBody) -> Result<()> {
        crud::sync_children::<BrandModels>(tx, parent, &body.models).await
    }
}

// ---- colors

pub struct Colors;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ColorBody {
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(custom(function = "rules::rgb"))]
    pub rgb: Option<String>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct ColorView {
    pub id: Uuid,
    pub name: String,
    pub rgb: Option<String>,
}

impl Resource for Colors {
    type Entity = color::Entity;
    type Model = color::Model;
    type Active = color::ActiveModel;
    type Body = ColorBody;
    type View = ColorView;

    const ENTITY: &'static str = "Color";
    const PERMISSION: &'static str = "colors";
    const COLUMNS: &'static [Column] = &[col("name", "name", Kind::Text, false), col("rgb", "rgb", Kind::Text, true)];

    fn view(m: &color::Model) -> ColorView {
        ColorView { id: m.id, name: m.name.clone(), rgb: m.rgb.clone() }
    }

    fn normalize(body: &mut ColorBody) {
        upper(&mut body.name);
    }

    fn fill(body: &ColorBody, active: &mut color::ActiveModel, _: Option<&color::Model>) {
        active.name = Set(body.name.clone().unwrap_or_default());
        active.rgb = Set(body.rgb.clone());
    }
}

// ---- warehouses

pub struct Warehouses;

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct WarehouseBody {
    #[validate(required(message = "não deve ser nulo"))]
    pub store_id: Option<Uuid>,
    /// Kept in upper case
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 20, message = "tamanho deve ser entre 0 e 20"))]
    pub code: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    /// Setting a default unsets the previous one of the store
    pub is_default: Option<bool>,
    /// Sales may take from it
    pub allow_sale: Option<bool>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct WarehouseView {
    pub id: Uuid,
    pub store_id: Uuid,
    pub code: String,
    pub name: String,
    pub is_default: bool,
    pub allow_sale: bool,
    pub active: bool,
}

impl Resource for Warehouses {
    type Entity = warehouse::Entity;
    type Model = warehouse::Model;
    type Active = warehouse::ActiveModel;
    type Body = WarehouseBody;
    type View = WarehouseView;

    const ENTITY: &'static str = "Warehouse";
    const PERMISSION: &'static str = "warehouses";
    const COLUMNS: &'static [Column] = &[
        col("storeId", "store_id", Kind::Uuid, false),
        col("code", "code", Kind::Text, false),
        col("name", "name", Kind::Text, false),
        col("isDefault", "is_default", Kind::Bool, false),
        col("allowSale", "allow_sale", Kind::Bool, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["code", "name"];

    fn view(m: &warehouse::Model) -> WarehouseView {
        WarehouseView {
            id: m.id, store_id: m.store_id, code: m.code.clone(), name: m.name.clone(), is_default: m.is_default,
            allow_sale: m.allow_sale, active: m.active,
        }
    }

    fn normalize(body: &mut WarehouseBody) {
        trim_upper(&mut body.code);
    }

    fn fill(body: &WarehouseBody, active: &mut warehouse::ActiveModel, _: Option<&warehouse::Model>) {
        active.store_id = Set(body.store_id.unwrap_or_default());
        active.code = Set(body.code.clone().unwrap_or_default());
        active.name = Set(body.name.clone().unwrap_or_default());
        active.is_default = Set(body.is_default.unwrap_or(false));
        active.allow_sale = Set(body.allow_sale.unwrap_or(true));
        active.active = Set(body.active.unwrap_or(true));
    }

    /// The store exists; a new default replaces the previous one of the store
    async fn validate(tx: &mut Tx<'_>, body: &mut WarehouseBody, existing: Option<&warehouse::Model>) -> Result<()> {
        let store = body.store_id.unwrap_or_default();
        if !crud::exists::<Stores>(&tx.txn, tx.tenant(), store).await? {
            return Err(Error::invalid("storeId", "Loja não encontrada."));
        }
        let default = body.is_default == Some(true);
        if existing.is_some_and(|e| e.is_default) && !default {
            return Err(Error::invalid("isDefault", "A loja precisa de um depósito padrão: marque outro como padrão."));
        }
        if default {
            let me = existing.map(|e| e.id).unwrap_or_default();
            let others = warehouse::Entity::find()
                .filter(warehouse::Column::TenantId.eq(tx.tenant()))
                .filter(warehouse::Column::StoreId.eq(store))
                .filter(warehouse::Column::IsDefault.eq(true))
                .filter(warehouse::Column::Id.ne(me))
                .lock_exclusive()
                .all(&tx.txn)
                .await?;
            for other in others {
                crud::modify::<Warehouses>(tx, &other, |a| a.is_default = Set(false), None).await?;
            }
        }
        Ok(())
    }

    /// Never the default, nor one with stock; one with movements is kept by the FKs (409)
    async fn before_delete(tx: &mut Tx<'_>, w: &warehouse::Model) -> Result<()> {
        if w.is_default {
            return Err(Error::Conflict("default_warehouse", "O depósito padrão da loja não pode ser excluído.".into()));
        }
        let stocked = stock_balance::Entity::find()
            .filter(stock_balance::Column::TenantId.eq(tx.tenant()))
            .filter(stock_balance::Column::WarehouseId.eq(w.id))
            .filter(stock_balance::Column::Quantity.ne(rust_decimal::Decimal::ZERO))
            .count(&tx.txn)
            .await?;
        if stocked > 0 {
            return Err(Error::Conflict("warehouse_not_empty", "O depósito ainda tem saldo de estoque.".into()));
        }
        Ok(())
    }
}

