//! Products and services of the catalog (03 §5), with a main image and a gallery. costPrice
//! and averageCost are answered only with products.view_cost; averageCost is kept by the
//! stock. Also the lookup by barcode or SKU, the change of prices in bulk and the gallery.

use entity::{product, product_image};
use rust_decimal::{Decimal, RoundingStrategy};
use sea_orm::ActiveValue::Set;
use sea_orm::sea_query::Expr;
use sea_orm::{ColumnTrait, Condition, DatabaseConnection, EntityTrait, QueryFilter, QueryOrder, QuerySelect};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::categories::Categories;
use crate::clock::Instant;
use crate::crud::{self, Actor, Resource, Tx};
use crate::documents;
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::json::scaled;
use crate::registers::{Brands, Units};
use crate::rules::{self, not_blank, trim_upper};
use crate::tenant;

pub const VIEW_COST: &str = "products.view_cost";

pub struct Products;
pub struct ProductImages;

fn at_least_zero(v: &Decimal) -> std::result::Result<(), ValidationError> {
    if v.is_sign_negative() && !v.is_zero() {
        return Err(rules::error("range", "deve ser maior que ou igual à 0"));
    }
    Ok(())
}
fn check_cost(v: &Decimal) -> std::result::Result<(), ValidationError> {
    at_least_zero(v)?;
    rules::digits(v, 11, 4)
}
fn check_price(v: &Decimal) -> std::result::Result<(), ValidationError> {
    at_least_zero(v)?;
    rules::digits(v, 13, 2)
}
fn check_size(v: &Decimal) -> std::result::Result<(), ValidationError> {
    at_least_zero(v)?;
    rules::digits(v, 8, 2)
}
fn check_markup(v: &Decimal) -> std::result::Result<(), ValidationError> {
    rules::digits(v, 3, 4)
}
fn check_kind(v: &str) -> std::result::Result<(), ValidationError> {
    rules::one_of(v, "product|service")
}
fn digits_of(v: &str, n: usize) -> std::result::Result<(), ValidationError> {
    if v.len() == n && v.bytes().all(|b| b.is_ascii_digit()) {
        return Ok(());
    }
    Err(rules::error("pattern", format!("deve corresponder a \"[0-9]{{{n}}}\"")))
}
fn check_ncm(v: &str) -> std::result::Result<(), ValidationError> {
    digits_of(v, 8)
}
fn check_cest(v: &str) -> std::result::Result<(), ValidationError> {
    digits_of(v, 7)
}
fn check_cfop(v: &str) -> std::result::Result<(), ValidationError> {
    digits_of(v, 4)
}
fn check_origin(v: i16) -> std::result::Result<(), ValidationError> {
    if v < 0 {
        return Err(rules::error("range", "deve ser maior que ou igual à 0"));
    }
    if v > 8 {
        return Err(rules::error("range", "deve ser menor que ou igual à 8"));
    }
    Ok(())
}
fn check_tags(list: &[String]) -> std::result::Result<(), ValidationError> {
    rules::elements(list, 50)
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ProductBody {
    #[validate(required(message = "não deve ser nulo"), custom(function = "check_kind"))]
    pub kind: Option<String>,
    /// Internal code, kept in upper case
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 60, message = "tamanho deve ser entre 0 e 60"))]
    pub sku: Option<String>,
    /// GTIN/EAN with 8, 12, 13 or 14 digits
    pub barcode: Option<String>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub brand_id: Option<Uuid>,
    #[validate(required(message = "não deve ser nulo"))]
    pub unit_id: Option<Uuid>,
    /// Last purchase cost; kept as stored without products.view_cost
    #[validate(custom(function = "check_cost"))]
    pub cost_price: Option<Decimal>,
    #[validate(custom(function = "check_price"))]
    pub sale_price: Option<Decimal>,
    #[validate(custom(function = "check_price"))]
    pub promo_price: Option<Decimal>,
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promo_starts_at: Option<Instant>,
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promo_ends_at: Option<Instant>,
    #[validate(custom(function = "check_markup"))]
    pub markup_percent: Option<Decimal>,
    /// Services never control stock
    pub controls_stock: Option<bool>,
    #[validate(custom(function = "check_cost"))]
    pub min_stock: Option<Decimal>,
    #[validate(custom(function = "check_cost"))]
    pub max_stock: Option<Decimal>,
    #[validate(custom(function = "check_cost"))]
    pub weight_kg: Option<Decimal>,
    #[validate(custom(function = "check_size"))]
    pub width_cm: Option<Decimal>,
    #[validate(custom(function = "check_size"))]
    pub height_cm: Option<Decimal>,
    #[validate(custom(function = "check_size"))]
    pub depth_cm: Option<Decimal>,
    /// Shelf or aisle
    #[validate(length(max = 100, message = "tamanho deve ser entre 0 e 100"))]
    pub location: Option<String>,
    /// Tax data, for NF-e/NFC-e/NFS-e later
    #[validate(custom(function = "check_ncm"))]
    pub ncm: Option<String>,
    #[validate(custom(function = "check_cest"))]
    pub cest: Option<String>,
    #[validate(custom(function = "check_cfop"))]
    pub cfop_default: Option<String>,
    #[validate(custom(function = "check_origin"))]
    pub origin: Option<i16>,
    #[validate(length(max = 4, message = "tamanho deve ser entre 0 e 4"))]
    pub cst_csosn: Option<String>,
    /// LC 116 code of a service
    #[validate(length(max = 10, message = "tamanho deve ser entre 0 e 10"))]
    pub service_code: Option<String>,
    #[validate(range(min = 0, message = "deve ser maior que ou igual à 0"))]
    pub warranty_days: Option<i32>,
    pub allow_fraction: Option<bool>,
    #[validate(custom(function = "check_tags"))]
    #[serde(default)]
    pub tags: Vec<String>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ProductView {
    pub id: Uuid,
    pub kind: String,
    pub sku: String,
    pub barcode: Option<String>,
    pub name: String,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub brand_id: Option<Uuid>,
    pub unit_id: Uuid,
    pub cost_price: Option<String>,
    pub average_cost: Option<String>,
    pub sale_price: String,
    pub promo_price: Option<String>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promo_starts_at: Option<Instant>,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub promo_ends_at: Option<Instant>,
    pub markup_percent: Option<String>,
    pub controls_stock: bool,
    pub min_stock: String,
    pub max_stock: Option<String>,
    pub weight_kg: Option<String>,
    pub width_cm: Option<String>,
    pub height_cm: Option<String>,
    pub depth_cm: Option<String>,
    pub location: Option<String>,
    pub ncm: Option<String>,
    pub cest: Option<String>,
    pub cfop_default: Option<String>,
    pub origin: i16,
    pub cst_csosn: Option<String>,
    pub service_code: Option<String>,
    pub warranty_days: Option<i32>,
    pub allow_fraction: bool,
    pub tags: Vec<String>,
    pub active: bool,
    pub image_url: Option<String>,
    pub image_thumb_url: Option<String>,
    #[serde(skip)]
    pub image_path: Option<String>,
}

