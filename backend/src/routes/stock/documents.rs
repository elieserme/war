use std::collections::{HashMap, HashSet};
use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use sqlx::{FromRow, PgConnection, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{
        REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, next_document_number,
        record_audit,
    },
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
    pagination::{PageQuery, PageResponse, search_pattern},
};
use crate::routes::stock::service::{
    BalanceKey, DIR_IN, DIR_OUT, StockLine, StockSource, load_product, load_products,
    lock_balance_keys, lock_balances, move_lines, require_warehouse,
};

const TRANSFER_ENTITY: &str = "StockTransfer";
const INVENTORY_ENTITY: &str = "InventoryCount";
const TRANSFER_GUARD: &str = "stock.transfer";
const INVENTORY_GUARD: &str = "stock.inventory";

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Stock transfers
        .route("/v1/stock/transfers", get(list_transfers).post(create_transfer))
        .route("/v1/stock/transfers/trash", get(trash_transfers))
        .route(
            "/v1/stock/transfers/{id}",
            get(get_transfer)
                .put(update_transfer)
                .delete(delete_transfer),
        )
        .route("/v1/stock/transfers/{id}/complete", post(complete_transfer))
        .route("/v1/stock/transfers/{id}/cancel", post(cancel_transfer))
        .route("/v1/stock/transfers/{id}/revisions", get(transfer_revisions))
        // Inventory counts
        .route("/v1/inventory-counts", get(list_inventories).post(create_inventory))
        .route("/v1/inventory-counts/trash", get(trash_inventories))
        .route(
            "/v1/inventory-counts/{id}",
            get(get_inventory)
                .put(update_inventory)
                .delete(delete_inventory),
        )
        .route("/v1/inventory-counts/{id}/start", post(start_inventory))
        .route("/v1/inventory-counts/{id}/items", put(count_inventory_items))
        .route("/v1/inventory-counts/{id}/close", post(close_inventory))
        .route("/v1/inventory-counts/{id}/cancel", post(cancel_inventory))
        .route("/v1/inventory-counts/{id}/revisions", get(inventory_revisions))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn fmt_dec4(v: Decimal) -> String {
    format!("{:.4}", v.round_dp(4))
}

fn invalid_status(status: &str, action: &str) -> AppError {
    AppError::conflict(
        "invalid_status",
        format!("Não é possível {action} com status '{status}'."),
    )
}

fn require_editable(status: &str, expected: &str) -> AppError {
    AppError::conflict(
        "invalid_status",
        format!("Só é possível alterar ou excluir registros em '{expected}' (atual: '{status}')."),
    )
}

async fn check_stocked_unique_items(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    product_ids: &[Uuid],
    doc_label: &str,
) -> AppResult<()> {
    let products = load_products(tx, tenant, product_ids).await?;
    let mut seen = HashSet::new();
    for (i, &pid) in product_ids.iter().enumerate() {
        let field = format!("items[{i}].productId");
        let Some(p) = products.get(&pid) else {
            return Err(AppError::invalid(field, "Produto não encontrado."));
        };
        if !p.controls_stock {
            return Err(AppError::invalid(
                field,
                format!("{} não controla estoque.", p.sku),
            ));
        }
        if !seen.insert(pid) {
            return Err(AppError::invalid(
                field,
                format!("Produto repetido na {doc_label}."),
            ));
        }
    }
    Ok(())
}

// ============================================================================
// STOCK TRANSFERS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct TransferRow {
    id: Uuid,
    number: i64,
    code: String,
    from_warehouse_id: Uuid,
    to_warehouse_id: Uuid,
    status: String,
    completed_at: Option<DateTime<Utc>>,
    notes: Option<String>,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
