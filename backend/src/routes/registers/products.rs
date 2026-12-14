use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Multipart, Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{delete, get, post, put},
};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::catalog::service_codes::find_service_code;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_gtin, new_id, now_utc},
    pagination::{PageQuery, PageResponse, search_pattern},
    storage::{read_multipart_file, read_multipart_with_fields},
};

pub const VIEW_COST: &str = "products.view_cost";
pub const PRODUCT_ENTITY: &str = "Product";
pub const PRODUCT_IMAGE_ENTITY: &str = "ProductImage";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/products", get(list_products).post(create_product))
        .route("/v1/products/lookup", get(lookup_product))
        .route("/v1/products/bulk-price", post(bulk_price))
        .route("/v1/products/trash", get(trash_products))
        .route(
            "/v1/products/{id}",
            get(get_product).put(update_product).delete(delete_product),
        )
        .route("/v1/products/{id}/restore", post(restore_product))
        .route("/v1/products/{id}/revisions", get(product_revisions))
        .route(
            "/v1/products/{id}/image",
            put(put_product_image).delete(delete_product_image),
        )
        .route(
            "/v1/products/{id}/images",
            get(list_product_images).post(add_product_image),
        )
        .route("/v1/products/{id}/images/order", put(order_product_images))
        .route(
            "/v1/products/{id}/images/{imageId}",
            delete(remove_product_image),
        )
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn fmt_dec(v: Decimal, dp: u32) -> String {
    let rounded = v.round_dp(dp);
    match dp {
        2 => format!("{rounded:.2}"),
        4 => format!("{rounded:.4}"),
        _ => rounded.to_string(),
    }
}

fn fmt_dec_opt(v: Option<Decimal>, dp: u32) -> Option<String> {
    v.map(|d| fmt_dec(d, dp))
}