fn fixed(d: Option<Decimal>, scale: u32) -> Option<Decimal> {
    d.map(|d| {
        let mut d = d.round_dp(scale);
        d.rescale(scale);
        d
    })
}

fn text(d: Option<Decimal>, scale: u32) -> Option<String> {
    d.map(|d| scaled(d, scale))
}

/// " and category_id in (the category and every one below it)"
pub(crate) fn in_category(category: Uuid) -> Condition {
    Condition::all().add(Expr::cust_with_values(
        "category_id in (with recursive tree (id) as (select id from product_category where id = $1 \
         union select c.id from product_category c join tree t on c.parent_id = t.id) select id from tree)",
        [category],
    ))
}

impl Resource for Products {
    type Entity = product::Entity;
    type Model = product::Model;
    type Active = product::ActiveModel;
    type Body = ProductBody;
    type View = ProductView;

    const ENTITY: &'static str = "Product";
    const PERMISSION: &'static str = "products";
    const COLUMNS: &'static [Column] = &[
        col("kind", "kind", Kind::Text, false),
        col("sku", "sku", Kind::Text, false),
        col("barcode", "barcode", Kind::Text, true),
        col("name", "name", Kind::Text, false),
        col("description", "description", Kind::Text, true),
        col("categoryId", "category_id", Kind::Uuid, true),
        col("brandId", "brand_id", Kind::Uuid, true),
        col("unitId", "unit_id", Kind::Uuid, false),
        col("costPrice", "cost_price", Kind::Decimal, false),
        col("averageCost", "average_cost", Kind::Decimal, false),
        col("salePrice", "sale_price", Kind::Decimal, false),
        col("promoPrice", "promo_price", Kind::Decimal, true),
        col("promoStartsAt", "promo_starts_at", Kind::Instant, true),
        col("promoEndsAt", "promo_ends_at", Kind::Instant, true),
        col("markupPercent", "markup_percent", Kind::Decimal, true),
        col("controlsStock", "controls_stock", Kind::Bool, false),
        col("minStock", "min_stock", Kind::Decimal, false),
        col("maxStock", "max_stock", Kind::Decimal, true),
        col("weightKg", "weight_kg", Kind::Decimal, true),
        col("widthCm", "width_cm", Kind::Decimal, true),
        col("heightCm", "height_cm", Kind::Decimal, true),
        col("depthCm", "depth_cm", Kind::Decimal, true),
        col("location", "location", Kind::Text, true),
        col("ncm", "ncm", Kind::Text, true),
        col("cest", "cest", Kind::Text, true),
        col("cfopDefault", "cfop_default", Kind::Text, true),
        col("origin", "origin", Kind::Int, false),
        col("cstCsosn", "cst_csosn", Kind::Text, true),
        col("serviceCode", "service_code", Kind::Text, true),
        col("warrantyDays", "warranty_days", Kind::Int, true),
        col("allowFraction", "allow_fraction", Kind::Bool, false),
        col("tags", "tags", Kind::List, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name", "sku", "barcode"];
    /// categoryId includes the subcategories
    const EXTRA: &'static [&'static str] = &["categoryId", "lowStock", "storeId"];