struct TransferItemRow {
    transfer_id: Uuid,
    id: Uuid,
    product_id: Uuid,
    quantity: Decimal,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransferItemView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub quantity: String,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransferView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub from_warehouse_id: Uuid,
    pub to_warehouse_id: Uuid,
    pub status: String,
    pub completed_at: Option<DateTime<Utc>>,
    pub notes: Option<String>,
    pub items: Vec<TransferItemView>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransferItemInput {
    pub id: Option<Uuid>,
    pub product_id: Option<Uuid>,
    pub quantity: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct TransferRequest {
    pub from_warehouse_id: Option<Uuid>,
    pub to_warehouse_id: Option<Uuid>,
    pub notes: Option<String>,
    pub items: Option<Vec<TransferItemInput>>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct DocQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub status: Option<String>,
}

async fn load_transfer_items(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
) -> AppResult<HashMap<Uuid, Vec<TransferItemRow>>> {
    let mut map: HashMap<Uuid, Vec<TransferItemRow>> = HashMap::new();
    if ids.is_empty() {
        return Ok(map);
    }
    let rows: Vec<TransferItemRow> = sqlx::query_as(
        r#"
        SELECT transfer_id, id, product_id, quantity
        FROM public.stock_transfer_item
        WHERE tenant_id = $1 AND transfer_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(conn)
    .await?;
    for r in rows {
        map.entry(r.transfer_id).or_default().push(r);
    }
    Ok(map)
}

fn to_transfer_view(r: TransferRow, items: Vec<TransferItemRow>) -> TransferView {
    TransferView {
        id: r.id,
        number: r.number,
        code: r.code,
        from_warehouse_id: r.from_warehouse_id,
        to_warehouse_id: r.to_warehouse_id,
        status: r.status,
        completed_at: r.completed_at,
        notes: r.notes,
        items: items
            .into_iter()
            .map(|i| TransferItemView {
                id: i.id,
                product_id: i.product_id,
                quantity: fmt_dec4(i.quantity),
            })
            .collect(),
        created_at: r.created_at,
        updated_at: r.updated_at,
    }
}

async fn validate_transfer_input(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    req: &TransferRequest,
) -> AppResult<(Uuid, Uuid, Option<String>, Vec<(Uuid, Decimal)>)> {
    let mut errs = ValidationErrors::new();
    if req.from_warehouse_id.is_none() {
        errs.add("fromWarehouseId", "não deve ser nulo");
    }
    if req.to_warehouse_id.is_none() {
        errs.add("toWarehouseId", "não deve ser nulo");
    }
    if let Some(n) = req.notes.as_deref() {
        if n.chars().count() > 5000 {
            errs.add("notes", "deve ter no máximo 5000 caracteres");
        }
    }
    let items_in = req.items.as_deref().unwrap_or(&[]);
    if items_in.is_empty() {
        errs.add("items", "não deve estar vazio");
    } else if items_in.len() > 500 {
        errs.add("items", "deve ter no máximo 500 itens");
    }
    let mut parsed_items = Vec::with_capacity(items_in.len());
    for (i, it) in items_in.iter().enumerate() {
        if it.product_id.is_none() {
            errs.add(format!("items[{i}].productId"), "não deve ser nulo");
        }
        match it.quantity {
            None => errs.add(format!("items[{i}].quantity"), "não deve ser nulo"),
            Some(q) if !q.is_sign_positive() || q.is_zero() => {
                errs.add(format!("items[{i}].quantity"), "deve ser maior que zero");
            }
            Some(q) => {
                if let Some(pid) = it.product_id {
                    parsed_items.push((pid, q.round_dp(4)));
                }
            }
        }
    }
    errs.check()?;

    let from = require_warehouse(tx, tenant, req.from_warehouse_id, "fromWarehouseId").await?;
    let to = require_warehouse(tx, tenant, req.to_warehouse_id, "toWarehouseId").await?;
    if from == to {
        return Err(AppError::invalid(
            "toWarehouseId",
            "O destino deve ser outro depósito.",
        ));
    }
    let pids: Vec<Uuid> = parsed_items.iter().map(|(p, _)| *p).collect();
    check_stocked_unique_items(tx, tenant, &pids, "transferência").await?;
    Ok((from, to, trim_opt(req.notes.as_deref()), parsed_items))
}

#[utoipa::path(
    get,
    path = "/v1/stock/transfers",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(DocQuery),
    responses((status = 200, description = "Transferências entre depósitos", body = [TransferView]))
)]
pub async fn list_transfers(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<DocQuery>,
) -> AppResult<PageResponse<TransferView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.stock_transfer
        WHERE tenant_id = $1
          AND ($2::text IS NULL OR status = $2)
          AND ($3 = '' OR public.search_text(code) LIKE public.search_text($4)
               OR public.search_text(COALESCE(notes, '')) LIKE public.search_text($4))
        "#,
    )
    .bind(tenant)
    .bind(&query.status)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<TransferRow> = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer
        WHERE tenant_id = $1
          AND ($2::text IS NULL OR status = $2)
          AND ($3 = '' OR public.search_text(code) LIKE public.search_text($4)
               OR public.search_text(COALESCE(notes, '')) LIKE public.search_text($4))
        ORDER BY number DESC, id DESC
        LIMIT $5 OFFSET $6
        "#,
    )
    .bind(tenant)
    .bind(&query.status)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let ids: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut conn = state.db.acquire().await?;
    let mut items_map = load_transfer_items(&mut conn, tenant, &ids).await?;
    let items = rows
        .into_iter()
        .map(|r| {
            let its = items_map.remove(&r.id).unwrap_or_default();
            to_transfer_view(r, its)
        })
        .collect();

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/stock/transfers".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/stock/transfers/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    responses((status = 200, description = "Transferência encontrada", body = TransferView))
)]
pub async fn get_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<TransferView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    let row: TransferRow = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    let mut conn = state.db.acquire().await?;
    let mut map = load_transfer_items(&mut conn, tenant, &[id]).await?;
    Ok(Json(to_transfer_view(row, map.remove(&id).unwrap_or_default())))
}