#[derive(Debug, Clone, FromRow)]
pub struct ProductRow {
    pub id: Uuid,
    pub kind: String,
    pub sku: String,
    pub barcode: Option<String>,
    pub name: String,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub brand_id: Option<Uuid>,
    pub unit_id: Uuid,
    pub image_path: Option<String>,
    pub cost_price: Decimal,
    pub average_cost: Decimal,
    pub sale_price: Decimal,
    pub promo_price: Option<Decimal>,
    pub promo_starts_at: Option<DateTime<Utc>>,
    pub promo_ends_at: Option<DateTime<Utc>>,
    pub markup_percent: Option<Decimal>,
    pub controls_stock: bool,
    pub min_stock: Decimal,
    pub max_stock: Option<Decimal>,
    pub weight_kg: Option<Decimal>,
    pub width_cm: Option<Decimal>,
    pub height_cm: Option<Decimal>,
    pub depth_cm: Option<Decimal>,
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
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

const PRODUCT_COLS: &str = r#"
    id, kind, sku, barcode, name, description, category_id, brand_id, unit_id, image_path,
    cost_price, average_cost, sale_price, promo_price, promo_starts_at, promo_ends_at,
    markup_percent, controls_stock, min_stock, max_stock, weight_kg, width_cm, height_cm,
    depth_cm, location, ncm, cest, cfop_default, origin, cst_csosn, service_code,
    warranty_days, allow_fraction, tags, active, created_at, updated_at
"#;

#[derive(Debug, Clone, Serialize, ToSchema)]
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
    pub promo_starts_at: Option<DateTime<Utc>>,
    pub promo_ends_at: Option<DateTime<Utc>>,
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
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl ProductRow {
    pub fn to_view(&self, state: &AppState, can_view_cost: bool) -> ProductView {
        ProductView {
            id: self.id,
            kind: self.kind.clone(),
            sku: self.sku.clone(),
            barcode: self.barcode.clone(),
            name: self.name.clone(),
            description: self.description.clone(),
            category_id: self.category_id,
            brand_id: self.brand_id,
            unit_id: self.unit_id,
            cost_price: can_view_cost.then(|| fmt_dec(self.cost_price, 4)),
            average_cost: can_view_cost.then(|| fmt_dec(self.average_cost, 4)),
            sale_price: fmt_dec(self.sale_price, 2),
            promo_price: fmt_dec_opt(self.promo_price, 2),
            promo_starts_at: self.promo_starts_at,
            promo_ends_at: self.promo_ends_at,
            markup_percent: fmt_dec_opt(self.markup_percent, 4),
            controls_stock: self.controls_stock,
            min_stock: fmt_dec(self.min_stock, 4),
            max_stock: fmt_dec_opt(self.max_stock, 4),
            weight_kg: fmt_dec_opt(self.weight_kg, 4),
            width_cm: fmt_dec_opt(self.width_cm, 2),
            height_cm: fmt_dec_opt(self.height_cm, 2),
            depth_cm: fmt_dec_opt(self.depth_cm, 2),
            location: self.location.clone(),
            ncm: self.ncm.clone(),
            cest: self.cest.clone(),
            cfop_default: self.cfop_default.clone(),
            origin: self.origin,
            cst_csosn: self.cst_csosn.clone(),
            service_code: self.service_code.clone(),
            warranty_days: self.warranty_days,
            allow_fraction: self.allow_fraction,
            tags: self.tags.clone(),
            active: self.active,
            image_url: state.images.url(self.image_path.as_deref()),
            image_thumb_url: state.images.thumbnail_url(self.image_path.as_deref()),
            created_at: self.created_at,
            updated_at: self.updated_at,
        }
    }

    pub fn snapshot(&self) -> Value {
        json!({
            "id": self.id,
            "kind": self.kind,
            "sku": self.sku,
            "barcode": self.barcode,
            "name": self.name,
            "description": self.description,
            "categoryId": self.category_id,
            "brandId": self.brand_id,
            "unitId": self.unit_id,
            "imagePath": self.image_path,
            "costPrice": fmt_dec(self.cost_price, 4),
            "averageCost": fmt_dec(self.average_cost, 4),
            "salePrice": fmt_dec(self.sale_price, 2),
            "promoPrice": fmt_dec_opt(self.promo_price, 2),
            "promoStartsAt": self.promo_starts_at,
            "promoEndsAt": self.promo_ends_at,
            "markupPercent": fmt_dec_opt(self.markup_percent, 4),
            "controlsStock": self.controls_stock,
            "minStock": fmt_dec(self.min_stock, 4),
            "maxStock": fmt_dec_opt(self.max_stock, 4),
            "weightKg": fmt_dec_opt(self.weight_kg, 4),
            "widthCm": fmt_dec_opt(self.width_cm, 2),
            "heightCm": fmt_dec_opt(self.height_cm, 2),
            "depthCm": fmt_dec_opt(self.depth_cm, 2),
            "location": self.location,
            "ncm": self.ncm,
            "cest": self.cest,
            "cfopDefault": self.cfop_default,
            "origin": self.origin,
            "cstCsosn": self.cst_csosn,
            "serviceCode": self.service_code,
            "warrantyDays": self.warranty_days,
            "allowFraction": self.allow_fraction,
            "tags": self.tags,
            "active": self.active,
            "createdAt": self.created_at,
            "updatedAt": self.updated_at,
        })
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ProductRequest {
    pub kind: Option<String>,
    pub sku: Option<String>,
    pub barcode: Option<String>,
    pub name: Option<String>,
    pub description: Option<String>,
    pub category_id: Option<Uuid>,
    pub brand_id: Option<Uuid>,
    pub unit_id: Option<Uuid>,
    pub cost_price: Option<Decimal>,
    pub sale_price: Option<Decimal>,
    pub promo_price: Option<Decimal>,
    pub promo_starts_at: Option<DateTime<Utc>>,
    pub promo_ends_at: Option<DateTime<Utc>>,
    pub markup_percent: Option<Decimal>,
    pub controls_stock: Option<bool>,
    pub min_stock: Option<Decimal>,
    pub max_stock: Option<Decimal>,
    pub weight_kg: Option<Decimal>,
    pub width_cm: Option<Decimal>,
    pub height_cm: Option<Decimal>,
    pub depth_cm: Option<Decimal>,
    pub location: Option<String>,
    pub ncm: Option<String>,
    pub cest: Option<String>,
    pub cfop_default: Option<String>,
    pub origin: Option<i16>,
    pub cst_csosn: Option<String>,
    pub service_code: Option<String>,
    pub warranty_days: Option<i32>,
    pub allow_fraction: Option<bool>,
    pub tags: Option<Vec<String>>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct ProductQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub kind: Option<String>,
    pub active: Option<bool>,
    pub category_id: Option<Uuid>,
    pub brand_id: Option<Uuid>,
    pub low_stock: Option<bool>,
    pub store_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct LookupCodeQuery {
    pub code: Option<String>,
}

struct ValidProduct {
    kind: String,
    sku: String,
    barcode: Option<String>,
    name: String,
    description: Option<String>,
    category_id: Option<Uuid>,
    brand_id: Option<Uuid>,
    unit_id: Uuid,
    cost_price: Decimal,
    average_cost: Decimal,
    sale_price: Decimal,
    promo_price: Option<Decimal>,
    promo_starts_at: Option<DateTime<Utc>>,
    promo_ends_at: Option<DateTime<Utc>>,
    markup_percent: Option<Decimal>,
    controls_stock: bool,
    min_stock: Decimal,
    max_stock: Option<Decimal>,
    weight_kg: Option<Decimal>,
    width_cm: Option<Decimal>,
    height_cm: Option<Decimal>,
    depth_cm: Option<Decimal>,
    location: Option<String>,
    ncm: Option<String>,
    cest: Option<String>,
    cfop_default: Option<String>,
    origin: i16,
    cst_csosn: Option<String>,
    service_code: Option<String>,
    warranty_days: Option<i32>,
    allow_fraction: bool,
    tags: Vec<String>,
    active: bool,
}

async fn validate_product(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    caller: &Caller,
    req: &ProductRequest,
    existing: Option<&ProductRow>,
) -> AppResult<ValidProduct> {
    let mut errs = ValidationErrors::new();
    let kind = req.kind.as_deref().unwrap_or("product").to_string();
    if kind != "product" && kind != "service" {
        errs.add("kind", "deve ser product ou service");
    }
    let sku = trim_opt(req.sku.as_deref()).map(|s| s.to_uppercase());
    match &sku {
        None => errs.add("sku", "obrigatório"),
        Some(v) if v.chars().count() > 60 => errs.add("sku", "deve ter no máximo 60 caracteres"),
        _ => {}
    }
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    if req.unit_id.is_none() {
        errs.add("unitId", "não deve ser nulo");
    }
    let barcode = trim_opt(req.barcode.as_deref());
    if let Some(b) = &barcode {
        if !is_valid_gtin(b) {
            errs.add("barcode", "Código de barras (GTIN) inválido.");
        }
    }
    if let Some(desc) = req.description.as_deref() {
        if desc.chars().count() > 5000 {
            errs.add("description", "deve ter no máximo 5000 caracteres");
        }
    }
    if let Some(loc) = req.location.as_deref() {
        if loc.chars().count() > 100 {
            errs.add("location", "deve ter no máximo 100 caracteres");
        }
    }
    let ncm = trim_opt(req.ncm.as_deref());
    if let Some(n) = &ncm {
        if n.len() != 8 || !n.bytes().all(|b| b.is_ascii_digit()) {
            errs.add("ncm", "NCM deve ter 8 dígitos");
        }
    }
    let cest = trim_opt(req.cest.as_deref());
    if let Some(c) = &cest {
        if c.len() != 7 || !c.bytes().all(|b| b.is_ascii_digit()) {
            errs.add("cest", "CEST deve ter 7 dígitos");
        }
    }
    let cfop = trim_opt(req.cfop_default.as_deref());
    if let Some(c) = &cfop {
        if c.len() != 4 || !c.bytes().all(|b| b.is_ascii_digit()) {
            errs.add("cfopDefault", "CFOP deve ter 4 dígitos");
        }
    }
    let origin = req.origin.unwrap_or(0);
    if !(0..=8).contains(&origin) {
        errs.add("origin", "origem deve estar entre 0 e 8");
    }
    let cst = trim_opt(req.cst_csosn.as_deref());
    if let Some(c) = &cst {
        if c.chars().count() > 4 {
            errs.add("cstCsosn", "deve ter no máximo 4 caracteres");
        }
    }
    if let Some(w) = req.warranty_days {
        if w < 0 {
            errs.add("warrantyDays", "deve ser >= 0");
        }
    }

    let sale_price = req.sale_price.unwrap_or(Decimal::ZERO);
    if sale_price.is_sign_negative() {
        errs.add("salePrice", "deve ser >= 0");
    }
    if let Some(p) = req.promo_price {
        if p.is_sign_negative() {
            errs.add("promoPrice", "deve ser >= 0");
        }
    }
    if let Some(c) = req.cost_price {
        if c.is_sign_negative() {
            errs.add("costPrice", "deve ser >= 0");
        }
    }
    let min_stock = req.min_stock.unwrap_or(Decimal::ZERO);
    if min_stock.is_sign_negative() {
        errs.add("minStock", "deve ser >= 0");
    }
    if let Some(max_s) = req.max_stock {
        if max_s.is_sign_negative() {
            errs.add("maxStock", "deve ser >= 0");
        } else if max_s < min_stock {
            errs.add("maxStock", "O estoque máximo deve ser maior que o mínimo.");
        }
    }
    if let (Some(starts), Some(ends)) = (req.promo_starts_at, req.promo_ends_at) {
        if ends <= starts {
            errs.add("promoEndsAt", "O fim da promoção deve ser depois do início.");
        }
    }

    let mut service_code = None;
    if let Some(sc_raw) = trim_opt(req.service_code.as_deref()) {
        match find_service_code(&sc_raw) {
            Some(found) => service_code = Some(found.code),
            None => errs.add(
                "serviceCode",
                "Código de serviço fora da lista nacional da NFS-e (6 dígitos, como 14.01.01).",
            ),
        }
    }

    let mut tags = Vec::new();
    if let Some(list) = &req.tags {
        for (i, t) in list.iter().enumerate() {
            let trimmed = t.trim();
            if trimmed.is_empty() || trimmed.chars().count() > 50 {
                errs.add(format!("tags[{i}]"), "tag inválida (1 a 50 caracteres)");
            } else {
                tags.push(trimmed.to_string());
            }
        }
    }
    errs.check()?;

    let unit_id = req.unit_id.unwrap();
    let unit_ok: bool =
        sqlx::query_scalar("SELECT EXISTS (SELECT 1 FROM public.unit WHERE tenant_id = $1 AND id = $2)")
            .bind(tenant)
            .bind(unit_id)
            .fetch_one(&mut **tx)
            .await?;
    if !unit_ok {
        return Err(AppError::invalid("unitId", "Unidade não encontrada."));
    }
    if let Some(cat_id) = req.category_id {
        let cat_ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.product_category WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(cat_id)
        .fetch_one(&mut **tx)
        .await?;
        if !cat_ok {
            return Err(AppError::invalid("categoryId", "Categoria não encontrada."));
        }
    }
    if let Some(brand_id) = req.brand_id {
        let brand_ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.brand WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(brand_id)
        .fetch_one(&mut **tx)
        .await?;
        if !brand_ok {
            return Err(AppError::invalid("brandId", "Marca não encontrada."));
        }
    }

    let prev_cost = existing.map(|e| e.cost_price).unwrap_or(Decimal::ZERO);
    let prev_avg = existing.map(|e| e.average_cost).unwrap_or(Decimal::ZERO);
    let cost_price = if caller.can(VIEW_COST) {
        req.cost_price.unwrap_or(prev_cost).round_dp(4)
    } else {
        prev_cost
    };
    let controls_stock = if kind == "service" {
        false
    } else {
        req.controls_stock.unwrap_or(true)
    };

    Ok(ValidProduct {
        kind,
        sku: sku.unwrap(),
        barcode,
        name: name.unwrap(),
        description: trim_opt(req.description.as_deref()),
        category_id: req.category_id,
        brand_id: req.brand_id,
        unit_id,
        cost_price,
        average_cost: prev_avg,
        sale_price: sale_price.round_dp(2),
        promo_price: req.promo_price.map(|d| d.round_dp(2)),
        promo_starts_at: req.promo_starts_at,
        promo_ends_at: req.promo_ends_at,
        markup_percent: req.markup_percent.map(|d| d.round_dp(4)),
        controls_stock,
        min_stock: min_stock.round_dp(4),
        max_stock: req.max_stock.map(|d| d.round_dp(4)),
        weight_kg: req.weight_kg.map(|d| d.round_dp(4)),
        width_cm: req.width_cm.map(|d| d.round_dp(2)),
        height_cm: req.height_cm.map(|d| d.round_dp(2)),
        depth_cm: req.depth_cm.map(|d| d.round_dp(2)),
        location: trim_opt(req.location.as_deref()),
        ncm,
        cest,
        cfop_default: cfop,
        origin,
        cst_csosn: cst,
        service_code,
        warranty_days: req.warranty_days,
        allow_fraction: req.allow_fraction.unwrap_or(false),
        tags,
        active: req.active.unwrap_or(true),
    })
}

#[derive(Debug, sqlx::FromRow)]
struct ProductRowWithTotal {
    #[sqlx(flatten)]
    row: ProductRow,
    total_count: i64,
}

fn push_product_filters<'a>(
    qb: &mut sqlx::QueryBuilder<'a, sqlx::Postgres>,
    tenant: &'a str,
    kind: Option<&'a str>,
    active: Option<bool>,
    brand_id: Option<Uuid>,
    category_id: Option<Uuid>,
    q: &'a str,
    pat: &'a str,
    low_stock: bool,
    store_id: Option<Uuid>,
) {
    qb.push(" WHERE p.tenant_id = ");
    qb.push_bind(tenant);
    if let Some(k) = kind {
        qb.push(" AND p.kind = ");
        qb.push_bind(k);
    }
    if let Some(a) = active {
        qb.push(" AND p.active = ");
        qb.push_bind(a);
    }
    if let Some(bid) = brand_id {
        qb.push(" AND p.brand_id = ");
        qb.push_bind(bid);
    }
    if let Some(cid) = category_id {
        qb.push(" AND p.category_id IN (WITH RECURSIVE tree(id) AS (SELECT id FROM public.product_category WHERE tenant_id = ");
        qb.push_bind(tenant);
        qb.push(" AND id = ");
        qb.push_bind(cid);
        qb.push(" UNION SELECT c.id FROM public.product_category c JOIN tree t ON c.parent_id = t.id WHERE c.tenant_id = ");
        qb.push_bind(tenant);
        qb.push(") SELECT id FROM tree)");
    }
    if !q.is_empty() {
        qb.push(" AND (public.search_text(p.name) LIKE public.search_text(");
        qb.push_bind(pat);
        qb.push(") OR public.search_text(p.sku) LIKE public.search_text(");
        qb.push_bind(pat);
        qb.push(") OR public.search_text(COALESCE(p.barcode, '')) LIKE public.search_text(");
        qb.push_bind(pat);
        qb.push("))");
    }
    if low_stock {
        qb.push(" AND p.controls_stock AND COALESCE((SELECT SUM(b.quantity) FROM public.stock_balance b WHERE b.tenant_id = p.tenant_id AND b.product_id = p.id");
        if let Some(sid) = store_id {
            qb.push(" AND b.warehouse_id IN (SELECT w.id FROM public.warehouse w WHERE w.tenant_id = p.tenant_id AND w.store_id = ");
            qb.push_bind(sid);
            qb.push(")");
        }
        qb.push("), 0) < p.min_stock");
    }
}

#[utoipa::path(
    get,
    path = "/v1/products",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(ProductQuery),
    responses((status = 200, description = "Produtos e serviços", body = [ProductView]))
)]
pub async fn list_products(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<ProductQuery>,
) -> AppResult<PageResponse<ProductView>> {
    let tenant = caller.allow("products.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.as_deref().unwrap_or("").trim().to_string();
    let pat = if q.is_empty() { String::new() } else { search_pattern(&q) };
    let low_stock = query.low_stock.unwrap_or(false);

    // Single round-trip via COUNT(*) OVER() + only active SQL filter clauses.
    let mut qb = sqlx::QueryBuilder::<sqlx::Postgres>::new(format!(
        "SELECT {PRODUCT_COLS}, COUNT(*) OVER() AS total_count FROM public.product p"
    ));
    push_product_filters(
        &mut qb,
        tenant,
        query.kind.as_deref(),
        query.active,
        query.brand_id,
        query.category_id,
        &q,
        &pat,
        low_stock,
        query.store_id,
    );
    qb.push(" ORDER BY p.name, p.id LIMIT ");
    qb.push_bind(size);
    qb.push(" OFFSET ");
    qb.push_bind(page * size);

    let rows: Vec<ProductRowWithTotal> = qb.build_query_as().fetch_all(&state.db).await?;

    let total = if let Some(first) = rows.first() {
        first.total_count
    } else if page > 0 {
        let mut cqb =
            sqlx::QueryBuilder::<sqlx::Postgres>::new("SELECT COUNT(*) FROM public.product p");
        push_product_filters(
            &mut cqb,
            tenant,
            query.kind.as_deref(),
            query.active,
            query.brand_id,
            query.category_id,
            &q,
            &pat,
            low_stock,
            query.store_id,
        );
        cqb.build_query_scalar().fetch_one(&state.db).await?
    } else {
        0
    };

    let can_cost = caller.can(VIEW_COST);
    Ok(PageResponse {
        items: rows.iter().map(|r| r.row.to_view(&state, can_cost)).collect(),
        page,
        size,
        total,
        base_path: "/v1/products".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/products/lookup",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(LookupCodeQuery),
    responses((status = 200, description = "Produto por código de barras ou SKU", body = ProductView))
)]
pub async fn lookup_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<LookupCodeQuery>,
) -> AppResult<Json<ProductView>> {
    let tenant = caller.allow("products.read")?;
    let code = query.code.unwrap_or_default().trim().to_string();
    if code.is_empty() {
        return Err(AppError::invalid(
            "code",
            "Informe o código de barras ou o SKU.",
        ));
    }
    let sql = format!(
        r#"
        SELECT {PRODUCT_COLS} FROM public.product
        WHERE tenant_id = $1 AND (barcode = $2 OR sku = $3)
        ORDER BY barcode IS NULL, barcode
        LIMIT 1
        "#
    );
    let row: ProductRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(&code)
        .bind(code.to_uppercase())
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(row.to_view(&state, caller.can(VIEW_COST))))
}

#[utoipa::path(
    get,
    path = "/v1/products/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Produto encontrado", body = ProductView))
)]
pub async fn get_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ProductView>> {
    let tenant = caller.allow("products.read")?;
    let sql = format!("SELECT {PRODUCT_COLS} FROM public.product WHERE tenant_id = $1 AND id = $2");
    let row: ProductRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(row.to_view(&state, caller.can(VIEW_COST))))
}

