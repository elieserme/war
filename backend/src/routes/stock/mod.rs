pub mod documents;
pub mod service;

use std::collections::BTreeMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::StatusCode,
    routing::{get, post},
};
use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgPool};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, start_of_day_brt},
    pagination::{PageResponse, search_pattern},
};
use crate::routes::registers::products::VIEW_COST;
use crate::routes::stock::service::{
    DIR_IN, DIR_OUT, StockLine, StockSource, insufficient_stock_err, load_product, lock_balance,
    move_lines, require_warehouse,
};

const MAX_PRODUCT_IDS_FILTER: usize = 100;

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/stock/balances", get(list_balances))
        .route("/v1/stock/movements", get(list_movements))
        .route("/v1/stock/adjustments", post(create_adjustment))
        .route("/v1/stock/movements/{id}/reverse", post(reverse_movement))
        .route("/v1/products/{id}/stock", get(product_stock))
        .route("/v1/products/{id}/movements", get(product_movements))
        .merge(documents::routes())
}

fn fmt_dec(v: Decimal, dp: u32) -> String {
    let r = v.round_dp(dp);
    if dp == 2 {
        format!("{r:.2}")
    } else {
        format!("{r:.4}")
    }
}

#[derive(Debug, FromRow)]
struct BalanceQueryRow {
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

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StockBalanceView {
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
    pub last_movement_at: Option<DateTime<Utc>>,
}

impl BalanceQueryRow {
    fn to_view(&self, with_cost: bool) -> StockBalanceView {
        StockBalanceView {
            product_id: self.product_id,
            sku: self.sku.clone(),
            name: self.name.clone(),
            warehouse_id: self.warehouse_id,
            warehouse_code: self.warehouse_code.clone(),
            warehouse_name: self.warehouse_name.clone(),
            store_id: self.store_id,
            quantity: fmt_dec(self.quantity, 4),
            reserved: fmt_dec(self.reserved_quantity, 4),
            available: fmt_dec(self.quantity - self.reserved_quantity, 4),
            average_cost: with_cost.then(|| fmt_dec(self.average_cost, 4)),
            min_stock: fmt_dec(self.min_stock, 4),
            last_movement_at: self.last_movement_at,
        }
    }
}

#[derive(Debug, FromRow)]
struct MovementQueryRow {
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
    occurred_at: DateTime<Utc>,
    created_by: Option<Uuid>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StockMovementView {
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
    pub occurred_at: DateTime<Utc>,
    pub created_by: Option<Uuid>,
}

impl MovementQueryRow {
    fn to_view(&self, with_cost: bool) -> StockMovementView {
        StockMovementView {
            id: self.id,
            product_id: self.product_id,
            sku: self.sku.clone(),
            name: self.name.clone(),
            warehouse_id: self.warehouse_id,
            warehouse_code: self.warehouse_code.clone(),
            direction: self.direction.clone(),
            reason: self.reason.clone(),
            quantity: fmt_dec(self.quantity, 4),
            unit_cost: with_cost.then(|| fmt_dec(self.unit_cost, 4)),
            total_cost: with_cost.then(|| fmt_dec(self.total_cost, 2)),
            balance_after: fmt_dec(self.balance_after, 4),
            average_cost_after: with_cost.then(|| fmt_dec(self.average_cost_after, 4)),
            source_type: self.source_type.clone(),
            source_id: self.source_id,
            reversal_of: self.reversal_of,
            notes: self.notes.clone(),
            occurred_at: self.occurred_at,
            created_by: self.created_by,
        }
    }
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct BalancesQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub warehouse_id: Option<Uuid>,
    pub store_id: Option<Uuid>,
    pub category_id: Option<Uuid>,
    pub product_id: Option<String>,
    pub q: Option<String>,
    pub below_min: Option<bool>,
    pub non_zero: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct MovementsQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub product_id: Option<Uuid>,
    pub warehouse_id: Option<Uuid>,
    pub reason: Option<String>,
    pub direction: Option<String>,
    pub source_type: Option<String>,
    pub source_id: Option<Uuid>,
    pub date_from: Option<NaiveDate>,
    pub date_to: Option<NaiveDate>,
}

async fn fetch_movements_by_ids(
    pool: &PgPool,
    tenant: &str,
    ids: &[Uuid],
    with_cost: bool,
) -> AppResult<Vec<StockMovementView>> {
    if ids.is_empty() {
        return Ok(vec![]);
    }
    let rows: Vec<MovementQueryRow> = sqlx::query_as(
        r#"
        SELECT m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code AS warehouse_code,
               m.direction, m.reason, m.quantity, m.unit_cost, m.total_cost, m.balance_after,
               m.average_cost_after, m.source_type, m.source_id, m.reversal_of, m.notes,
               m.occurred_at, m.created_by
        FROM public.stock_movement m
        JOIN public.product p ON p.tenant_id = m.tenant_id AND p.id = m.product_id
        JOIN public.warehouse w ON w.tenant_id = m.tenant_id AND w.id = m.warehouse_id
        WHERE m.tenant_id = $1 AND m.id = ANY($2)
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(pool)
    .await?;

    let mut ordered = Vec::with_capacity(ids.len());
    for &id in ids {
        if let Some(r) = rows.iter().find(|r| r.id == id) {
            ordered.push(r.to_view(with_cost));
        }
    }
    Ok(ordered)
}

#[utoipa::path(
    get,
    path = "/v1/stock/balances",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(BalancesQuery),
    responses((status = 200, description = "Saldos de estoque", body = [StockBalanceView]))
)]
pub async fn list_balances(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<BalancesQuery>,
) -> AppResult<PageResponse<StockBalanceView>> {
    let tenant = caller.allow("stock.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }

    let mut product_ids: Option<Vec<Uuid>> = None;
    if let Some(raw) = query.product_id.as_deref() {
        let mut parsed = Vec::new();
        for part in raw.split(',').map(str::trim).filter(|s| !s.is_empty()) {
            let pid = Uuid::parse_str(part)
                .map_err(|_| AppError::bad_request("Valor inválido no filtro 'productId'."))?;
            parsed.push(pid);
        }
        if parsed.len() > MAX_PRODUCT_IDS_FILTER {
            return Err(AppError::bad_request(format!(
                "No máximo {MAX_PRODUCT_IDS_FILTER} valores no filtro 'productId'."
            )));
        }
        if !parsed.is_empty() {
            product_ids = Some(parsed);
        }
    }

    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);
    let below_min = query.below_min.unwrap_or(false);
    let non_zero = query.non_zero.unwrap_or(false);

    let where_sql = r#"
        FROM public.stock_balance b
        JOIN public.product p ON p.tenant_id = b.tenant_id AND p.id = b.product_id
        JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
        WHERE b.tenant_id = $1
          AND ($2::uuid IS NULL OR b.warehouse_id = $2)
          AND ($3::uuid IS NULL OR w.store_id = $3)
          AND ($4::uuid[] IS NULL OR b.product_id = ANY($4))
          AND ($5::uuid IS NULL OR p.category_id IN (
              WITH RECURSIVE tree(id) AS (
                  SELECT id FROM public.product_category WHERE tenant_id = $1 AND id = $5
                  UNION
                  SELECT c.id FROM public.product_category c JOIN tree t ON c.parent_id = t.id WHERE c.tenant_id = $1
              ) SELECT id FROM tree
          ))
          AND ($6 = '' OR public.search_text(p.name) LIKE public.search_text($7)
               OR public.search_text(p.sku) LIKE public.search_text($7)
               OR public.search_text(COALESCE(p.barcode, '')) LIKE public.search_text($7))
          AND (NOT $8 OR b.quantity < p.min_stock)
          AND (NOT $9 OR b.quantity <> 0)
    "#;

    let total: i64 = sqlx::query_scalar(&format!("SELECT COUNT(*) {where_sql}"))
        .bind(tenant)
        .bind(query.warehouse_id)
        .bind(query.store_id)
        .bind(&product_ids)
        .bind(query.category_id)
        .bind(&q)
        .bind(&pat)
        .bind(below_min)
        .bind(non_zero)
        .fetch_one(&state.db)
        .await?;

    let rows: Vec<BalanceQueryRow> = sqlx::query_as(&format!(
        r#"
        SELECT b.product_id, p.sku, p.name, b.warehouse_id, w.code AS warehouse_code,
               w.name AS warehouse_name, w.store_id, b.quantity, b.reserved_quantity,
               b.average_cost, p.min_stock, b.last_movement_at
        {where_sql}
        ORDER BY p.name, w.code, b.id
        LIMIT $10 OFFSET $11
        "#
    ))
    .bind(tenant)
    .bind(query.warehouse_id)
    .bind(query.store_id)
    .bind(&product_ids)
    .bind(query.category_id)
    .bind(&q)
    .bind(&pat)
    .bind(below_min)
    .bind(non_zero)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let with_cost = caller.can(VIEW_COST);
    Ok(PageResponse {
        items: rows.iter().map(|r| r.to_view(with_cost)).collect(),
        page,
        size,
        total,
        base_path: "/v1/stock/balances".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/stock/movements",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(MovementsQuery),
    responses((status = 200, description = "Movimentações de estoque (kardex)", body = [StockMovementView]))
)]
pub async fn list_movements(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<MovementsQuery>,
) -> AppResult<PageResponse<StockMovementView>> {
    let tenant = caller.allow("stock.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let from_ts = query.date_from.map(start_of_day_brt);
    let to_ts = query
        .date_to
        .and_then(|d| d.succ_opt())
        .map(start_of_day_brt);

    let where_sql = r#"
        FROM public.stock_movement m
        JOIN public.product p ON p.tenant_id = m.tenant_id AND p.id = m.product_id
        JOIN public.warehouse w ON w.tenant_id = m.tenant_id AND w.id = m.warehouse_id
        WHERE m.tenant_id = $1
          AND ($2::uuid IS NULL OR m.product_id = $2)
          AND ($3::uuid IS NULL OR m.warehouse_id = $3)
          AND ($4::text IS NULL OR m.reason = $4)
          AND ($5::text IS NULL OR m.direction = $5)
          AND ($6::text IS NULL OR m.source_type = $6)
          AND ($7::uuid IS NULL OR m.source_id = $7)
          AND ($8::timestamptz IS NULL OR m.occurred_at >= $8)
          AND ($9::timestamptz IS NULL OR m.occurred_at < $9)
    "#;

    let total: i64 = sqlx::query_scalar(&format!("SELECT COUNT(*) {where_sql}"))
        .bind(tenant)
        .bind(query.product_id)
        .bind(query.warehouse_id)
        .bind(&query.reason)
        .bind(&query.direction)
        .bind(&query.source_type)
        .bind(query.source_id)
        .bind(from_ts)
        .bind(to_ts)
        .fetch_one(&state.db)
        .await?;

    let rows: Vec<MovementQueryRow> = sqlx::query_as(&format!(
        r#"
        SELECT m.id, m.product_id, p.sku, p.name, m.warehouse_id, w.code AS warehouse_code,
               m.direction, m.reason, m.quantity, m.unit_cost, m.total_cost, m.balance_after,
               m.average_cost_after, m.source_type, m.source_id, m.reversal_of, m.notes,
               m.occurred_at, m.created_by
        {where_sql}
        ORDER BY m.occurred_at DESC, m.id DESC
        LIMIT $10 OFFSET $11
        "#
    ))
    .bind(tenant)
    .bind(query.product_id)
    .bind(query.warehouse_id)
    .bind(&query.reason)
    .bind(&query.direction)
    .bind(&query.source_type)
    .bind(query.source_id)
    .bind(from_ts)
    .bind(to_ts)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let with_cost = caller.can(VIEW_COST);
    Ok(PageResponse {
        items: rows.iter().map(|r| r.to_view(with_cost)).collect(),
        page,
        size,
        total,
        base_path: "/v1/stock/movements".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/products/{id}/stock",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto")),
    responses((status = 200, description = "Saldos do produto por depósito", body = [StockBalanceView]))
)]
pub async fn product_stock(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<StockBalanceView>>> {
    let tenant = caller.allow("stock.read")?;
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

    let rows: Vec<BalanceQueryRow> = sqlx::query_as(
        r#"
        SELECT b.product_id, p.sku, p.name, b.warehouse_id, w.code AS warehouse_code,
               w.name AS warehouse_name, w.store_id, b.quantity, b.reserved_quantity,
               b.average_cost, p.min_stock, b.last_movement_at
        FROM public.stock_balance b
        JOIN public.product p ON p.tenant_id = b.tenant_id AND p.id = b.product_id
        JOIN public.warehouse w ON w.tenant_id = b.tenant_id AND w.id = b.warehouse_id
        WHERE b.tenant_id = $1 AND b.product_id = $2
        ORDER BY p.name, w.code, b.id
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_all(&state.db)
    .await?;

    let with_cost = caller.can(VIEW_COST);
    Ok(Json(rows.iter().map(|r| r.to_view(with_cost)).collect()))
}

#[utoipa::path(
    get,
    path = "/v1/products/{id}/movements",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do produto"), MovementsQuery),
    responses((status = 200, description = "Kardex do produto", body = [StockMovementView]))
)]
pub async fn product_movements(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Query(mut query): Query<MovementsQuery>,
) -> AppResult<PageResponse<StockMovementView>> {
    let tenant = caller.allow("stock.read")?;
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
    query.product_id = Some(id);
    let mut page = list_movements(caller, State(state), Query(query)).await?;
    page.base_path = format!("/v1/products/{id}/movements");
    Ok(page)
}

// ---- Manual adjustments & Reversal

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AdjustmentItemInput {
    pub product_id: Option<Uuid>,
    pub direction: Option<String>,
    pub quantity: Option<Decimal>,
    pub new_quantity: Option<Decimal>,
    pub unit_cost: Option<Decimal>,
    pub notes: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct StockAdjustmentRequest {
    pub warehouse_id: Option<Uuid>,
    pub reason: Option<String>,
    pub items: Option<Vec<AdjustmentItemInput>>,
}

#[derive(Debug, Serialize, ToSchema)]
pub struct StockAdjustmentResponse {
    pub id: Uuid,
    pub movements: Vec<StockMovementView>,
}

#[utoipa::path(
    post,
    path = "/v1/stock/adjustments",
    tag = "stock",
    security(("bearerAuth" = [])),
    request_body = StockAdjustmentRequest,
    responses((status = 201, description = "Ajuste de estoque aplicado", body = StockAdjustmentResponse))
)]
pub async fn create_adjustment(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<StockAdjustmentRequest>,
) -> AppResult<(StatusCode, Json<StockAdjustmentResponse>)> {
    let tenant = caller.allow("stock.adjust")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    if req.warehouse_id.is_none() {
        errs.add("warehouseId", "não deve ser nulo");
    }
    let reason = req.reason.as_deref().unwrap_or_default().to_string();
    if !matches!(
        reason.as_str(),
        "adjustment" | "loss" | "internal_use" | "initial"
    ) {
        errs.add("reason", "motivo inválido");
    }
    let items = req.items.as_deref().unwrap_or(&[]);
    if items.is_empty() {
        errs.add("items", "não deve estar vazio");
    } else if items.len() > 500 {
        errs.add("items", "tamanho deve ser entre 0 e 500");
    }
    for (i, item) in items.iter().enumerate() {
        let p = format!("items[{i}]");
        if item.product_id.is_none() {
            errs.add(format!("{p}.productId"), "não deve ser nulo");
        }
        if let Some(d) = item.direction.as_deref() {
            if d != DIR_IN && d != DIR_OUT {
                errs.add(format!("{p}.direction"), "deve ser in ou out");
            }
        }
        if let Some(q) = item.quantity {
            if !q.is_sign_positive() || q.is_zero() {
                errs.add(format!("{p}.quantity"), "deve ser maior que zero");
            }
        }
        if let Some(nq) = item.new_quantity {
            if nq.is_sign_negative() {
                errs.add(format!("{p}.newQuantity"), "deve ser >= 0");
            }
        }
        if let Some(uc) = item.unit_cost {
            if uc.is_sign_negative() {
                errs.add(format!("{p}.unitCost"), "deve ser >= 0");
            }
        }
        if let Some(n) = item.notes.as_deref() {
            if n.chars().count() > 5000 {
                errs.add(format!("{p}.notes"), "deve ter no máximo 5000 caracteres");
            }
        }
    }
    errs.check()?;

    let adjustment_id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let warehouse_id = require_warehouse(&mut tx, tenant, req.warehouse_id, "warehouseId").await?;

    let mut order: Vec<usize> = (0..items.len()).collect();
    order.sort_by_key(|&i| items[i].product_id.unwrap());

    let mut made_ids = Vec::new();
    let mut shortages: BTreeMap<String, Vec<String>> = BTreeMap::new();

    for i in order {
        let item = &items[i];
        let pid = item.product_id.unwrap();
        let field = format!("items[{i}]");
        let product = load_product(&mut tx, tenant, pid)
            .await?
            .ok_or_else(|| AppError::invalid(format!("{field}.productId"), "Produto não encontrado."))?;
        if !product.controls_stock {
            return Err(AppError::invalid(
                format!("{field}.productId"),
                format!("{} não controla estoque.", product.sku),
            ));
        }

        let mut dir = match reason.as_str() {
            "loss" | "internal_use" => DIR_OUT.to_string(),
            "initial" => DIR_IN.to_string(),
            _ => item.direction.clone().unwrap_or_default(),
        };
        if let Some(given_dir) = item.direction.as_deref() {
            if !dir.is_empty() && given_dir != dir {
                return Err(AppError::invalid(
                    format!("{field}.direction"),
                    format!("Este motivo só permite {dir}."),
                ));
            }
        }

        let quantity = if let Some(new_qty) = item.new_quantity {
            let bal = lock_balance(&mut tx, tenant, pid, warehouse_id).await?;
            let diff = new_qty - bal.quantity;
            if diff.is_zero() {
                continue;
            }
            let by_diff = if diff.is_sign_positive() {
                DIR_IN
            } else {
                DIR_OUT
            };
            if !dir.is_empty() && dir != by_diff {
                return Err(AppError::invalid(
                    format!("{field}.newQuantity"),
                    format!("Este motivo só permite {dir}."),
                ));
            }
            dir = by_diff.to_string();
            diff.abs()
        } else {
            let Some(q) = item.quantity else {
                return Err(AppError::invalid(
                    &field,
                    "Informe newQuantity, ou direction e quantity.",
                ));
            };
            if dir.is_empty() {
                return Err(AppError::invalid(
                    &field,
                    "Informe newQuantity, ou direction e quantity.",
                ));
            }
            q
        };

        let unit_cost = if item.unit_cost.is_none() && dir == DIR_IN {
            let bal = lock_balance(&mut tx, tenant, pid, warehouse_id).await?;
            if bal.average_cost.is_sign_positive() && !bal.average_cost.is_zero() {
                Some(bal.average_cost)
            } else {
                Some(product.cost_price)
            }
        } else {
            item.unit_cost
        };

        let line = StockLine {
            product_id: pid,
            quantity: Some(quantity),
            unit_cost,
            notes: item.notes.clone(),
        };
        match move_lines(
            &mut tx,
            tenant,
            Some(caller.user_id),
            now,
            warehouse_id,
            &dir,
            &StockSource::of(&reason, "manual", adjustment_id),
            &[line],
            false,
        )
        .await
        {
            Ok(moved) => {
                if let Some(Some(m)) = moved.into_iter().next() {
                    made_ids.push(m.id);
                }
            }
            Err(AppError::Problem {
                code,
                errors: Some(err_map),
                ..
            }) if code == "insufficient_stock" => {
                if let Some((_, msgs)) = err_map.into_iter().next() {
                    shortages.insert(field, msgs);
                }
            }
            Err(other) => return Err(other),
        }
    }

    if !shortages.is_empty() {
        return Err(insufficient_stock_err(shortages));
    }

    tx.commit().await?;
    let movements = fetch_movements_by_ids(&state.db, tenant, &made_ids, caller.can(VIEW_COST)).await?;
    Ok((
        StatusCode::CREATED,
        Json(StockAdjustmentResponse {
            id: adjustment_id,
            movements,
        }),
    ))
}

#[utoipa::path(
    post,
    path = "/v1/stock/movements/{id}/reverse",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do movimento manual")),
    responses(
        (status = 200, description = "Movimento estornado", body = StockMovementView),
        (status = 409, description = "Não estornável ou já estornado")
    )
)]
pub async fn reverse_movement(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<StockMovementView>> {
    let tenant = caller.allow("stock.adjust")?;
    caller.require_writable()?;
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let row: Option<(
        Uuid,
        Uuid,
        String,
        String,
        Decimal,
        Decimal,
        Option<String>,
        Option<Uuid>,
    )> = sqlx::query_as(
        r#"
        SELECT product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id
        FROM public.stock_movement
        WHERE tenant_id = $1 AND id = $2
        FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((product_id, warehouse_id, direction, reason, quantity, unit_cost, source_type, source_id)) =
        row
    else {
        return Err(AppError::not_found());
    };

    if source_type.as_deref() != Some("manual") || reason == "reversal" {
        return Err(AppError::conflict(
            "not_reversible",
            "Só movimentos manuais podem ser estornados aqui; os de documentos saem com o documento.",
        ));
    }

    let already: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.stock_movement WHERE tenant_id = $1 AND reversal_of = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if already {
        return Err(AppError::conflict(
            "already_reversed",
            "Este movimento já foi estornado.",
        ));
    }

    let opposite = if direction == DIR_IN { DIR_OUT } else { DIR_IN };
    let line = StockLine {
        product_id,
        quantity: Some(quantity),
        unit_cost: Some(unit_cost),
        notes: Some("Estorno".to_string()),
    };
    let moved = move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        warehouse_id,
        opposite,
        &StockSource {
            reason: "reversal".to_string(),
            source_type: "manual".to_string(),
            source_id,
            reversal_of: Some(id),
        },
        &[line],
        false,
    )
    .await?;

    tx.commit().await?;
    let Some(Some(m)) = moved.into_iter().next() else {
        return Err(AppError::not_found());
    };
    let mut views = fetch_movements_by_ids(&state.db, tenant, &[m.id], caller.can(VIEW_COST)).await?;
    views.pop().map(Json).ok_or_else(AppError::not_found)
}