#[utoipa::path(
    post,
    path = "/v1/stock/transfers",
    tag = "stock",
    security(("bearerAuth" = [])),
    request_body = TransferRequest,
    responses((status = 201, description = "Transferência criada", body = TransferView))
)]
pub async fn create_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<TransferRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let (from, to, notes, items) = validate_transfer_input(&mut tx, tenant, &req).await?;
    let (number, code) = next_document_number(&mut tx, tenant, "stock_transfer").await?;

    let row: TransferRow = sqlx::query_as(
        r#"
        INSERT INTO public.stock_transfer (
            tenant_id, id, number, code, from_warehouse_id, to_warehouse_id, status, notes,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,'draft',$7,$8,$9,$8,$9)
        RETURNING id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(from)
    .bind(to)
    .bind(&notes)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut out_items = Vec::with_capacity(items.len());
    for (pid, qty) in items {
        let iid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.stock_transfer_item (tenant_id, id, transfer_id, product_id, quantity, created_at, created_by, updated_at, updated_by)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$6,$7)
            "#,
        )
        .bind(tenant)
        .bind(iid)
        .bind(id)
        .bind(pid)
        .bind(qty)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        out_items.push(TransferItemRow {
            transfer_id: id,
            id: iid,
            product_id: pid,
            quantity: qty,
        });
    }

    let view = to_transfer_view(row, out_items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        TRANSFER_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;

    let mut res = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/stock/transfers/{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    put,
    path = "/v1/stock/transfers/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    request_body = TransferRequest,
    responses((status = 200, description = "Transferência atualizada", body = TransferView))
)]
pub async fn update_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<TransferRequest>,
) -> AppResult<Json<TransferView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: TransferRow = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.status != "draft" {
        return Err(require_editable(&existing.status, "draft"));
    }
    let (from, to, notes, items) = validate_transfer_input(&mut tx, tenant, &req).await?;

    let row: TransferRow = sqlx::query_as(
        r#"
        UPDATE public.stock_transfer
        SET from_warehouse_id = $3, to_warehouse_id = $4, notes = $5, updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(from)
    .bind(to)
    .bind(&notes)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    sqlx::query("DELETE FROM public.stock_transfer_item WHERE tenant_id = $1 AND transfer_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut out_items = Vec::with_capacity(items.len());
    for (pid, qty) in items {
        let iid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.stock_transfer_item (tenant_id, id, transfer_id, product_id, quantity, created_at, created_by, updated_at, updated_by)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$6,$7)
            "#,
        )
        .bind(tenant)
        .bind(iid)
        .bind(id)
        .bind(pid)
        .bind(qty)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        out_items.push(TransferItemRow {
            transfer_id: id,
            id: iid,
            product_id: pid,
            quantity: qty,
        });
    }

    let view = to_transfer_view(row, out_items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        TRANSFER_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/stock/transfers/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    responses((status = 204, description = "Transferência excluída"))
)]
pub async fn delete_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: TransferRow = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.status != "draft" {
        return Err(require_editable(&existing.status, "draft"));
    }
    let mut map = load_transfer_items(&mut tx, tenant, &[id]).await?;
    let view = to_transfer_view(existing, map.remove(&id).unwrap_or_default());

    sqlx::query("DELETE FROM public.stock_transfer_item WHERE tenant_id = $1 AND transfer_id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;
    sqlx::query("DELETE FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        TRANSFER_ENTITY,
        view.id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    post,
    path = "/v1/stock/transfers/{id}/complete",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    responses((status = 200, description = "Transferência concluída", body = TransferView))
)]
pub async fn complete_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<TransferView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: TransferRow = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if row.status != "draft" {
        return Err(invalid_status(&row.status, "concluir"));
    }
    require_warehouse(&mut tx, tenant, Some(row.from_warehouse_id), "fromWarehouseId").await?;
    require_warehouse(&mut tx, tenant, Some(row.to_warehouse_id), "toWarehouseId").await?;

    let mut map = load_transfer_items(&mut tx, tenant, &[id]).await?;
    let items = map.remove(&id).unwrap_or_default();
    let lines: Vec<StockLine> = items
        .iter()
        .map(|i| StockLine::simple(i.product_id, i.quantity))
        .collect();

    // Deterministic cross-warehouse locking prevents A->B vs B->A deadlocks.
    let pids: Vec<Uuid> = lines.iter().map(|l| l.product_id).collect();
    let products = load_products(&mut tx, tenant, &pids).await?;
    let mut keys = Vec::new();
    for l in &lines {
        if products.get(&l.product_id).is_some_and(|p| p.stocked()) {
            keys.push(BalanceKey {
                warehouse_id: row.from_warehouse_id,
                product_id: l.product_id,
            });
            keys.push(BalanceKey {
                warehouse_id: row.to_warehouse_id,
                product_id: l.product_id,
            });
        }
    }
    let _ = lock_balance_keys(&mut tx, tenant, &keys).await?;

    let outs = move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        row.from_warehouse_id,
        DIR_OUT,
        &StockSource::of("transfer_out", "stock_transfer", id),
        &lines,
        false,
    )
    .await?;

    let ins: Vec<StockLine> = lines
        .iter()
        .enumerate()
        .map(|(i, l)| {
            let mut copy = l.clone();
            if let Some(m) = &outs[i] {
                copy.unit_cost = Some(m.unit_cost);
            }
            copy
        })
        .collect();

    move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        row.to_warehouse_id,
        DIR_IN,
        &StockSource::of("transfer_in", "stock_transfer", id),
        &ins,
        false,
    )
    .await?;

    let updated: TransferRow = sqlx::query_as(
        r#"
        UPDATE public.stock_transfer
        SET status = 'completed', completed_at = $3, updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let view = to_transfer_view(updated, items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        TRANSFER_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/stock/transfers/{id}/cancel",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    responses((status = 200, description = "Transferência cancelada", body = TransferView))
)]
pub async fn cancel_transfer(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<TransferView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: TransferRow = sqlx::query_as(
        r#"
        SELECT id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        FROM public.stock_transfer WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.status != "draft" {
        return Err(invalid_status(&existing.status, "cancelar"));
    }
    let updated: TransferRow = sqlx::query_as(
        r#"
        UPDATE public.stock_transfer SET status = 'cancelled', updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, from_warehouse_id, to_warehouse_id, status, completed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut map = load_transfer_items(&mut tx, tenant, &[id]).await?;
    let view = to_transfer_view(updated, map.remove(&id).unwrap_or_default());
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        TRANSFER_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/stock/transfers/trash",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Transferências na lixeira", body = [RevisionView]))
)]
pub async fn trash_transfers(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, TRANSFER_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/stock/transfers/trash".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/stock/transfers/{id}/revisions",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da transferência")),
    responses((status = 200, description = "Histórico da transferência", body = [RevisionView]))
)]
pub async fn transfer_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow(TRANSFER_GUARD)?;
    let revs = list_revisions(&state.db, tenant, TRANSFER_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

// ============================================================================
// INVENTORY COUNTS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct InventoryRow {
    id: Uuid,
    number: i64,
    code: String,
    warehouse_id: Uuid,
    scope: String,
    category_id: Option<Uuid>,
    status: String,
    started_at: Option<DateTime<Utc>>,
    closed_at: Option<DateTime<Utc>>,
    notes: Option<String>,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, FromRow)]
