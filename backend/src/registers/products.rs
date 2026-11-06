//! Products and services of the catalog (03 §5), with their main image and a gallery.
//! costPrice and averageCost are answered only with products.view_cost; averageCost is kept
//! by the stock.

use crate::core::db::sql::*;
use crate::core::db::{self};
use crate::entities::company::product_image;
use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::Response;
use axum::routing::{delete, get, post, put};
use rust_decimal::{Decimal, RoundingStrategy};
use sea_orm::sea_query::Func;
use serde::Deserialize;
use serde_json::{Map, Value, json};
use uuid::Uuid;

use super::catalog::{self, CATEGORY};
use super::{BRAND, UNIT};
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::documents;
use crate::core::http::{self, JsonBody, Origin};
use crate::core::images::Upload;
use crate::core::model::{Default, Kind, Mode, Record, Transform, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::state::AppState;

pub const VIEW_COST: &str = "products.view_cost";

const COST: &[Rule] = &[Rule::DecimalMin("0", true), Rule::Digits(11, 4)];
const PRICE: &[Rule] = &[Rule::DecimalMin("0", true), Rule::Digits(13, 2)];
const SIZE: &[Rule] = &[Rule::DecimalMin("0", true), Rule::Digits(8, 2)];

pub static PRODUCT: Spec = Spec {
    entity: "Product",
    table: "product",
    permission: "products",
    trash_permission: None,
    guard: None,
    fields: &[
        field("kind", "kind", Kind::Text)
            .rules(&[Rule::NotNull, Rule::Pattern("product|service", None)])
            .or(Default::Text("product")),
        // Internal code, kept in upper case
        field("sku", "sku", Kind::Text)
            .rules(&[Rule::NotBlank, max(60)])
            .transform(Transform::TrimUpper),
        // GTIN/EAN with 8, 12, 13 or 14 digits
        field("barcode", "barcode", Kind::Text).transform(Transform::BlankNull),
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("description", "description", Kind::Text).rules(&[max(5000)]),
        field("categoryId", "category_id", Kind::Uuid),
        field("brandId", "brand_id", Kind::Uuid),
        field("unitId", "unit_id", Kind::Uuid).rules(&[Rule::NotNull]),
        // Set by PUT/DELETE /{id}/image
        field("imagePath", "image_path", Kind::Text).mode(Mode::Hidden),
        // Last purchase cost; null in the answer without products.view_cost
        field("costPrice", "cost_price", Kind::Decimal(4))
            .rules(COST)
            .or(Default::Decimal("0")),
        // Kept by the stock
        field("averageCost", "average_cost", Kind::Decimal(4))
            .mode(Mode::ReadOnly)
            .or(Default::Decimal("0")),
        field("salePrice", "sale_price", Kind::Decimal(2))
            .rules(PRICE)
            .value(Default::Decimal("0")),
        field("promoPrice", "promo_price", Kind::Decimal(2)).rules(PRICE),
        field("promoStartsAt", "promo_starts_at", Kind::Instant),
        field("promoEndsAt", "promo_ends_at", Kind::Instant),
        field("markupPercent", "markup_percent", Kind::Decimal(4)).rules(&[Rule::Digits(3, 4)]),
        // Services never control stock
        field("controlsStock", "controls_stock", Kind::Bool).value(Default::Bool(true)),
        field("minStock", "min_stock", Kind::Decimal(4))
            .rules(COST)
            .value(Default::Decimal("0")),
        field("maxStock", "max_stock", Kind::Decimal(4)).rules(COST),
        field("weightKg", "weight_kg", Kind::Decimal(4)).rules(COST),
        field("widthCm", "width_cm", Kind::Decimal(2)).rules(SIZE),
        field("heightCm", "height_cm", Kind::Decimal(2)).rules(SIZE),
        field("depthCm", "depth_cm", Kind::Decimal(2)).rules(SIZE),
        // Shelf or aisle
        field("location", "location", Kind::Text).rules(&[max(100)]),
        // Tax data, for NF-e/NFC-e/NFS-e later
        field("ncm", "ncm", Kind::Text).rules(&[Rule::Pattern("[0-9]{8}", None)]),
        field("cest", "cest", Kind::Text).rules(&[Rule::Pattern("[0-9]{7}", None)]),
        field("cfopDefault", "cfop_default", Kind::Text).rules(&[Rule::Pattern("[0-9]{4}", None)]),
        field("origin", "origin", Kind::SmallInt)
            .rules(&[Rule::Min(0), Rule::Max(8)])
            .value(Default::Int(0)),
        field("cstCsosn", "cst_csosn", Kind::Text).rules(&[max(4)]),
        // LC 116 code of a service
        field("serviceCode", "service_code", Kind::Text).rules(&[max(10)]),
        field("warrantyDays", "warranty_days", Kind::Int).rules(&[Rule::Min(0)]),
        field("allowFraction", "allow_fraction", Kind::Bool).value(Default::Bool(false)),
        field("tags", "tags", Kind::TextList)
            .rules(&[Rule::Elements(true, 50)])
            .or(Default::EmptyList),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["name", "sku", "barcode"],
    // categoryId includes the subcategories
    extra: &["categoryId", "lowStock", "storeId"],
    hooks: &ProductHooks,
};

/// category_id in (the category and every one below it)
fn in_category(category: Uuid) -> Expr {
    catalog::in_subcategories(
        crate::entities::company::product::Column::CategoryId,
        category,
    )
}

struct ProductHooks;

#[async_trait]
impl Hooks for ProductHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        caller: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(barcode) = record.text("barcode")
            && !documents::is_valid_gtin(barcode)
        {
            return Err(Problem::field("barcode", "Código de barras (GTIN) inválido.").into());
        }
        if !resource::exists(tx.db(), &UNIT, record.uuid("unitId").unwrap_or_default()).await? {
            return Err(Problem::field("unitId", "Unidade não encontrada.").into());
        }
        if let Some(category) = record.uuid("categoryId")
            && !resource::exists(tx.db(), &CATEGORY, category).await?
        {
            return Err(Problem::field("categoryId", "Categoria não encontrada.").into());
        }
        if let Some(brand) = record.uuid("brandId")
            && !resource::exists(tx.db(), &BRAND, brand).await?
        {
            return Err(Problem::field("brandId", "Marca não encontrada.").into());
        }
        if let (Val::Instant(starts), Val::Instant(ends)) =
            (record.get("promoStartsAt"), record.get("promoEndsAt"))
            && ends <= starts
        {
            return Err(Problem::field(
                "promoEndsAt",
                "O fim da promoção deve ser depois do início.",
            )
            .into());
        }
        if let (Some(max), Some(min)) = (
            record.get("maxStock").as_decimal(),
            record.get("minStock").as_decimal(),
        ) && max < min
        {
            return Err(Problem::field(
                "maxStock",
                "O estoque máximo deve ser maior que o mínimo.",
            )
            .into());
        }
        if record.text("kind") == Some("service") {
            record.set("controlsStock", Val::Bool(false));
        }
        // Kept by the stock and by its own endpoints; the cost only with products.view_cost
        let stored = |name: &str| {
            existing
                .map(|e| e.get(name).clone())
                .unwrap_or(Val::Decimal(Decimal::ZERO))
        };
        record.set("averageCost", stored("averageCost"));
        if let Some(existing) = existing {
            record.set("imagePath", existing.get("imagePath").clone());
        }
        if !caller.can(&tx.state, VIEW_COST).await? || record.get("costPrice").is_null() {
            record.set("costPrice", stored("costPrice"));
        }
        Ok(())
    }

    // The gallery goes with the product; its files stay for a restore (02 §9.5)
    async fn before_delete(&self, tx: &mut Tx, product: &Record) -> ApiResult<()> {
        let id = product.id();
        let gallery = resource::records(tx.db(), &IMAGE, |q| {
            q.and_where(db::col("product_id").eq(id));
        })
        .await?;
        for image in &gallery {
            resource::delete(tx, image).await?;
        }
        Ok(())
    }

    async fn present(
        &self,
        state: &AppState,
        caller: &Caller,
        record: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        if !caller.can(state, VIEW_COST).await? {
            view.insert("costPrice".into(), Value::Null);
            view.insert("averageCost".into(), Value::Null);
        }
        let path = record.text("imagePath");
        view.insert("imageUrl".into(), json!(state.images.url(path)));
        view.insert(
            "imageThumbUrl".into(),
            json!(state.images.thumbnail_url(path)),
        );
        Ok(())
    }

    // categoryId includes the subcategories; lowStock compares the stock (of the warehouses
    // of storeId) to minStock
    fn filter(&self, origin: &Origin, query: &mut Conditions) -> Result<(), Problem> {
        if let Some(category) = origin.uuid("categoryId")? {
            query.and(in_category(category));
        }
        if origin.flag("lowStock") {
            // Of every store, or of the one given
            use crate::entities::company::{product, stock_balance, warehouse};
            let mut stock = Query::select()
                .expr(stock_balance::Column::Quantity.sum())
                .from(stock_balance::Entity)
                .and_where(
                    Expr::col((stock_balance::Entity, stock_balance::Column::ProductId))
                        .equals((product::Entity, product::Column::Id)),
                )
                .to_owned();
            if let Some(store) = origin.uuid("storeId")? {
                stock.and_where(
                    stock_balance::Column::WarehouseId.in_subquery(
                        Query::select()
                            .column(warehouse::Column::Id)
                            .from(warehouse::Entity)
                            .and_where(warehouse::Column::StoreId.eq(store))
                            .to_owned(),
                    ),
                );
            }
            query.and(col("controls_stock").eq(true)).and(
                Func::coalesce([stock.into(), Expr::val(Decimal::ZERO)])
                    .lt(Expr::col(product::Column::MinStock)),
            );
        }
        Ok(())
    }
}