    fn view(m: &product::Model) -> ProductView {
        ProductView {
            id: m.id, kind: m.kind.clone(), sku: m.sku.clone(), barcode: m.barcode.clone(), name: m.name.clone(),
            description: m.description.clone(), category_id: m.category_id, brand_id: m.brand_id, unit_id: m.unit_id,
            cost_price: Some(scaled(m.cost_price, 4)), average_cost: Some(scaled(m.average_cost, 4)),
            sale_price: scaled(m.sale_price, 2), promo_price: text(m.promo_price, 2), promo_starts_at: m.promo_starts_at,
            promo_ends_at: m.promo_ends_at, markup_percent: text(m.markup_percent, 4), controls_stock: m.controls_stock,
            min_stock: scaled(m.min_stock, 4), max_stock: text(m.max_stock, 4), weight_kg: text(m.weight_kg, 4),
            width_cm: text(m.width_cm, 2), height_cm: text(m.height_cm, 2), depth_cm: text(m.depth_cm, 2),
            location: m.location.clone(), ncm: m.ncm.clone(), cest: m.cest.clone(), cfop_default: m.cfop_default.clone(),
            origin: m.origin, cst_csosn: m.cst_csosn.clone(), service_code: m.service_code.clone(),
            warranty_days: m.warranty_days, allow_fraction: m.allow_fraction, tags: m.tags.clone(), active: m.active,
            image_url: None, image_thumb_url: None, image_path: m.image_path.clone(),
        }
    }

    fn show(v: &mut ProductView, actor: &Actor) {
        if !actor.access.can(VIEW_COST) {
            v.cost_price = None;
            v.average_cost = None;
        }
        v.image_url = actor.images.url(v.image_path.as_deref());
        v.image_thumb_url = actor.images.thumbnail_url(v.image_path.as_deref());
    }