struct InventoryItemRow {
    inventory_count_id: Uuid,
    id: Uuid,
    product_id: Uuid,
    expected_quantity: Option<Decimal>,
    counted_quantity: Option<Decimal>,
    counted_by: Option<Uuid>,
    counted_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InventoryItemView {
    pub id: Uuid,
    pub product_id: Uuid,
    pub expected_quantity: Option<String>,
    pub counted_quantity: Option<String>,
    pub difference: Option<String>,
    pub counted_by: Option<Uuid>,
    pub counted_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InventoryView {
    pub id: Uuid,
    pub number: i64,
    pub code: String,
    pub warehouse_id: Uuid,
    pub scope: String,
    pub category_id: Option<Uuid>,
    pub status: String,
    pub started_at: Option<DateTime<Utc>>,
    pub closed_at: Option<DateTime<Utc>>,
    pub notes: Option<String>,
    pub items: Vec<InventoryItemView>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InventoryItemInput {
    pub product_id: Option<Uuid>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InventoryRequest {
    pub warehouse_id: Option<Uuid>,
    pub scope: Option<String>,
    pub category_id: Option<Uuid>,
    pub notes: Option<String>,
    pub items: Option<Vec<InventoryItemInput>>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CountLineInput {
    pub product_id: Option<Uuid>,
    pub counted_quantity: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct CountItemsRequest {
    pub items: Option<Vec<CountLineInput>>,
}

async fn load_inventory_items(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
) -> AppResult<HashMap<Uuid, Vec<InventoryItemRow>>> {
    let mut map: HashMap<Uuid, Vec<InventoryItemRow>> = HashMap::new();
    if ids.is_empty() {
        return Ok(map);
    }
    let rows: Vec<InventoryItemRow> = sqlx::query_as(
        r#"
        SELECT inventory_count_id, id, product_id, expected_quantity, counted_quantity, counted_by, counted_at
        FROM public.inventory_count_item
        WHERE tenant_id = $1 AND inventory_count_id = ANY($2)
        ORDER BY id
        "#,
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(conn)
    .await?;
    for r in rows {
        map.entry(r.inventory_count_id).or_default().push(r);
    }
    Ok(map)
}

fn to_inventory_view(r: InventoryRow, items: Vec<InventoryItemRow>) -> InventoryView {
    InventoryView {
        id: r.id,
        number: r.number,
        code: r.code,
        warehouse_id: r.warehouse_id,
        scope: r.scope,
        category_id: r.category_id,
        status: r.status,
        started_at: r.started_at,
        closed_at: r.closed_at,
        notes: r.notes,
        items: items
            .into_iter()
            .map(|i| {
                let diff = match (i.counted_quantity, i.expected_quantity) {
                    (Some(c), Some(e)) => Some(fmt_dec4(c - e)),
                    _ => None,
                };
                InventoryItemView {
                    id: i.id,
                    product_id: i.product_id,
                    expected_quantity: i.expected_quantity.map(fmt_dec4),
                    counted_quantity: i.counted_quantity.map(fmt_dec4),
                    difference: diff,
                    counted_by: i.counted_by,
                    counted_at: i.counted_at,
                }
            })
            .collect(),
        created_at: r.created_at,
        updated_at: r.updated_at,
    }
}

async fn validate_inventory_input(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    req: &InventoryRequest,
) -> AppResult<(Uuid, String, Option<Uuid>, Option<String>, Vec<Uuid>)> {
    let mut errs = ValidationErrors::new();
    if req.warehouse_id.is_none() {
        errs.add("warehouseId", "não deve ser nulo");
    }
    let scope = req.scope.as_deref().unwrap_or("full").to_string();
    if !matches!(scope.as_str(), "full" | "category" | "selected") {
        errs.add("scope", "deve ser full, category ou selected");
    }
    if let Some(n) = req.notes.as_deref() {
        if n.chars().count() > 5000 {
            errs.add("notes", "deve ter no máximo 5000 caracteres");
        }
    }
    let items_in = req.items.as_deref().unwrap_or(&[]);
    let mut pids = Vec::with_capacity(items_in.len());
    for (i, it) in items_in.iter().enumerate() {
        match it.product_id {
            None => errs.add(format!("items[{i}].productId"), "não deve ser nulo"),
            Some(pid) => pids.push(pid),
        }
    }
    errs.check()?;

    let warehouse_id = require_warehouse(tx, tenant, req.warehouse_id, "warehouseId").await?;
    if scope == "category" {
        let Some(cat) = req.category_id else {
            return Err(AppError::invalid(
                "categoryId",
                "Informe uma categoria existente.",
            ));
        };
        let ok: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.product_category WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(cat)
        .fetch_one(&mut **tx)
        .await?;
        if !ok {
            return Err(AppError::invalid(
                "categoryId",
                "Informe uma categoria existente.",
            ));
        }
    }

    let selected = scope == "selected";
    if selected == pids.is_empty() {
        let msg = if selected {
            "Informe os produtos da contagem."
        } else {
            "Os itens vêm dos saldos ao iniciar a contagem."
        };
        return Err(AppError::invalid("items", msg));
    }
    check_stocked_unique_items(tx, tenant, &pids, "contagem").await?;
    Ok((
        warehouse_id,
        scope,
        req.category_id,
        trim_opt(req.notes.as_deref()),
        pids,
    ))
}

#[utoipa::path(
    get,
    path = "/v1/inventory-counts",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(DocQuery),
    responses((status = 200, description = "Inventários", body = [InventoryView]))
)]
pub async fn list_inventories(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<DocQuery>,
) -> AppResult<PageResponse<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.inventory_count
        WHERE tenant_id = $1
          AND ($2::text IS NULL OR status = $2)
          AND ($3 = '' OR public.search_text(code) LIKE public.search_text($4)
               OR public.search_text(COALESCE(notes, '')) LIKE public.search_text($4))
        "#,
    )
    .bind(tenant)
    .bind(&query.status)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<InventoryRow> = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count
        WHERE tenant_id = $1
          AND ($2::text IS NULL OR status = $2)
          AND ($3 = '' OR public.search_text(code) LIKE public.search_text($4)
               OR public.search_text(COALESCE(notes, '')) LIKE public.search_text($4))
        ORDER BY number DESC, id DESC
        LIMIT $5 OFFSET $6
        "#,
    )
    .bind(tenant)
    .bind(&query.status)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    let ids: Vec<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut conn = state.db.acquire().await?;
    let mut items_map = load_inventory_items(&mut conn, tenant, &ids).await?;
    let items = rows
        .into_iter()
        .map(|r| {
            let its = items_map.remove(&r.id).unwrap_or_default();
            to_inventory_view(r, its)
        })
        .collect();

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/inventory-counts".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/inventory-counts/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 200, description = "Inventário encontrado", body = InventoryView))
)]
pub async fn get_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    let row: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    let mut conn = state.db.acquire().await?;
    let mut map = load_inventory_items(&mut conn, tenant, &[id]).await?;
    Ok(Json(to_inventory_view(
        row,
        map.remove(&id).unwrap_or_default(),
    )))
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts",
    tag = "stock",
    security(("bearerAuth" = [])),
    request_body = InventoryRequest,
    responses((status = 201, description = "Inventário criado", body = InventoryView))
)]
pub async fn create_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<InventoryRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let (warehouse_id, scope, category_id, notes, pids) =
        validate_inventory_input(&mut tx, tenant, &req).await?;
    let (number, code) = next_document_number(&mut tx, tenant, "inventory_count").await?;

    let row: InventoryRow = sqlx::query_as(
        r#"
        INSERT INTO public.inventory_count (
            tenant_id, id, number, code, warehouse_id, scope, category_id, status, notes,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,'open',$8,$9,$10,$9,$10)
        RETURNING id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(number)
    .bind(&code)
    .bind(warehouse_id)
    .bind(&scope)
    .bind(category_id)
    .bind(&notes)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut out_items = Vec::with_capacity(pids.len());
    for pid in pids {
        let iid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.inventory_count_item (tenant_id, id, inventory_count_id, product_id, created_at, created_by, updated_at, updated_by)
            VALUES ($1,$2,$3,$4,$5,$6,$5,$6)
            "#,
        )
        .bind(tenant)
        .bind(iid)
        .bind(id)
        .bind(pid)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        out_items.push(InventoryItemRow {
            inventory_count_id: id,
            id: iid,
            product_id: pid,
            expected_quantity: None,
            counted_quantity: None,
            counted_by: None,
            counted_at: None,
        });
    }

    let view = to_inventory_view(row, out_items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;

    let mut res = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(loc) = HeaderValue::from_str(&format!("/v1/inventory-counts/{id}")) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    Ok(res)
}