/// An image of the gallery of a product; the main image is Product.imagePath
pub static IMAGE: Spec = Spec {
    entity: "ProductImage",
    table: "product_image",
    permission: "products",
    trash_permission: None,
    guard: None,
    fields: &[
        field("productId", "product_id", Kind::Uuid).mode(Mode::ReadOnly),
        field("path", "path", Kind::Text).mode(Mode::Hidden),
        field("altText", "alt_text", Kind::Text).rules(&[max(255)]),
        field("sortOrder", "sort_order", Kind::Int).value(Default::Int(0)),
    ],
    children: &[],
    search: &[],
    extra: &[],
    hooks: &ImageHooks,
};

struct ImageHooks;

#[async_trait]
impl Hooks for ImageHooks {
    async fn present(
        &self,
        state: &AppState,
        _: &Caller,
        record: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        let path = record.text("path");
        view.insert("url".into(), json!(state.images.url(path)));
        view.insert("thumbUrl".into(), json!(state.images.thumbnail_url(path)));
        Ok(())
    }
}

async fn require_product(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<()> {
    if !resource::exists(&*state.db.read(caller.company()?).await?, &PRODUCT, id).await? {
        return Err(Problem::not_found().into());
    }
    Ok(())
}

async fn gallery_of(state: &AppState, caller: &Caller, id: Uuid) -> ApiResult<Vec<Value>> {
    let conn = state.db.read(caller.company()?).await?;
    let images = resource::records(&conn, &IMAGE, |q| {
        q.and_where(db::col("product_id").eq(id))
            .order_by(Alias::new("sort_order"), Order::Asc)
            .order_by(Alias::new("id"), Order::Asc);
    })
    .await?;
    drop(conn);
    let mut list = vec![];
    for image in &images {
        list.push(resource::present(state, caller, image).await?);
    }
    Ok(list)
}

// The product of a barcode or SKU (POS and scanner)
async fn lookup(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, &PRODUCT.action("read")).await?;
    let code = origin
        .param("code")
        .map(str::trim)
        .filter(|c| !c.is_empty())
        .ok_or_else(|| Problem::field("code", "Informe o código de barras ou o SKU."))?;
    let (barcode, sku) = (code.to_string(), code.to_uppercase());
    let conn = state.db.read(caller.company()?).await?;
    let found = resource::records(&conn, &PRODUCT, |q| {
        q.cond_where(
            Condition::any()
                .add(db::col("barcode").eq(barcode))
                .add(db::col("sku").eq(sku)),
        )
        .order_by_expr(col("barcode").is_null(), Order::Asc)
        .order_by(Alias::new("barcode"), Order::Asc)
        .limit(1);
    })
    .await?;
    drop(conn);
    let product = found.first().ok_or_else(Problem::not_found)?;
    Ok(http::ok(resource::present(&state, &caller, product).await?))
}