    fn normalize(b: &mut ProductBody) {
        b.kind.get_or_insert_with(|| "product".into());
        trim_upper(&mut b.sku);
        rules::blank_null(&mut b.barcode);
    }

    fn filter(params: &[(String, String)]) -> Result<Condition> {
        let mut all = Condition::all();
        if let Some(category) = crate::filters::uuid_param(params, "categoryId")? {
            all = all.add(in_category(category));
        }
        if crate::filters::flag(params, "lowStock") {
            let store = crate::filters::uuid_param(params, "storeId")?;
            let of_store = if store.is_some() {
                " and b.warehouse_id in (select w.id from warehouse w where w.store_id = $1)"
            } else {
                ""
            };
            let sql = format!(
                "controls_stock and coalesce((select sum(b.quantity) from stock_balance b \
                 where b.tenant_id = product.tenant_id and b.product_id = product.id{of_store}), 0) < min_stock"
            );
            all = all.add(match store {
                Some(s) => Expr::cust_with_values(sql, [s]),
                None => Expr::cust(sql),
            });
        }
        Ok(all)
    }

    fn fill(b: &ProductBody, a: &mut product::ActiveModel, existing: Option<&product::Model>) {
        a.kind = Set(b.kind.clone().unwrap_or_default());
        a.sku = Set(b.sku.clone().unwrap_or_default());
        a.barcode = Set(b.barcode.clone());
        a.name = Set(b.name.clone().unwrap_or_default());
        a.description = Set(b.description.clone());
        a.category_id = Set(b.category_id);
        a.brand_id = Set(b.brand_id);
        a.unit_id = Set(b.unit_id.unwrap_or_default());
        // Set by the image routes; kept by the stock
        a.image_path = Set(existing.and_then(|e| e.image_path.clone()));
        a.average_cost = Set(existing.map_or(fixed(Some(Decimal::ZERO), 4).unwrap_or_default(), |e| e.average_cost));
        a.cost_price = Set(fixed(b.cost_price, 4).unwrap_or_default());
        a.sale_price = Set(fixed(Some(b.sale_price.unwrap_or_default()), 2).unwrap_or_default());
        a.promo_price = Set(fixed(b.promo_price, 2));
        a.promo_starts_at = Set(b.promo_starts_at);
        a.promo_ends_at = Set(b.promo_ends_at);
        a.markup_percent = Set(fixed(b.markup_percent, 4));
        a.controls_stock = Set(b.controls_stock.unwrap_or(true));
        a.min_stock = Set(fixed(Some(b.min_stock.unwrap_or_default()), 4).unwrap_or_default());
        a.max_stock = Set(fixed(b.max_stock, 4));
        a.weight_kg = Set(fixed(b.weight_kg, 4));
        a.width_cm = Set(fixed(b.width_cm, 2));
        a.height_cm = Set(fixed(b.height_cm, 2));
        a.depth_cm = Set(fixed(b.depth_cm, 2));
        a.location = Set(b.location.clone());
        a.ncm = Set(b.ncm.clone());
        a.cest = Set(b.cest.clone());
        a.cfop_default = Set(b.cfop_default.clone());
        a.origin = Set(b.origin.unwrap_or(0));
        a.cst_csosn = Set(b.cst_csosn.clone());
        a.service_code = Set(b.service_code.clone());
        a.warranty_days = Set(b.warranty_days);
        a.allow_fraction = Set(b.allow_fraction.unwrap_or(false));
        a.tags = Set(b.tags.clone());
        a.active = Set(b.active.unwrap_or(true));
    }