#[utoipa::path(
    put,
    path = "/v1/inventory-counts/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    request_body = InventoryRequest,
    responses((status = 200, description = "Inventário atualizado", body = InventoryView))
)]
pub async fn update_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<InventoryRequest>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.status != "open" {
        return Err(require_editable(&existing.status, "open"));
    }
    let (warehouse_id, scope, category_id, notes, pids) =
        validate_inventory_input(&mut tx, tenant, &req).await?;

    let row: InventoryRow = sqlx::query_as(
        r#"
        UPDATE public.inventory_count
        SET warehouse_id = $3, scope = $4, category_id = $5, notes = $6, updated_at = $7, updated_by = $8
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(warehouse_id)
    .bind(&scope)
    .bind(category_id)
    .bind(&notes)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    sqlx::query(
        "DELETE FROM public.inventory_count_item WHERE tenant_id = $1 AND inventory_count_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;

    let mut out_items = Vec::with_capacity(pids.len());
    for pid in pids {
        let iid = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.inventory_count_item (tenant_id, id, inventory_count_id, product_id, created_at, created_by, updated_at, updated_by)
            VALUES ($1,$2,$3,$4,$5,$6,$5,$6)
            "#,
        )
        .bind(tenant)
        .bind(iid)
        .bind(id)
        .bind(pid)
        .bind(now)
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
        out_items.push(InventoryItemRow {
            inventory_count_id: id,
            id: iid,
            product_id: pid,
            expected_quantity: None,
            counted_quantity: None,
            counted_by: None,
            counted_at: None,
        });
    }

    let view = to_inventory_view(row, out_items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    delete,
    path = "/v1/inventory-counts/{id}",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 204, description = "Inventário excluído"))
)]
pub async fn delete_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;
    if existing.status != "open" {
        return Err(require_editable(&existing.status, "open"));
    }

    let mut map = load_inventory_items(&mut tx, tenant, &[id]).await?;
    let view = to_inventory_view(existing, map.remove(&id).unwrap_or_default());

    sqlx::query(
        "DELETE FROM public.inventory_count_item WHERE tenant_id = $1 AND inventory_count_id = $2",
    )
    .bind(tenant)
    .bind(id)
    .execute(&mut *tx)
    .await?;
    sqlx::query("DELETE FROM public.inventory_count WHERE tenant_id = $1 AND id = $2")
        .bind(tenant)
        .bind(id)
        .execute(&mut *tx)
        .await?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