async fn put_image(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    Upload(bytes, _): Upload,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &PRODUCT.action("update")).await?;
    resource::replace_image(
        &state,
        &caller,
        &PRODUCT,
        "imagePath",
        "products",
        id,
        Some(bytes),
    )
    .await?;
    Ok(http::ok(
        resource::answer(&state, &caller, &PRODUCT, id).await?,
    ))
}

async fn delete_image(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &PRODUCT.action("update")).await?;
    resource::replace_image(&state, &caller, &PRODUCT, "imagePath", "products", id, None).await?;
    Ok(http::no_content())
}

// The gallery of the product, in order
async fn gallery(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &PRODUCT.action("read")).await?;
    require_product(&state, &caller, id).await?;
    Ok(http::ok(Value::Array(
        gallery_of(&state, &caller, id).await?,
    )))
}

// Adds the image in the file field to the end of the gallery
async fn add_image(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
    Path(id): Path<String>,
    Upload(bytes, fields): Upload,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &PRODUCT.action("update")).await?;
    require_product(&state, &caller, id).await?;
    let alt_text = fields
        .get("altText")
        .map(|t| t.trim().to_string())
        .filter(|t| !t.is_empty());
    let mut errors = Errors::new();
    validation::text(&mut errors, "altText", &alt_text, &[max(255)]);
    errors.check()?;
    let tenant = caller.company()?.to_string();
    let image_id = crate::core::ids::new_id();
    let (swap_state, user) = (state.clone(), caller.user_id);
    state
        .images
        .replace(
            &format!("{tenant}/products/{id}/gallery"),
            Some(bytes),
            |key| async move {
                let mut tx = Tx::begin(&swap_state, &tenant, user).await?;
                let last: Option<i32> = product_image::Entity::find()
                    .select_only()
                    .column_as(product_image::Column::SortOrder.max(), "last")
                    .filter(product_image::Column::ProductId.eq(id))
                    .into_tuple::<Option<i32>>()
                    .one(tx.db())
                    .await?
                    .flatten();
                let mut image = Record::empty(&IMAGE);
                image.id = Some(image_id);
                image.set("productId", Val::Uuid(id));
                image.set("path", key.map(Val::Text).unwrap_or(Val::Null));
                image.set("altText", alt_text.map(Val::Text).unwrap_or(Val::Null));
                image.set("sortOrder", Val::Int(last.map_or(0, |n| i64::from(n) + 1)));
                resource::insert(&mut tx, &mut image).await?;
                tx.commit().await?;
                Ok(None)
            },
        )
        .await?;
    let location = format!("{}/{image_id}", origin.url().trim_end_matches('/'));
    Ok(http::created(
        resource::answer(&state, &caller, &IMAGE, image_id).await?,
        &location,
    ))
}