#[utoipa::path(
    post,
    path = "/v1/products",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = ProductRequest,
    responses((status = 201, description = "Produto criado", body = ProductView))
)]
pub async fn create_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<ProductRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("products.create")?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let v = validate_product(&mut tx, tenant, &caller, &req, None).await?;

    let sql = format!(
        r#"
        INSERT INTO public.product (
            tenant_id, id, kind, sku, barcode, name, description, category_id, brand_id, unit_id,
            cost_price, average_cost, sale_price, promo_price, promo_starts_at, promo_ends_at,
            markup_percent, controls_stock, min_stock, max_stock, weight_kg, width_cm, height_cm,
            depth_cm, location, ncm, cest, cfop_default, origin, cst_csosn, service_code,
            warranty_days, allow_fraction, tags, active, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,
            $24,$25,$26,$27,$28,$29,$30,$31,$32,$33,$34,$35,$36,$37,$36,$37
        )
        RETURNING {PRODUCT_COLS}
        "#
    );
    let row: ProductRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(&v.kind)
        .bind(&v.sku)
        .bind(&v.barcode)
        .bind(&v.name)
        .bind(&v.description)
        .bind(v.category_id)
        .bind(v.brand_id)
        .bind(v.unit_id)
        .bind(v.cost_price)
        .bind(v.average_cost)
        .bind(v.sale_price)
        .bind(v.promo_price)
        .bind(v.promo_starts_at)
        .bind(v.promo_ends_at)
        .bind(v.markup_percent)
        .bind(v.controls_stock)
        .bind(v.min_stock)
        .bind(v.max_stock)
        .bind(v.weight_kg)
        .bind(v.width_cm)
        .bind(v.height_cm)
        .bind(v.depth_cm)
        .bind(&v.location)
        .bind(&v.ncm)
        .bind(&v.cest)
        .bind(&v.cfop_default)
        .bind(v.origin)
        .bind(&v.cst_csosn)
        .bind(&v.service_code)
        .bind(v.warranty_days)
        .bind(v.allow_fraction)
        .bind(&v.tags)
        .bind(v.active)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;

    let mut res = (
        StatusCode::CREATED,
        Json(row.to_view(&state, caller.can(VIEW_COST))),
    )
        .into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/products/{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    put,
    path = "/v1/products/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    request_body = ProductRequest,
    responses((status = 200, description = "Produto atualizado", body = ProductView))
)]
pub async fn update_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<ProductRequest>,
) -> AppResult<Json<ProductView>> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing_sql = format!(
        "SELECT {PRODUCT_COLS} FROM public.product WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let existing: ProductRow = sqlx::query_as(&existing_sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;

    let v = validate_product(&mut tx, tenant, &caller, &req, Some(&existing)).await?;
    let update_sql = format!(
        r#"
        UPDATE public.product
        SET kind = $3, sku = $4, barcode = $5, name = $6, description = $7, category_id = $8,
            brand_id = $9, unit_id = $10, cost_price = $11, sale_price = $12, promo_price = $13,
            promo_starts_at = $14, promo_ends_at = $15, markup_percent = $16, controls_stock = $17,
            min_stock = $18, max_stock = $19, weight_kg = $20, width_cm = $21, height_cm = $22,
            depth_cm = $23, location = $24, ncm = $25, cest = $26, cfop_default = $27, origin = $28,
            cst_csosn = $29, service_code = $30, warranty_days = $31, allow_fraction = $32,
            tags = $33, active = $34, updated_at = $35, updated_by = $36
        WHERE tenant_id = $1 AND id = $2
        RETURNING {PRODUCT_COLS}
        "#
    );
    let row: ProductRow = sqlx::query_as(&update_sql)
        .bind(tenant)
        .bind(id)
        .bind(&v.kind)
        .bind(&v.sku)
        .bind(&v.barcode)
        .bind(&v.name)
        .bind(&v.description)
        .bind(v.category_id)
        .bind(v.brand_id)
        .bind(v.unit_id)
        .bind(v.cost_price)
        .bind(v.sale_price)
        .bind(v.promo_price)
        .bind(v.promo_starts_at)
        .bind(v.promo_ends_at)
        .bind(v.markup_percent)
        .bind(v.controls_stock)
        .bind(v.min_stock)
        .bind(v.max_stock)
        .bind(v.weight_kg)
        .bind(v.width_cm)
        .bind(v.height_cm)
        .bind(v.depth_cm)
        .bind(&v.location)
        .bind(&v.ncm)
        .bind(&v.cest)
        .bind(&v.cfop_default)
        .bind(v.origin)
        .bind(&v.cst_csosn)
        .bind(&v.service_code)
        .bind(v.warranty_days)
        .bind(v.allow_fraction)
        .bind(&v.tags)
        .bind(v.active)
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_ENTITY,
        row.id,
        REV_MOD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row.to_view(&state, caller.can(VIEW_COST))))
}