    async fn validate(tx: &mut Tx<'_>, b: &mut ProductBody, existing: Option<&product::Model>) -> Result<()> {
        if let Some(barcode) = &b.barcode
            && !documents::is_valid_gtin(barcode) {
                return Err(Error::invalid("barcode", "Código de barras (GTIN) inválido."));
            }
        let tenant = tx.tenant().to_string();
        if !crud::exists::<Units>(&tx.txn, &tenant, b.unit_id.unwrap_or_default()).await? {
            return Err(Error::invalid("unitId", "Unidade não encontrada."));
        }
        if let Some(category) = b.category_id
            && !crud::exists::<Categories>(&tx.txn, &tenant, category).await? {
                return Err(Error::invalid("categoryId", "Categoria não encontrada."));
            }
        if let Some(brand) = b.brand_id
            && !crud::exists::<Brands>(&tx.txn, &tenant, brand).await? {
                return Err(Error::invalid("brandId", "Marca não encontrada."));
            }
        if let (Some(starts), Some(ends)) = (b.promo_starts_at, b.promo_ends_at)
            && ends <= starts {
                return Err(Error::invalid("promoEndsAt", "O fim da promoção deve ser depois do início."));
            }
        if let Some(max) = b.max_stock
            && max < b.min_stock.unwrap_or_default() {
                return Err(Error::invalid("maxStock", "O estoque máximo deve ser maior que o mínimo."));
            }
        if b.kind.as_deref() == Some("service") {
            b.controls_stock = Some(false);
        }
        // The cost only with products.view_cost; else as stored
        if !tx.actor.access.can(VIEW_COST) || b.cost_price.is_none() {
            b.cost_price = Some(existing.map_or(Decimal::ZERO, |e| e.cost_price));
        }
        Ok(())
    }

    /// The gallery goes with the product; its files stay for a restore (02 §9.5)
    async fn before_delete(tx: &mut Tx<'_>, model: &product::Model) -> Result<()> {
        for image in gallery_models(&tx.txn, tx.tenant(), model.id, false).await? {
            crud::delete_row::<ProductImages>(tx, &image).await?;
        }
        Ok(())
    }
}

/// An image of the gallery of a product (the main image is the product's image_path)
#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ProductImageBody)]
#[serde(rename_all = "camelCase")]
pub struct ImageBody {
    pub product_id: Uuid,
    #[serde(default)]
    pub path: Option<String>,
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub alt_text: Option<String>,
    #[serde(default)]
    pub sort_order: i32,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = ProductImage)]
#[serde(rename_all = "camelCase")]
pub struct ImageView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub alt_text: Option<String>,
    pub sort_order: i32,
    pub url: Option<String>,
    pub thumb_url: Option<String>,
    #[serde(skip)]
    pub path: Option<String>,
}

impl Resource for ProductImages {
    type Entity = product_image::Entity;
    type Model = product_image::Model;
    type Active = product_image::ActiveModel;
    type Body = ImageBody;
    type View = ImageView;

    const ENTITY: &'static str = "ProductImage";
    const PERMISSION: &'static str = "products";
    const COLUMNS: &'static [Column] = &[];

    fn view(m: &product_image::Model) -> ImageView {
        ImageView { id: m.id, product_id: m.product_id, alt_text: m.alt_text.clone(), sort_order: m.sort_order, url: None, thumb_url: None, path: m.path.clone() }
    }

    fn show(v: &mut ImageView, actor: &Actor) {
        v.url = actor.images.url(v.path.as_deref());
        v.thumb_url = actor.images.thumbnail_url(v.path.as_deref());
    }

    fn fill(b: &ImageBody, a: &mut product_image::ActiveModel, _: Option<&product_image::Model>) {
        a.product_id = Set(b.product_id);
        a.path = Set(b.path.clone());
        a.alt_text = Set(b.alt_text.clone());
        a.sort_order = Set(b.sort_order);
    }
}

async fn gallery_models(db: &impl sea_orm::ConnectionTrait, tenant: &str, product: Uuid, lock: bool) -> Result<Vec<product_image::Model>> {
    let mut select = product_image::Entity::find()
        .filter(product_image::Column::TenantId.eq(tenant))
        .filter(product_image::Column::ProductId.eq(product))
        .order_by_asc(product_image::Column::SortOrder)
        .order_by_asc(product_image::Column::Id);
    if lock {
        select = select.lock_exclusive();
    }
    Ok(select.all(db).await?)
}