async fn remove_image(
    State(state): State<AppState>,
    caller: Caller,
    Path((id, image)): Path<(String, String)>,
) -> ApiResult<Response> {
    let (id, image_id) = (http::path_id(&id)?, http::path_id(&image)?);
    caller.require(&state, &PRODUCT.action("update")).await?;
    let tenant = caller.company()?.to_string();
    let (swap_state, user) = (state.clone(), caller.user_id);
    state
        .images
        .replace("", None, |_| async move {
            let mut tx = Tx::begin(&swap_state, &tenant, user).await?;
            let image = resource::find(tx.db(), &IMAGE, image_id, true)
                .await?
                .filter(|i| i.uuid("productId") == Some(id))
                .ok_or_else(Problem::not_found)?;
            resource::delete(&mut tx, &image).await?;
            tx.commit().await?;
            Ok(image.text("path").map(str::to_string))
        })
        .await?;
    Ok(http::no_content())
}

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct ImageOrder {
    image_ids: Option<Vec<Uuid>>,
}

// Orders the gallery by the given image ids (all of them)
async fn order_images(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    let order: ImageOrder = body.parse("order")?;
    let Some(wanted) = order.image_ids else {
        return Err(Problem::field("imageIds", "não deve ser nulo").into());
    };
    caller.require(&state, &PRODUCT.action("update")).await?;
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let images = resource::records(tx.db(), &IMAGE, |q| {
        q.and_where(db::col("product_id").eq(id))
            .lock(LockType::Update);
    })
    .await?;
    let mut current: Vec<Uuid> = images.iter().map(Record::id).collect();
    let mut given = wanted.clone();
    current.sort();
    given.sort();
    if current != given {
        return Err(Problem::field(
            "imageIds",
            "Informe todas as imagens da galeria, uma vez cada.",
        )
        .into());
    }
    for image in &images {
        let position = wanted
            .iter()
            .position(|w| *w == image.id())
            .unwrap_or_default() as i64;
        let mut changed = image.clone();
        changed.set("sortOrder", Val::Int(position));
        resource::update(&mut tx, image, &mut changed).await?;
    }
    tx.commit().await?;
    Ok(http::ok(Value::Array(
        gallery_of(&state, &caller, id).await?,
    )))
}