#[utoipa::path(
    delete,
    path = "/v1/products/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 204, description = "Produto excluído"))
)]
pub async fn delete_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("products.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!(
        "SELECT {PRODUCT_COLS} FROM public.product WHERE tenant_id = $1 AND id = $2 FOR UPDATE"
    );
    let row: ProductRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(AppError::not_found)?;

    let gallery: Vec<ProductImageRow> = sqlx::query_as(
        "SELECT id, product_id, path, alt_text, sort_order, created_at, updated_at FROM public.product_image WHERE tenant_id = $1 AND product_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *tx)
    .await?;

    let mut rev_id = None;
    for img in &gallery {
        sqlx::query("DELETE FROM public.product_image WHERE tenant_id = $1 AND id = $2")
            .bind(tenant)
            .bind(img.id)
            .execute(&mut *tx)
            .await?;
        record_audit(
            &mut tx,
            &mut rev_id,
            tenant,
            Some(caller.user_id),
            now,
            PRODUCT_IMAGE_ENTITY,
            img.id,
            REV_DEL,
            &img.snapshot(),
        )
        .await?;
    }

    sqlx::query("DELETE FROM public.product WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_ENTITY,
        row.id,
        REV_DEL,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/products/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Produtos na lixeira", body = [RevisionView]))
)]
pub async fn trash_products(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("products.trash")?;
    let (page, size) = query.paging()?;
    let (mut items, total) = list_trash(&state.db, tenant, PRODUCT_ENTITY, page, size).await?;
    if !caller.can(VIEW_COST) {
        for rev in &mut items {
            if let Some(obj) = rev.data.as_object_mut() {
                obj.insert("costPrice".into(), Value::Null);
                obj.insert("averageCost".into(), Value::Null);
            }
        }
    }
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/products/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/products/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Produto restaurado", body = ProductView))
)]
pub async fn restore_product(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<ProductView>> {
    let tenant = caller.allow("products.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let last: Option<(i16, Value)> = sqlx::query_as(
        r#"
        SELECT rev_type, data FROM public.audit_record
        WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3
        ORDER BY revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(PRODUCT_ENTITY)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some((rev_type, d)) = last else {
        return Err(AppError::not_found());
    };
    if rev_type != REV_DEL {
        return Err(AppError::conflict("conflict", "Este registro não está na lixeira."));
    }

    let gs = |k: &str| d.get(k).and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let gu = |k: &str| gs(k).and_then(|s| Uuid::parse_str(&s).ok());
    let gd = |k: &str| gs(k).and_then(|s| s.parse::<Decimal>().ok());
    let gdt = |k: &str| gs(k).and_then(|s| s.parse::<DateTime<Utc>>().ok());
    let tags: Vec<String> = d
        .get("tags")
        .and_then(|v| v.as_array())
        .map(|a| a.iter().filter_map(|x| x.as_str().map(ToOwned::to_owned)).collect())
        .unwrap_or_default();

    let sql = format!(
        r#"
        INSERT INTO public.product (
            tenant_id, id, kind, sku, barcode, name, description, category_id, brand_id, unit_id,
            image_path, cost_price, average_cost, sale_price, promo_price, promo_starts_at, promo_ends_at,
            markup_percent, controls_stock, min_stock, max_stock, weight_kg, width_cm, height_cm,
            depth_cm, location, ncm, cest, cfop_default, origin, cst_csosn, service_code,
            warranty_days, allow_fraction, tags, active, created_at, created_by, updated_at, updated_by
        )
        VALUES (
            $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,
            $24,$25,$26,$27,$28,$29,$30,$31,$32,$33,$34,$35,$36,$37,$38,$37,$38
        )
        RETURNING {PRODUCT_COLS}
        "#
    );
    let row: ProductRow = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(gs("kind").unwrap_or_else(|| "product".to_string()))
        .bind(gs("sku").unwrap_or_default())
        .bind(gs("barcode"))
        .bind(gs("name").unwrap_or_default())
        .bind(gs("description"))
        .bind(gu("categoryId"))
        .bind(gu("brandId"))
        .bind(gu("unitId").ok_or_else(|| AppError::invalid("unitId", "Unidade inválida."))?)
        .bind(gs("imagePath"))
        .bind(gd("costPrice").unwrap_or(Decimal::ZERO))
        .bind(gd("averageCost").unwrap_or(Decimal::ZERO))
        .bind(gd("salePrice").unwrap_or(Decimal::ZERO))
        .bind(gd("promoPrice"))
        .bind(gdt("promoStartsAt"))
        .bind(gdt("promoEndsAt"))
        .bind(gd("markupPercent"))
        .bind(d.get("controlsStock").and_then(|v| v.as_bool()).unwrap_or(true))
        .bind(gd("minStock").unwrap_or(Decimal::ZERO))
        .bind(gd("maxStock"))
        .bind(gd("weightKg"))
        .bind(gd("widthCm"))
        .bind(gd("heightCm"))
        .bind(gd("depthCm"))
        .bind(gs("location"))
        .bind(gs("ncm"))
        .bind(gs("cest"))
        .bind(gs("cfopDefault"))
        .bind(d.get("origin").and_then(|v| v.as_i64()).unwrap_or(0) as i16)
        .bind(gs("cstCsosn"))
        .bind(gs("serviceCode"))
        .bind(d.get("warrantyDays").and_then(|v| v.as_i64()).map(|n| n as i32))
        .bind(d.get("allowFraction").and_then(|v| v.as_bool()).unwrap_or(false))
        .bind(&tags)
        .bind(d.get("active").and_then(|v| v.as_bool()).unwrap_or(true))
        .bind(now)
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row.to_view(&state, caller.can(VIEW_COST))))
}