async fn require_product(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<()> {
    let txn = tenant::read(db, &actor.tenant).await?;
    let found = crud::exists::<Products>(&txn, &actor.tenant, id).await?;
    if found { Ok(()) } else { Err(Error::NotFound) }
}

async fn gallery_views(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<ImageView>> {
    let txn = tenant::read(db, &actor.tenant).await?;
    let models = gallery_models(&txn, &actor.tenant, id, false).await?;
    Ok(crud::shown::<ProductImages>(actor, models.iter().map(ProductImages::view).collect()))
}

/// The product of a barcode or SKU (POS and scanner)
pub async fn lookup(db: &DatabaseConnection, actor: &Actor, raw: Option<&str>) -> Result<ProductView> {
    actor.require(&Products::action("read"))?;
    let code = raw.unwrap_or_default().trim();
    if code.is_empty() {
        return Err(Error::invalid("code", "Informe o código de barras ou o SKU."));
    }
    let txn = tenant::read(db, &actor.tenant).await?;
    let found = product::Entity::find()
        .filter(product::Column::TenantId.eq(&actor.tenant))
        .filter(Condition::any().add(product::Column::Barcode.eq(code)).add(product::Column::Sku.eq(code.to_uppercase())))
        .order_by_asc(Expr::cust("barcode is null"))
        .order_by_asc(product::Column::Barcode)
        .one(&txn)
        .await?
        .ok_or(Error::NotFound)?;
    let view = crud::present::<Products>(&txn, &actor.tenant, &[found]).await?;
    crud::shown::<Products>(actor, view).pop().ok_or(Error::NotFound)
}

/// The gallery of the product, in order
pub async fn gallery(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<ImageView>> {
    actor.require(&Products::action("read"))?;
    require_product(db, actor, id).await?;
    gallery_views(db, actor, id).await
}

/// Adds the image to the end of the gallery
pub async fn add_image(db: &DatabaseConnection, actor: &Actor, id: Uuid, data: Vec<u8>, alt_text: Option<&str>) -> Result<ImageView> {
    actor.require(&Products::action("update"))?;
    require_product(db, actor, id).await?;
    let alt_text = alt_text.map(str::trim).filter(|t| !t.is_empty()).map(str::to_string);
    if alt_text.as_ref().is_some_and(|t| t.chars().count() > 255) {
        return Err(Error::invalid("altText", "tamanho deve ser entre 0 e 255"));
    }
    let image_id = Uuid::now_v7();
    actor.images.replace(&format!("{}/products/{id}/gallery", actor.tenant), Some(data), async |key: Option<String>| {
        let mut tx = Tx::begin(db, actor).await?;
        let last = product_image::Entity::find()
            .select_only()
            .column_as(product_image::Column::SortOrder.max(), "last")
            .filter(product_image::Column::TenantId.eq(&actor.tenant))
            .filter(product_image::Column::ProductId.eq(id))
            .into_tuple::<Option<i32>>()
            .one(&tx.txn)
            .await?
            .flatten();
        let body = ImageBody { product_id: id, path: key, alt_text, sort_order: last.map_or(0, |l| l + 1) };
        let model = crud::insert::<ProductImages>(&mut tx, image_id, &body).await?;
        let view = crud::answer::<ProductImages>(&tx, &model).await?;
        tx.commit().await?;
        Ok((None, view))
    })
    .await
}

pub async fn remove_image(db: &DatabaseConnection, actor: &Actor, id: Uuid, image_id: Uuid) -> Result<()> {
    actor.require(&Products::action("update"))?;
    actor.images.replace("", None, async |_| {
        let mut tx = Tx::begin(db, actor).await?;
        let image = crud::find::<ProductImages>(&tx.txn, &actor.tenant, image_id, true).await?.filter(|i| i.product_id == id).ok_or(Error::NotFound)?;
        crud::delete_row::<ProductImages>(&mut tx, &image).await?;
        tx.commit().await?;
        Ok((image.path, ()))
    })
    .await
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ImageOrder {
    pub image_ids: Option<Vec<Uuid>>,
}

/// Orders the gallery by the given image ids (all of them)
pub async fn order_images(db: &DatabaseConnection, actor: &Actor, id: Uuid, order: ImageOrder) -> Result<Vec<ImageView>> {
    let wanted = order.image_ids.ok_or_else(|| Error::invalid("imageIds", rules::NULL))?;
    actor.require(&Products::action("update"))?;
    // The product of another company, or none, is a 404 as in the other routes of the gallery
    require_product(db, actor, id).await?;
    let mut tx = Tx::begin(db, actor).await?;
    let images = gallery_models(&tx.txn, &actor.tenant, id, true).await?;
    let mut current: Vec<Uuid> = images.iter().map(|i| i.id).collect();
    let mut given = wanted.clone();
    current.sort();
    given.sort();
    if current != given {
        return Err(Error::invalid("imageIds", "Informe todas as imagens da galeria, uma vez cada."));
    }
    for image in &images {
        let position = wanted.iter().position(|w| *w == image.id).unwrap_or(0) as i32;
        crud::modify::<ProductImages>(&mut tx, image, |a| a.sort_order = Set(position), None).await?;
    }
    tx.commit().await?;
    gallery_views(db, actor, id).await
}

/// percent is price × (1 + value/100); fixed is price + value (value may be negative)
#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = BulkPriceRequest)]
#[serde(rename_all = "camelCase")]
pub struct BulkPrice {
    pub product_ids: Option<Vec<Uuid>>,
    pub category_id: Option<Uuid>,
    pub mode: Option<String>,
    pub value: Option<Decimal>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[schema(as = BulkPriceUpdated)]
pub struct Updated {
    pub updated: usize,
}

/// Changes the sale price of the given products or of a category
pub async fn bulk_price(db: &DatabaseConnection, actor: &Actor, request: BulkPrice) -> Result<Updated> {
    let mut errors = std::collections::BTreeMap::<String, Vec<String>>::new();
    match request.mode.as_deref() {
        None => errors.entry("mode".into()).or_default().push(rules::NULL.into()),
        Some(m) => {
            if let Err(e) = rules::one_of(m, "percent|fixed") {
                errors.entry("mode".into()).or_default().push(e.message.unwrap_or_default().into_owned());
            }
        }
    }
    if request.value.is_none() {
        errors.entry("value".into()).or_default().push(rules::NULL.into());
    }
    if !errors.is_empty() {
        return Err(Error::Invalid(errors));
    }
    actor.require(&Products::action("update"))?;
    let ids = request.product_ids.filter(|l| !l.is_empty());
    if ids.is_some() == request.category_id.is_some() {
        return Err(Error::invalid("productIds", "Informe productIds ou categoryId."));
    }
    let percent = request.mode.as_deref() == Some("percent");
    let value = request.value.unwrap_or_default();
    let mut tx = Tx::begin(db, actor).await?;
    let mut select = product::Entity::find().filter(product::Column::TenantId.eq(&actor.tenant));
    select = match (&ids, request.category_id) {
        (Some(ids), _) => select.filter(product::Column::Id.is_in(ids.clone())),
        (None, Some(category)) => select.filter(in_category(category)),
        _ => select,
    };
    let list = select.order_by_asc(product::Column::Sku).lock_exclusive().all(&tx.txn).await?;
    for p in &list {
        let next = if percent { p.sale_price * (Decimal::ONE + value / Decimal::ONE_HUNDRED) } else { p.sale_price + value };
        if next.is_sign_negative() && !next.is_zero() {
            return Err(Error::invalid("value", format!("O preço de {} ficaria negativo.", p.sku)));
        }
        // Half away from zero
        let mut price = next.round_dp_with_strategy(2, RoundingStrategy::MidpointAwayFromZero);
        price.rescale(2);
        crud::modify::<Products>(&mut tx, p, |a| a.sale_price = Set(price), None).await?;
    }
    tx.commit().await?;
    Ok(Updated { updated: list.len() })
}