// percent: price × (1 + value/100); fixed: price + value (value may be negative)
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase", default)]
struct BulkPriceRequest {
    product_ids: Option<Vec<Uuid>>,
    category_id: Option<Uuid>,
    mode: Option<String>,
    value: Option<Decimal>,
}

// Changes the sale price of the given products or of a category
async fn bulk_price(
    State(state): State<AppState>,
    caller: Caller,
    body: JsonBody,
) -> ApiResult<Response> {
    let request: BulkPriceRequest = body.parse("request")?;
    let mut errors = Errors::new();
    validation::text(
        &mut errors,
        "mode",
        &request.mode,
        &[Rule::NotNull, Rule::Pattern("percent|fixed", None)],
    );
    if request.value.is_none() {
        errors.add("value", "não deve ser nulo");
    }
    errors.check()?;
    caller.require(&state, &PRODUCT.action("update")).await?;
    let by_ids = request
        .product_ids
        .as_ref()
        .is_some_and(|ids| !ids.is_empty());
    if by_ids == request.category_id.is_some() {
        return Err(Problem::field("productIds", "Informe productIds ou categoryId.").into());
    }
    let (percent, value) = (
        request.mode.as_deref() == Some("percent"),
        request.value.unwrap_or_default(),
    );
    let mut tx = Tx::begin(&state, caller.company()?, caller.user_id).await?;
    let products = resource::records(tx.db(), &PRODUCT, |q| {
        match (&request.product_ids, request.category_id) {
            (Some(ids), _) if by_ids => {
                q.and_where(db::col("id").is_in(ids.clone()));
            }
            (_, Some(category)) => {
                q.and_where(in_category(category));
            }
            _ => {}
        }
        q.order_by(Alias::new("sku"), Order::Asc)
            .lock(LockType::Update);
    })
    .await?;
    for product in &products {
        let price = product.get("salePrice").as_decimal().unwrap_or_default();
        let next = if percent {
            price * (Decimal::ONE + value / Decimal::from(100))
        } else {
            price + value
        };
        if next < Decimal::ZERO {
            let sku = product.text("sku").unwrap_or("");
            return Err(
                Problem::field("value", format!("O preço de {sku} ficaria negativo.")).into(),
            );
        }
        let mut changed = product.clone();
        changed.set(
            "salePrice",
            Val::Decimal(next.round_dp_with_strategy(2, RoundingStrategy::MidpointAwayFromZero)),
        );
        resource::update(&mut tx, product, &mut changed).await?;
    }
    tx.commit().await?;
    Ok(http::json_response(
        StatusCode::OK,
        json!({"updated": products.len()}),
    ))
}

pub fn routes() -> Router<AppState> {
    let products = Router::new()
        .route("/lookup", get(lookup))
        .route("/bulk-price", post(bulk_price))
        .route("/{id}/image", put(put_image).delete(delete_image))
        .route("/{id}/images", get(gallery).post(add_image))
        .route("/{id}/images/order", put(order_images))
        .route("/{id}/images/{image_id}", delete(remove_image))
        .route("/{id}/stock", get(crate::stock::product_stock))
        .route("/{id}/movements", get(crate::stock::product_movements))
        .merge(resource::routes(&PRODUCT));
    Router::new().nest("/v1/products", products)
}