#[utoipa::path(
    get,
    path = "/v1/products/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Histórico do produto", body = [RevisionView]))
)]
pub async fn product_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("products.audit")?;
    let mut revs = list_revisions(&state.db, tenant, PRODUCT_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    if !caller.can(VIEW_COST) {
        for rev in &mut revs {
            if let Some(obj) = rev.data.as_object_mut() {
                obj.insert("costPrice".into(), Value::Null);
                obj.insert("averageCost".into(), Value::Null);
            }
        }
    }
    Ok(Json(revs))
}

// ---- Main image & Gallery

#[derive(Debug, Clone, FromRow)]
struct ProductImageRow {
    id: Uuid,
    product_id: Uuid,
    path: Option<String>,
    alt_text: Option<String>,
    sort_order: i32,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ProductImageView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub alt_text: Option<String>,
    pub sort_order: i32,
    pub url: Option<String>,
    pub thumb_url: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl ProductImageRow {
    fn to_view(&self, state: &AppState) -> ProductImageView {
        ProductImageView {
            id: self.id,
            product_id: self.product_id,
            alt_text: self.alt_text.clone(),
            sort_order: self.sort_order,
            url: state.images.url(self.path.as_deref()),
            thumb_url: state.images.thumbnail_url(self.path.as_deref()),
            created_at: self.created_at,
            updated_at: self.updated_at,
        }
    }

    fn snapshot(&self) -> Value {
        json!({
            "id": self.id,
            "productId": self.product_id,
            "path": self.path,
            "altText": self.alt_text,
            "sortOrder": self.sort_order,
            "createdAt": self.created_at,
            "updatedAt": self.updated_at,
        })
    }
}

#[utoipa::path(
    put,
    path = "/v1/products/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Imagem principal atualizada", body = ProductView))
)]
pub async fn put_product_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    multipart: Multipart,
) -> AppResult<Json<ProductView>> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let (data, _) = read_multipart_file(multipart).await?;
    let prefix = format!("{tenant}/products/{id}");
    let new_key = state.images.upload_image(&prefix, data).await?;

    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.product WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        state.images.delete(&new_key).await;
        return Err(AppError::not_found());
    };
    let sql = format!(
        "UPDATE public.product SET image_path = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2 RETURNING {PRODUCT_COLS}"
    );
    let row: ProductRow = match sqlx::query_as(&sql)
        .bind(tenant)
        .bind(id)
        .bind(&new_key)
        .bind(now_utc())
        .bind(caller.user_id)
        .fetch_one(&mut *tx)
        .await
    {
        Ok(r) => r,
        Err(err) => {
            state.images.delete(&new_key).await;
            return Err(err.into());
        }
    };
    if let Err(err) = tx.commit().await {
        state.images.delete(&new_key).await;
        return Err(err.into());
    }
    if let Some(old) = old_path {
        state.images.delete(&old).await;
    }
    Ok(Json(row.to_view(&state, caller.can(VIEW_COST))))
}