async fn load_warehouse_balances_map(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    warehouse_id: Uuid,
) -> AppResult<HashMap<Uuid, Decimal>> {
    let rows: Vec<(Uuid, Decimal)> = sqlx::query_as(
        "SELECT product_id, quantity FROM public.stock_balance WHERE tenant_id = $1 AND warehouse_id = $2",
    )
    .bind(tenant)
    .bind(warehouse_id)
    .fetch_all(&mut **tx)
    .await?;
    Ok(rows.into_iter().collect())
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/start",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 200, description = "Contagem iniciada com snapshot de saldos", body = InventoryView))
)]
pub async fn start_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if row.status != "open" {
        return Err(invalid_status(&row.status, "iniciar"));
    }
    require_warehouse(&mut tx, tenant, Some(row.warehouse_id), "warehouseId").await?;

    let mut existing_items = load_inventory_items(&mut tx, tenant, &[id])
        .await?
        .remove(&id)
        .unwrap_or_default();

    let product_ids: Vec<Uuid> = if row.scope == "selected" {
        existing_items.iter().map(|i| i.product_id).collect()
    } else if row.scope == "category" {
        let cat = row.category_id.unwrap();
        sqlx::query_scalar(
            r#"
            SELECT id FROM public.product
            WHERE tenant_id = $1 AND controls_stock AND active
              AND category_id IN (
                  WITH RECURSIVE tree(id) AS (
                      SELECT id FROM public.product_category WHERE tenant_id = $1 AND id = $2
                      UNION
                      SELECT c.id FROM public.product_category c JOIN tree t ON c.parent_id = t.id WHERE c.tenant_id = $1
                  ) SELECT id FROM tree
              )
            ORDER BY name
            "#,
        )
        .bind(tenant)
        .bind(cat)
        .fetch_all(&mut *tx)
        .await?
    } else {
        sqlx::query_scalar(
            "SELECT id FROM public.product WHERE tenant_id = $1 AND controls_stock AND active ORDER BY name",
        )
        .bind(tenant)
        .fetch_all(&mut *tx)
        .await?
    };

    let balances = load_warehouse_balances_map(&mut tx, tenant, row.warehouse_id).await?;
    let mut out_items = Vec::with_capacity(product_ids.len());
    for pid in product_ids {
        let expected = balances.get(&pid).copied().unwrap_or(Decimal::ZERO).round_dp(4);
        if let Some(pos) = existing_items.iter().position(|it| it.product_id == pid) {
            let mut it = existing_items.remove(pos);
            sqlx::query(
                "UPDATE public.inventory_count_item SET expected_quantity = $3, updated_at = $4, updated_by = $5 WHERE tenant_id = $1 AND id = $2",
            )
            .bind(tenant)
            .bind(it.id)
            .bind(expected)
            .bind(now)
            .bind(caller.user_id)
            .execute(&mut *tx)
            .await?;
            it.expected_quantity = Some(expected);
            out_items.push(it);
        } else {
            let iid = new_id();
            sqlx::query(
                r#"
                INSERT INTO public.inventory_count_item (tenant_id, id, inventory_count_id, product_id, expected_quantity, created_at, created_by, updated_at, updated_by)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$6,$7)
                "#,
            )
            .bind(tenant)
            .bind(iid)
            .bind(id)
            .bind(pid)
            .bind(expected)
            .bind(now)
            .bind(caller.user_id)
            .execute(&mut *tx)
            .await?;
            out_items.push(InventoryItemRow {
                inventory_count_id: id,
                id: iid,
                product_id: pid,
                expected_quantity: Some(expected),
                counted_quantity: None,
                counted_by: None,
                counted_at: None,
            });
        }
    }

    let updated: InventoryRow = sqlx::query_as(
        r#"
        UPDATE public.inventory_count
        SET status = 'counting', started_at = $3, updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let view = to_inventory_view(updated, out_items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    put,
    path = "/v1/inventory-counts/{id}/items",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    request_body = CountItemsRequest,
    responses((status = 200, description = "Contagens registradas", body = InventoryView))
)]
pub async fn count_inventory_items(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<CountItemsRequest>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    let lines = req.items.as_deref().unwrap_or(&[]);
    if lines.is_empty() {
        errs.add("items", "não deve estar vazio");
    }
    for (i, line) in lines.iter().enumerate() {
        if line.product_id.is_none() {
            errs.add(format!("items[{i}].productId"), "não deve ser nulo");
        }
        match line.counted_quantity {
            None => errs.add(format!("items[{i}].countedQuantity"), "não deve ser nulo"),
            Some(q) if q.is_sign_negative() => {
                errs.add(format!("items[{i}].countedQuantity"), "deve ser >= 0");
            }
            _ => {}
        }
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if row.status != "counting" {
        return Err(invalid_status(&row.status, "contar"));
    }

    let mut items = load_inventory_items(&mut tx, tenant, &[id])
        .await?
        .remove(&id)
        .unwrap_or_default();
    let mut balances_cache: Option<HashMap<Uuid, Decimal>> = None;

    for (i, line) in lines.iter().enumerate() {
        let pid = line.product_id.unwrap();
        let counted = line.counted_quantity.unwrap().round_dp(4);
        if let Some(item) = items.iter_mut().find(|it| it.product_id == pid) {
            sqlx::query(
                r#"
                UPDATE public.inventory_count_item
                SET counted_quantity = $3, counted_by = $4, counted_at = $5, updated_at = $5, updated_by = $4
                WHERE tenant_id = $1 AND id = $2
                "#,
            )
            .bind(tenant)
            .bind(item.id)
            .bind(counted)
            .bind(caller.user_id)
            .bind(now)
            .execute(&mut *tx)
            .await?;
            item.counted_quantity = Some(counted);
            item.counted_by = Some(caller.user_id);
            item.counted_at = Some(now);
        } else {
            let field = format!("items[{i}].productId");
            let found = load_product(&mut tx, tenant, pid)
                .await?
                .ok_or_else(|| AppError::invalid(&field, "Produto não encontrado."))?;
            if !found.controls_stock {
                return Err(AppError::invalid(
                    &field,
                    format!("{} não controla estoque.", found.sku),
                ));
            }
            if balances_cache.is_none() {
                balances_cache =
                    Some(load_warehouse_balances_map(&mut tx, tenant, row.warehouse_id).await?);
            }
            let expected = balances_cache
                .as_ref()
                .unwrap()
                .get(&pid)
                .copied()
                .unwrap_or(Decimal::ZERO)
                .round_dp(4);
            let iid = new_id();
            sqlx::query(
                r#"
                INSERT INTO public.inventory_count_item (
                    tenant_id, id, inventory_count_id, product_id, expected_quantity,
                    counted_quantity, counted_by, counted_at, created_at, created_by, updated_at, updated_by
                )
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$8,$7,$8,$7)
                "#,
            )
            .bind(tenant)
            .bind(iid)
            .bind(id)
            .bind(pid)
            .bind(expected)
            .bind(counted)
            .bind(caller.user_id)
            .bind(now)
            .execute(&mut *tx)
            .await?;
            items.push(InventoryItemRow {
                inventory_count_id: id,
                id: iid,
                product_id: pid,
                expected_quantity: Some(expected),
                counted_quantity: Some(counted),
                counted_by: Some(caller.user_id),
                counted_at: Some(now),
            });
        }
    }

    let view = to_inventory_view(row, items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/close",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 200, description = "Inventário fechado e diferenças ajustadas", body = InventoryView))
)]
pub async fn close_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if row.status != "counting" {
        return Err(invalid_status(&row.status, "fechar"));
    }

    let items = load_inventory_items(&mut tx, tenant, &[id])
        .await?
        .remove(&id)
        .unwrap_or_default();

    let mut ins = Vec::new();
    let mut outs = Vec::new();
    let mut all_pids = Vec::new();
    for item in &items {
        if let (Some(counted), Some(expected)) = (item.counted_quantity, item.expected_quantity) {
            let diff = counted - expected;
            if diff.is_zero() {
                continue;
            }
            all_pids.push(item.product_id);
            let line = StockLine::simple(item.product_id, diff.abs());
            if diff.is_sign_positive() {
                ins.push(line);
            } else {
                outs.push(line);
            }
        }
    }

    let source = StockSource::of("inventory", "inventory_count", id);
    let _ = lock_balances(&mut tx, tenant, &all_pids, row.warehouse_id).await?;
    // Out before In so product locks in update_product_average_costs happen after all balances are locked.
    move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        row.warehouse_id,
        DIR_OUT,
        &source,
        &outs,
        true,
    )
    .await?;
    move_lines(
        &mut tx,
        tenant,
        Some(caller.user_id),
        now,
        row.warehouse_id,
        DIR_IN,
        &source,
        &ins,
        true,
    )
    .await?;

    let updated: InventoryRow = sqlx::query_as(
        r#"
        UPDATE public.inventory_count
        SET status = 'closed', closed_at = $3, updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let view = to_inventory_view(updated, items);
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    post,
    path = "/v1/inventory-counts/{id}/cancel",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 200, description = "Inventário cancelado", body = InventoryView))
)]
pub async fn cancel_inventory(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InventoryView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let existing: InventoryRow = sqlx::query_as(
        r#"
        SELECT id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        FROM public.inventory_count WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    if existing.status != "open" && existing.status != "counting" {
        return Err(invalid_status(&existing.status, "cancelar"));
    }

    let updated: InventoryRow = sqlx::query_as(
        r#"
        UPDATE public.inventory_count SET status = 'cancelled', updated_at = $3, updated_by = $4
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, number, code, warehouse_id, scope, category_id, status, started_at, closed_at, notes, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let mut map = load_inventory_items(&mut tx, tenant, &[id]).await?;
    let view = to_inventory_view(updated, map.remove(&id).unwrap_or_default());
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        INVENTORY_ENTITY,
        view.id,
        REV_MOD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/inventory-counts/trash",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Inventários na lixeira", body = [RevisionView]))
)]
pub async fn trash_inventories(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, INVENTORY_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/inventory-counts/trash".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/inventory-counts/{id}/revisions",
    tag = "stock",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID do inventário")),
    responses((status = 200, description = "Histórico do inventário", body = [RevisionView]))
)]
pub async fn inventory_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow(INVENTORY_GUARD)?;
    let revs = list_revisions(&state.db, tenant, INVENTORY_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}