#[utoipa::path(
    delete,
    path = "/v1/products/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 204, description = "Imagem principal removida"))
)]
pub async fn delete_product_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.product WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        return Err(AppError::not_found());
    };
    sqlx::query(
        "UPDATE public.product SET image_path = NULL, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .bind(now_utc())
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;
    tx.commit().await?;
    if let Some(old) = old_path {
        state.images.delete(&old).await;
    }
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/products/{id}/images",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Galeria de imagens do produto", body = [ProductImageView]))
)]
pub async fn list_product_images(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<ProductImageView>>> {
    let tenant = caller.allow("products.read")?;
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.product WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }
    let rows: Vec<ProductImageRow> = sqlx::query_as(
        r#"
        SELECT id, product_id, path, alt_text, sort_order, created_at, updated_at
        FROM public.product_image
        WHERE tenant_id = $1 AND product_id = $2
        ORDER BY sort_order, id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&state.db)
    .await?;
    Ok(Json(rows.iter().map(|r| r.to_view(&state)).collect()))
}

#[utoipa::path(
    post,
    path = "/v1/products/{id}/images",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 201, description = "Imagem adicionada à galeria", body = ProductImageView))
)]
pub async fn add_product_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    multipart: Multipart,
) -> AppResult<Response> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let (data, _, fields) = read_multipart_with_fields(multipart).await?;

    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.product WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }

    let alt_text = fields
        .get("altText")
        .map(|s| s.trim())
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned);
    if let Some(t) = &alt_text {
        if t.chars().count() > 255 {
            return Err(AppError::invalid("altText", "deve ter no máximo 255 caracteres"));
        }
    }

    let prefix = format!("{tenant}/products/{id}/gallery");
    let key = state.images.upload_image(&prefix, data).await?;
    let image_id = new_id();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let last_order: Option<i32> = sqlx::query_scalar(
        "SELECT MAX(sort_order) FROM public.product_image WHERE tenant_id = $1 AND product_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    let sort_order = last_order.map(|n| n + 1).unwrap_or(0);

    let row: ProductImageRow = match sqlx::query_as(
        r#"
        INSERT INTO public.product_image (tenant_id, id, product_id, path, alt_text, sort_order, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $7, $8)
        RETURNING id, product_id, path, alt_text, sort_order, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(image_id)
    .bind(id)
    .bind(&key)
    .bind(&alt_text)
    .bind(sort_order)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await
    {
        Ok(r) => r,
        Err(err) => {
            state.images.delete(&key).await;
            return Err(err.into());
        }
    };

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_IMAGE_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    if let Err(err) = tx.commit().await {
        state.images.delete(&key).await;
        return Err(err.into());
    }

    let mut res = (StatusCode::CREATED, Json(row.to_view(&state))).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/products/{id}/images/{image_id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct OrderProductImagesRequest {
    pub image_ids: Option<Vec<Uuid>>,
}

#[utoipa::path(
    put,
    path = "/v1/products/{id}/images/order",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    request_body = OrderProductImagesRequest,
    responses((status = 200, description = "Galeria reordenada", body = [ProductImageView]))
)]
pub async fn order_product_images(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<OrderProductImagesRequest>,
) -> AppResult<Json<Vec<ProductImageView>>> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let Some(wanted) = req.image_ids else {
        return Err(AppError::invalid("imageIds", "não deve ser nulo"));
    };

    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.product WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&state.db)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let rows: Vec<ProductImageRow> = sqlx::query_as(
        r#"
        SELECT id, product_id, path, alt_text, sort_order, created_at, updated_at
        FROM public.product_image
        WHERE tenant_id = $1 AND product_id = $2
        ORDER BY id FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&mut *tx)
    .await?;

    let mut cur_sorted: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut given_sorted = wanted.clone();
    cur_sorted.sort();
    given_sorted.sort();
    if cur_sorted != given_sorted {
        return Err(AppError::invalid(
            "imageIds",
            "Informe todas as imagens da galeria, uma vez cada.",
        ));
    }

    for (idx, &img_id) in wanted.iter().enumerate() {
        sqlx::query(
            "UPDATE public.product_image SET sort_order = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(img_id)
        .bind(idx as i32)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
    }
    tx.commit().await?;
    list_product_images(caller, State(state), Path(id)).await
}

#[utoipa::path(
    delete,
    path = "/v1/products/{id}/images/{imageId}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(
        ("id" = Uuid, Path, description = "ID do produto"),
        ("imageId" = Uuid, Path, description = "ID da imagem")
    ),
    responses((status = 204, description = "Imagem removida"))
)]
pub async fn remove_product_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path((id, image_id)): Path<(Uuid, Uuid)>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: ProductImageRow = sqlx::query_as(
        r#"
        SELECT id, product_id, path, alt_text, sort_order, created_at, updated_at
        FROM public.product_image
        WHERE tenant_id = $1 AND id = $2 AND product_id = $3
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(image_id)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    sqlx::query("DELETE FROM public.product_image WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(image_id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PRODUCT_IMAGE_ENTITY,
        row.id,
        REV_DEL,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    if let Some(p) = row.path {
        state.images.delete(&p).await;
    }
    Ok(StatusCode::NO_CONTENT)
}

// ---- Bulk price update

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct BulkPriceRequest {
    pub product_ids: Option<Vec<Uuid>>,
    pub category_id: Option<Uuid>,
    pub mode: Option<String>,
    pub value: Option<Decimal>,
}

#[derive(Debug, Serialize, ToSchema)]
pub struct BulkPriceResponse {
    pub updated: usize,
}

#[utoipa::path(
    post,
    path = "/v1/products/bulk-price",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = BulkPriceRequest,
    responses((status = 200, description = "Preços atualizados em lote", body = BulkPriceResponse))
)]
pub async fn bulk_price(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<BulkPriceRequest>,
) -> AppResult<Json<BulkPriceResponse>> {
    let tenant = caller.allow("products.update")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    let mode = req.mode.as_deref().unwrap_or_default();
    if mode != "percent" && mode != "fixed" {
        errs.add("mode", "deve ser percent ou fixed");
    }
    if req.value.is_none() {
        errs.add("value", "não deve ser nulo");
    }
    errs.check()?;

    let by_ids = req.product_ids.as_ref().is_some_and(|v| !v.is_empty());
    if by_ids == req.category_id.is_some() {
        return Err(AppError::invalid(
            "productIds",
            "Informe productIds ou categoryId.",
        ));
    }

    let is_percent = mode == "percent";
    let value = req.value.unwrap();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let rows: Vec<ProductRow> = if by_ids {
        let ids = req.product_ids.unwrap();
        let sql = format!(
            "SELECT {PRODUCT_COLS} FROM public.product WHERE tenant_id = $1 AND id = ANY($2) ORDER BY id FOR UPDATE"
        );
        sqlx::query_as(&sql)
            .bind(tenant)
            .bind(&ids)
            .fetch_all(&mut *tx)
            .await?
    } else {
        let cat = req.category_id.unwrap();
        let sql = format!(
            r#"
            SELECT {PRODUCT_COLS} FROM public.product
            WHERE tenant_id = $1 AND category_id IN (
                WITH RECURSIVE tree(id) AS (
                    SELECT id FROM public.product_category WHERE tenant_id = $1 AND id = $2
                    UNION
                    SELECT c.id FROM public.product_category c JOIN tree t ON c.parent_id = t.id WHERE c.tenant_id = $1
                ) SELECT id FROM tree
            )
            ORDER BY id FOR UPDATE
            "#
        );
        sqlx::query_as(&sql)
            .bind(tenant)
            .bind(cat)
            .fetch_all(&mut *tx)
            .await?
    };

    let mut rev_id = None;
    for mut p in rows.clone() {
        let next = if is_percent {
            p.sale_price * (Decimal::ONE + value / Decimal::from(100))
        } else {
            p.sale_price + value
        };
        if next.is_sign_negative() {
            return Err(AppError::invalid(
                "value",
                format!("O preço de {} ficaria negativo.", p.sku),
            ));
        }
        p.sale_price = next.round_dp(2);
        sqlx::query(
            "UPDATE public.product SET sale_price = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(p.id)
        .bind(p.sale_price)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        record_audit(
            &mut tx,
            &mut rev_id,
            tenant,
            Some(caller.user_id),
            now,
            PRODUCT_ENTITY,
            p.id,
            REV_MOD,
            &p.snapshot(),
        )
        .await?;
    }
    tx.commit().await?;
    Ok(Json(BulkPriceResponse {
        updated: rows.len(),
    }))
}
