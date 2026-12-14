pub mod devices;
pub mod hub;
pub mod push;

use std::collections::{BTreeMap, HashMap, HashSet};
use std::convert::Infallible;
use std::sync::Arc;
use std::time::Duration as StdDuration;

use axum::{
    Json, Router,
    extract::{Query, State},
    http::{HeaderMap, HeaderValue, StatusCode},
    response::{
        IntoResponse, Response,
        sse::{Event, Sse},
    },
    routing::get,
};
use base64::{Engine as _, engine::general_purpose::URL_SAFE_NO_PAD};
use chrono::{DateTime, Duration, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value};
use sha2::{Digest, Sha256};
use sqlx::{FromRow, PgPool, Postgres, QueryBuilder};
use tokio::sync::mpsc;
use tokio_stream::wrappers::ReceiverStream;
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult},
    ids::{now_utc, today_brt},
};

use self::devices::check_device;
use self::hub::ALL_ENTITIES;

const DEFAULT_LIMIT: usize = 500;
const MAX_LIMIT: usize = 1000;
const WINDOW_DAYS: i64 = 90;
const MOBILE_WINDOW_DAYS: i64 = 30;
const CURSOR_VERSION: u32 = 1;
const SETTLE_SECS: i64 = 5;
const SSE_GATHER_MS: u64 = 1000;
const SSE_PING_SECS: u64 = 25;

const SCOPE_PERMISSIONS: &[&str] = &[
    "products.view_cost",
    "sales.view_all",
    "service_orders.view_all",
];

#[derive(Debug, Clone, Copy)]
struct SyncEntityDef {
    name: &'static str,
    table: &'static str,
    audit_type: Option<&'static str>,
    permission: &'static str,
}

/// Ordered in foreign-key dependency order (matching Go `syncer.entities`).
const ENTITIES: &[SyncEntityDef] = &[
    SyncEntityDef {
        name: "store",
        table: "store",
        audit_type: Some("Store"),
        permission: "stores.read",
    },
    SyncEntityDef {
        name: "warehouse",
        table: "warehouse",
        audit_type: Some("Warehouse"),
        permission: "warehouses.read",
    },
    SyncEntityDef {
        name: "category",
        table: "product_category",
        audit_type: Some("ProductCategory"),
        permission: "categories.read",
    },
    SyncEntityDef {
        name: "unit",
        table: "unit",
        audit_type: Some("Unit"),
        permission: "units.read",
    },
    SyncEntityDef {
        name: "brand",
        table: "brand",
        audit_type: Some("Brand"),
        permission: "brands.read",
    },
    SyncEntityDef {
        name: "payment_method",
        table: "payment_method",
        audit_type: Some("PaymentMethod"),
        permission: "payment_methods.read",
    },
    SyncEntityDef {
        name: "payment_term",
        table: "payment_term",
        audit_type: Some("PaymentTerm"),
        permission: "payment_terms.read",
    },
    SyncEntityDef {
        name: "product",
        table: "product",
        audit_type: Some("Product"),
        permission: "products.read",
    },
    SyncEntityDef {
        name: "service_order_question",
        table: "service_order_question",
        audit_type: Some("ServiceOrderQuestion"),
        permission: "service_order_questions.read",
    },
    SyncEntityDef {
        name: "stock_balance",
        table: "stock_balance",
        audit_type: None,
        permission: "stock.read",
    },
    SyncEntityDef {
        name: "partner",
        table: "partner",
        audit_type: Some("Partner"),
        permission: "partners.read",
    },
    SyncEntityDef {
        name: "cash_session",
        table: "cash_session",
        audit_type: Some("CashSession"),
        permission: "cash_sessions.open",
    },
    SyncEntityDef {
        name: "sales_order",
        table: "sales_order",
        audit_type: Some("SalesOrder"),
        permission: "sales.read",
    },
    SyncEntityDef {
        name: "service_order",
        table: "service_order",
        audit_type: Some("ServiceOrder"),
        permission: "service_orders.read",
    },
];

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/sync/changes", get(sync_changes))
        .route("/v1/sync/events", get(sync_events))
        .merge(devices::router())
}

// ---------------------------------------------------------------------------
// Cursor & Scope
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
pub struct CursorPosition {
    #[serde(rename = "t")]
    pub at: DateTime<Utc>,
    #[serde(rename = "i")]
    pub id: Uuid,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
pub struct SyncCursor {
    #[serde(rename = "v")]
    pub version: u32,
    #[serde(rename = "s")]
    pub scope: String,
    #[serde(rename = "e", default)]
    pub entities: BTreeMap<String, CursorPosition>,
    #[serde(rename = "d", default)]
    pub deletes: i64,
}

impl SyncCursor {
    pub fn empty(scope: String) -> Self {
        Self {
            version: CURSOR_VERSION,
            scope,
            entities: BTreeMap::new(),
            deletes: 0,
        }
    }

    pub fn encode(&self) -> String {
        let bytes = serde_json::to_vec(self).unwrap_or_default();
        URL_SAFE_NO_PAD.encode(bytes)
    }

    pub fn decode(raw: Option<&str>, expected_scope: &str) -> AppResult<Self> {
        let Some(text) = raw.map(str::trim).filter(|s| !s.is_empty()) else {
            return Ok(Self::empty(expected_scope.to_string()));
        };
        let bytes = URL_SAFE_NO_PAD
            .decode(text)
            .map_err(|_| AppError::invalid("since", "Cursor inválido."))?;
        let parsed: SyncCursor = serde_json::from_slice(&bytes)
            .map_err(|_| AppError::invalid("since", "Cursor inválido."))?;
        if parsed.version != CURSOR_VERSION || parsed.scope != expected_scope {
            return Err(AppError::problem(
                StatusCode::GONE,
                "sync_reset",
                "Recarregue os dados",
                "Os dados guardados mudaram de escopo ou estão velhos demais: carregue tudo de novo.",
            ));
        }
        Ok(parsed)
    }
}

pub fn compute_scope(caller: &Caller, mobile: bool) -> String {
    let mut h = Sha256::new();
    if mobile {
        h.update(b"mobile|");
    }
    let mut store_ids: Vec<String> = caller
        .store_scope()
        .unwrap_or(&[])
        .iter()
        .map(|u| u.to_string())
        .collect();
    store_ids.sort();
    h.update(store_ids.join(",").as_bytes());
    h.update(b"|");
    for e in ENTITIES {
        if caller.can(e.permission) {
            h.update(e.name.as_bytes());
            h.update(b",");
        }
    }
    h.update(b"|");
    for p in SCOPE_PERMISSIONS {
        if caller.can(p) {
            h.update(p.as_bytes());
            h.update(b",");
        }
    }
    let digest = hex::encode(h.finalize());
    digest[..16].to_string()
}

// ---------------------------------------------------------------------------
// DTOs
// ---------------------------------------------------------------------------

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct SyncChangesQuery {
    pub since: Option<String>,
    pub limit: Option<usize>,
    pub profile: Option<String>,
    pub device_id: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct SyncEventsQuery {
    pub device_id: Option<String>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SyncChangeItem {
    pub entity: String,
    pub op: String,
    pub id: Uuid,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub data: Option<Value>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SyncChangesResponse {
    pub cursor: String,
    pub more: bool,
    pub scope: String,
    pub changes: Vec<SyncChangeItem>,
}

// ---------------------------------------------------------------------------
// GET /v1/sync/changes
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/sync/changes",
    tag = "Sync",
    params(SyncChangesQuery),
    responses(
        (status = 200, body = SyncChangesResponse),
        (status = 410, description = "sync_reset")
    ),
    security(("Bearer" = []))
)]
pub async fn sync_changes(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    headers: HeaderMap,
    Query(query): Query<SyncChangesQuery>,
) -> AppResult<Json<SyncChangesResponse>> {
    let tenant = caller.allow("products.read")?;
    check_device(
        &state.db,
        &headers,
        query.device_id.as_deref(),
        &caller,
        tenant,
    )
    .await?;

    let mobile = match query.profile.as_deref() {
        None | Some("") | Some("desktop") => false,
        Some("mobile") => true,
        Some(_) => return Err(AppError::invalid("profile", "Informe desktop ou mobile.")),
    };
    let limit = match query.limit {
        None => DEFAULT_LIMIT,
        Some(n) if (1..=MAX_LIMIT).contains(&n) => n,
        Some(_) => return Err(AppError::invalid("limit", "Informe um limite de 1 a 1000.")),
    };

    let scope = compute_scope(&caller, mobile);
    let mut cur = SyncCursor::decode(query.since.as_deref(), &scope)?;
    let horizon = now_utc() - Duration::seconds(SETTLE_SECS);

    let mut out = Vec::new();
    let mut more = false;
    let mut remaining = limit;

    for e in ENTITIES {
        if !caller.can(e.permission) {
            continue;
        }
        if remaining == 0 {
            more = true;
            break;
        }
        let (rows, full) =
            fetch_upserts(&state.db, &state, tenant, &caller, mobile, e, &mut cur, horizon, remaining)
                .await?;
        remaining = remaining.saturating_sub(rows.len());
        out.extend(rows);
        more = more || full;
    }

    if !more && remaining > 0 {
        let (dels, full) =
            fetch_deletes(&state.db, tenant, &caller, &mut cur, horizon, remaining).await?;
        out.extend(dels);
        more = more || full;
    } else if remaining == 0 {
        more = true;
    }

    Ok(Json(SyncChangesResponse {
        cursor: cur.encode(),
        more,
        scope,
        changes: out,
    }))
}

fn push_entity_scope<'a>(
    qb: &mut QueryBuilder<'a, Postgres>,
    tenant: &'a str,
    caller: &'a Caller,
    mobile: bool,
    entity_name: &str,
) {
    let stores: Option<Vec<Uuid>> = caller.store_scope().map(|s| s.to_vec());
    let now = now_utc();
    let today = today_brt();

    match entity_name {
        "store" => {
            if let Some(s) = stores {
                qb.push(" AND id = ANY(");
                qb.push_bind(s);
                qb.push(")");
            }
        }
        "warehouse" => {
            if let Some(s) = stores {
                qb.push(" AND store_id = ANY(");
                qb.push_bind(s);
                qb.push(")");
            }
        }
        "stock_balance" => {
            if let Some(s) = stores {
                qb.push(" AND warehouse_id IN (SELECT id FROM public.warehouse WHERE tenant_id = ");
                qb.push_bind(tenant);
                qb.push(" AND store_id = ANY(");
                qb.push_bind(s);
                qb.push("))");
            }
        }
        "partner" => {
            qb.push(" AND is_customer");
        }
        "cash_session" => {
            if let Some(s) = stores {
                qb.push(" AND store_id = ANY(");
                qb.push_bind(s);
                qb.push(")");
            }
            qb.push(" AND operator_id = ");
            qb.push_bind(caller.user_id);
            if mobile {
                qb.push(" AND status = 'open'");
            } else {
                qb.push(" AND (status = 'open' OR opened_at >= ");
                qb.push_bind(now - Duration::days(WINDOW_DAYS));
                qb.push(")");
            }
        }
        "sales_order" => {
            if let Some(s) = stores {
                qb.push(" AND store_id = ANY(");
                qb.push_bind(s);
                qb.push(")");
            }
            if mobile || !caller.can("sales.view_all") {
                qb.push(" AND seller_id = ");
                qb.push_bind(caller.user_id);
            }
            let days = if mobile { MOBILE_WINDOW_DAYS } else { WINDOW_DAYS };
            qb.push(" AND issue_date >= ");
            qb.push_bind(today - Duration::days(days));
        }
        "service_order" => {
            if let Some(s) = stores {
                qb.push(" AND store_id = ANY(");
                qb.push_bind(s);
                qb.push(")");
            }
            if mobile || !caller.can("service_orders.view_all") {
                qb.push(" AND (technician_id = ");
                qb.push_bind(caller.user_id);
                qb.push(" OR attendant_id = ");
                qb.push_bind(caller.user_id);
                qb.push(")");
            }
            let days = if mobile { MOBILE_WINDOW_DAYS } else { WINDOW_DAYS };
            qb.push(" AND (status NOT IN ('delivered', 'cancelled') OR opened_at >= ");
            qb.push_bind(now - Duration::days(days));
            qb.push(")");
        }
        _ => {}
    }
}

#[allow(clippy::too_many_arguments)]
async fn fetch_upserts(
    pool: &PgPool,
    state: &AppState,
    tenant: &str,
    caller: &Caller,
    mobile: bool,
    entity: &SyncEntityDef,
    cur: &mut SyncCursor,
    horizon: DateTime<Utc>,
    limit: usize,
) -> AppResult<(Vec<SyncChangeItem>, bool)> {
    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(format!(
        "SELECT id, updated_at FROM public.{} WHERE tenant_id = ",
        entity.table
    ));
    qb.push_bind(tenant);
    push_entity_scope(&mut qb, tenant, caller, mobile, entity.name);
    qb.push(" AND updated_at IS NOT NULL AND updated_at <= ");
    qb.push_bind(horizon);

    if let Some(pos) = cur.entities.get(entity.name) {
        qb.push(" AND (updated_at, id) > (");
        qb.push_bind(pos.at);
        qb.push(", ");
        qb.push_bind(pos.id);
        qb.push(")");
    }
    qb.push(" ORDER BY updated_at, id LIMIT ");
    qb.push_bind((limit + 1) as i64);

    let mut pairs: Vec<(Uuid, DateTime<Utc>)> = qb.build_query_as().fetch_all(pool).await?;
    let full = pairs.len() > limit;
    if full {
        pairs.truncate(limit);
    }
    if pairs.is_empty() {
        return Ok((Vec::new(), false));
    }

    let ids: Vec<Uuid> = pairs.iter().map(|(id, _)| *id).collect();
    let payloads = load_entity_payloads(pool, state, tenant, caller, entity, &ids).await?;

    let mut items = Vec::with_capacity(pairs.len());
    for (id, at) in pairs {
        if let Some(data) = payloads.get(&id) {
            items.push(SyncChangeItem {
                entity: entity.name.to_string(),
                op: "upsert".to_string(),
                id,
                data: Some(data.clone()),
            });
        }
        cur.entities
            .insert(entity.name.to_string(), CursorPosition { at, id });
    }
    Ok((items, full))
}

/// Loads rows for `ids` as camelCase JSON objects, masking restricted fields (`view_cost`, `passwordHint`).
async fn load_entity_payloads(
    pool: &PgPool,
    state: &AppState,
    tenant: &str,
    caller: &Caller,
    entity: &SyncEntityDef,
    ids: &[Uuid],
) -> AppResult<HashMap<Uuid, Value>> {
    if entity.name == "stock_balance" {
        #[derive(FromRow)]
        struct Bal {
            id: Uuid,
            product_id: Uuid,
            warehouse_id: Uuid,
            quantity: Decimal,
            reserved_quantity: Decimal,
            average_cost: Decimal,
            last_movement_at: Option<DateTime<Utc>>,
            updated_at: DateTime<Utc>,
        }
        let rows: Vec<Bal> = sqlx::query_as(
            r#"
            SELECT id, product_id, warehouse_id, quantity, reserved_quantity, average_cost, last_movement_at, updated_at
            FROM public.stock_balance
            WHERE tenant_id = $1 AND id = ANY($2)
            "#,
        )
        .bind(tenant)
        .bind(ids)
        .fetch_all(pool)
        .await?;
        let can_cost = caller.can("products.view_cost");
        let mut map = HashMap::with_capacity(rows.len());
        for b in rows {
            let mut obj = Map::new();
            obj.insert("id".into(), serde_json::json!(b.id));
            obj.insert("productId".into(), serde_json::json!(b.product_id));
            obj.insert("warehouseId".into(), serde_json::json!(b.warehouse_id));
            obj.insert("quantity".into(), serde_json::json!(b.quantity.to_string()));
            obj.insert(
                "reservedQuantity".into(),
                serde_json::json!(b.reserved_quantity.to_string()),
            );
            obj.insert(
                "availableQuantity".into(),
                serde_json::json!((b.quantity - b.reserved_quantity).to_string()),
            );
            if can_cost {
                obj.insert(
                    "averageCost".into(),
                    serde_json::json!(b.average_cost.to_string()),
                );
            }
            obj.insert(
                "lastMovementAt".into(),
                serde_json::json!(b.last_movement_at),
            );
            obj.insert("updatedAt".into(), serde_json::json!(b.updated_at));
            map.insert(b.id, Value::Object(obj));
        }
        return Ok(map);
    }

    let sql = format!(
        "SELECT id, row_to_json(t) FROM public.{} t WHERE t.tenant_id = $1 AND t.id = ANY($2)",
        entity.table
    );
    let rows: Vec<(Uuid, Value)> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(ids)
        .fetch_all(pool)
        .await?;

    let can_cost = caller.can("products.view_cost");
    let can_view_all_so = caller.can("service_orders.view_all");

    let mut map = HashMap::with_capacity(rows.len());
    for (id, raw) in rows {
        let mut obj = snake_to_camel_value(raw);
        if let Value::Object(ref mut m) = obj {
            m.remove("tenantId");
            if !can_cost {
                m.remove("costPrice");
                m.remove("averageCost");
                m.remove("totalCost");
                m.remove("unitCost");
            }
            if entity.name == "product" || entity.name == "store" || entity.name == "category" {
                if let Some(Value::String(path)) = m.get("imagePath").cloned() {
                    if let Some(u) = state.images.url(Some(&path)) {
                        m.insert("imageUrl".into(), Value::String(u));
                    }
                    if let Some(tu) = state.images.thumbnail_url(Some(&path)) {
                        m.insert("thumbnailUrl".into(), Value::String(tu));
                    }
                }
            }
            if entity.name == "service_order" {
                if let Some(Value::String(p)) = m.remove("customerSignaturePath") {
                    m.insert(
                        "customerSignatureUrl".into(),
                        Value::String(state.images.presigned(&p)),
                    );
                }
                if let Some(Value::String(p)) = m.remove("technicianSignaturePath") {
                    m.insert(
                        "technicianSignatureUrl".into(),
                        Value::String(state.images.presigned(&p)),
                    );
                }
            }
        }
        map.insert(id, obj);
    }

    // Attach child arrays for aggregate entities
    match entity.name {
        "partner" => {
            attach_children(pool, tenant, ids, "partner_address", "partner_id", "addresses", &mut map, false, false).await?;
            attach_children(pool, tenant, ids, "partner_contact", "partner_id", "contacts", &mut map, false, false).await?;
        }
        "sales_order" => {
            attach_children(pool, tenant, ids, "sales_order_item", "sales_order_id", "items", &mut map, !can_cost, false).await?;
            attach_children(pool, tenant, ids, "sales_order_payment", "sales_order_id", "payments", &mut map, false, false).await?;
        }
        "service_order" => {
            attach_children(pool, tenant, ids, "service_order_equipment", "service_order_id", "equipments", &mut map, false, !can_view_all_so).await?;
            attach_children(pool, tenant, ids, "service_order_item", "service_order_id", "items", &mut map, !can_cost, false).await?;
            attach_children(pool, tenant, ids, "service_order_answer", "service_order_id", "answers", &mut map, false, false).await?;
            attach_children(pool, tenant, ids, "service_order_payment", "service_order_id", "payments", &mut map, false, false).await?;
        }
        _ => {}
    }

    Ok(map)
}

#[allow(clippy::too_many_arguments)]
async fn attach_children(
    pool: &PgPool,
    tenant: &str,
    parent_ids: &[Uuid],
    table: &str,
    fk_col: &str,
    field_name: &str,
    parents: &mut HashMap<Uuid, Value>,
    strip_cost: bool,
    strip_password_hint: bool,
) -> AppResult<()> {
    let sql = format!(
        "SELECT {fk_col}, row_to_json(c) FROM public.{table} c WHERE c.tenant_id = $1 AND c.{fk_col} = ANY($2) ORDER BY c.id"
    );
    let rows: Vec<(Uuid, Value)> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(parent_ids)
        .fetch_all(pool)
        .await?;

    let mut grouped: HashMap<Uuid, Vec<Value>> = HashMap::new();
    for (pid, raw) in rows {
        let mut obj = snake_to_camel_value(raw);
        if let Value::Object(ref mut m) = obj {
            m.remove("tenantId");
            if strip_cost {
                m.remove("unitCost");
            }
            if strip_password_hint {
                m.remove("passwordHint");
            }
        }
        grouped.entry(pid).or_default().push(obj);
    }

    for (pid, parent_val) in parents.iter_mut() {
        if let Value::Object(m) = parent_val {
            let arr = grouped.remove(pid).unwrap_or_default();
            m.insert(field_name.to_string(), Value::Array(arr));
        }
    }
    Ok(())
}

fn snake_to_camel_key(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    let mut upper_next = false;
    for ch in s.chars() {
        if ch == '_' {
            upper_next = true;
        } else if upper_next {
            out.push(ch.to_ascii_uppercase());
            upper_next = false;
        } else {
            out.push(ch);
        }
    }
    out
}

fn snake_to_camel_value(v: Value) -> Value {
    match v {
        Value::Object(map) => {
            let mut out = Map::with_capacity(map.len());
            for (k, val) in map {
                out.insert(snake_to_camel_key(&k), val);
            }
            Value::Object(out)
        }
        other => other,
    }
}

async fn fetch_deletes(
    pool: &PgPool,
    tenant: &str,
    caller: &Caller,
    cur: &mut SyncCursor,
    horizon: DateTime<Utc>,
    limit: usize,
) -> AppResult<(Vec<SyncChangeItem>, bool)> {
    let audit_types: Vec<&str> = ENTITIES
        .iter()
        .filter(|e| caller.can(e.permission))
        .filter_map(|e| e.audit_type)
        .collect();
    if audit_types.is_empty() {
        return Ok((Vec::new(), false));
    }
    let audit_to_entity: HashMap<&str, &SyncEntityDef> = ENTITIES
        .iter()
        .filter_map(|e| e.audit_type.map(|t| (t, e)))
        .collect();

    let horizon_ms = horizon.timestamp_millis();
    let rows: Vec<(i64, String, Uuid)> = sqlx::query_as(
        r#"
        SELECT r.revision_id, r.entity_type, r.entity_id
        FROM public.audit_record r
        JOIN public.audit_revision v ON v.tenant_id = r.tenant_id AND v.id = r.revision_id
        WHERE r.tenant_id = $1
          AND r.rev_type = 2
          AND r.entity_type = ANY($2)
          AND r.revision_id > $3
          AND v."timestamp" <= $4
        ORDER BY r.revision_id, r.entity_type, r.entity_id
        LIMIT $5
        "#,
    )
    .bind(tenant)
    .bind(&audit_types)
    .bind(cur.deletes)
    .bind(horizon_ms)
    .bind((limit + 1) as i64)
    .fetch_all(pool)
    .await?;

    let full = rows.len() > limit;
    let take_len = rows.len().min(limit);
    let mut items = Vec::with_capacity(take_len);

    // Group candidate deleted IDs per table so we filter out any restored records
    let mut by_table: HashMap<&str, Vec<Uuid>> = HashMap::new();
    for (_, etype, eid) in rows.iter().take(take_len) {
        if let Some(def) = audit_to_entity.get(etype.as_str()) {
            by_table.entry(def.table).or_default().push(*eid);
        }
    }
    let mut alive: HashMap<&str, HashSet<Uuid>> = HashMap::new();
    for (table, ids) in by_table {
        let sql = format!("SELECT id FROM public.{table} WHERE tenant_id = $1 AND id = ANY($2)");
        let found: Vec<Uuid> = sqlx::query_scalar(&sql)
            .bind(tenant)
            .bind(&ids)
            .fetch_all(pool)
            .await?;
        alive.insert(table, found.into_iter().collect());
    }

    for (rev_id, etype, eid) in rows.into_iter().take(take_len) {
        if let Some(def) = audit_to_entity.get(etype.as_str()) {
            let is_restored = alive
                .get(def.table)
                .is_some_and(|set| set.contains(&eid));
            if !is_restored {
                items.push(SyncChangeItem {
                    entity: def.name.to_string(),
                    op: "delete".to_string(),
                    id: eid,
                    data: None,
                });
            }
        }
        cur.deletes = rev_id;
    }

    Ok((items, full))
}

// ---------------------------------------------------------------------------
// GET /v1/sync/events (SSE)
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/sync/events",
    tag = "Sync",
    params(SyncEventsQuery),
    responses((status = 200, description = "Fluxo text/event-stream de mudanças")),
    security(("Bearer" = []))
)]
pub async fn sync_events(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    headers: HeaderMap,
    Query(query): Query<SyncEventsQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("products.read")?.to_string();
    check_device(
        &state.db,
        &headers,
        query.device_id.as_deref(),
        &caller,
        &tenant,
    )
    .await?;

    let readable: Vec<&'static str> = ENTITIES
        .iter()
        .filter(|e| caller.can(e.permission))
        .map(|e| e.name)
        .collect();

    let (tx, rx) = mpsc::channel::<Result<Event, Infallible>>(32);
    let mut sub = state.change_hub.subscribe();
    let mut shutdown = state.change_hub.shutdown_rx();
    let expires_at = caller.expires_at;

    tokio::spawn(async move {
        // Initial retry directive + comment to open stream immediately
        let init_event = Event::default()
            .retry(StdDuration::from_secs(5))
            .comment("ok");
        if tx.send(Ok(init_event)).await.is_err() {
            return;
        }

        let until_expiry = (expires_at - Utc::now())
            .to_std()
            .unwrap_or_else(|_| StdDuration::from_secs(0));
        let expiry_sleep = tokio::time::sleep(until_expiry);
        tokio::pin!(expiry_sleep);

        let mut ping_interval = tokio::time::interval(StdDuration::from_secs(SSE_PING_SECS));
        ping_interval.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);
        ping_interval.tick().await; // consume immediate first tick

        let mut pending: HashSet<&'static str> = HashSet::new();
        let mut gather_deadline: Option<tokio::time::Instant> = None;

        loop {
            let gather_fut = async {
                match gather_deadline {
                    Some(d) => tokio::time::sleep_until(d).await,
                    None => std::future::pending::<()>().await,
                }
            };

            tokio::select! {
                _ = shutdown.changed() => break,
                _ = &mut expiry_sleep => break,
                ev = sub.recv() => {
                    match ev {
                        Ok(change) if change.tenant == tenant => {
                            for &name in &readable {
                                if change.entity == ALL_ENTITIES || change.entity == name {
                                    pending.insert(name);
                                }
                            }
                            if !pending.is_empty() && gather_deadline.is_none() {
                                gather_deadline = Some(
                                    tokio::time::Instant::now() + StdDuration::from_millis(SSE_GATHER_MS),
                                );
                            }
                        }
                        Ok(_) => {}
                        Err(tokio::sync::broadcast::error::RecvError::Lagged(_)) => {
                            for &name in &readable {
                                pending.insert(name);
                            }
                            if !pending.is_empty() && gather_deadline.is_none() {
                                gather_deadline = Some(
                                    tokio::time::Instant::now() + StdDuration::from_millis(SSE_GATHER_MS),
                                );
                            }
                        }
                        Err(tokio::sync::broadcast::error::RecvError::Closed) => break,
                    }
                }
                _ = gather_fut => {
                    gather_deadline = None;
                    if !pending.is_empty() {
                        let mut names: Vec<&'static str> = pending.drain().collect();
                        names.sort_unstable();
                        let data = serde_json::json!({ "entities": names }).to_string();
                        if tx.send(Ok(Event::default().event("change").data(data))).await.is_err() {
                            break;
                        }
                    }
                }
                _ = ping_interval.tick() => {
                    if tx.send(Ok(Event::default().comment("ping"))).await.is_err() {
                        break;
                    }
                }
            }
        }
    });

    let mut resp = Sse::new(ReceiverStream::new(rx)).into_response();
    resp.headers_mut().insert(
        axum::http::header::CACHE_CONTROL,
        HeaderValue::from_static("no-cache"),
    );
    resp.headers_mut()
        .insert("x-accel-buffering", HeaderValue::from_static("no"));
    Ok(resp)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn sync_cursor_roundtrip_and_reset() {
        let mut c = SyncCursor::empty("abcdef0123456789".into());
        c.deletes = 42;
        c.entities.insert(
            "product".into(),
            CursorPosition {
                at: Utc::now(),
                id: crate::core::ids::new_id(),
            },
        );
        let encoded = c.encode();
        let decoded = SyncCursor::decode(Some(&encoded), "abcdef0123456789").unwrap();
        assert_eq!(decoded.version, CURSOR_VERSION);
        assert_eq!(decoded.deletes, 42);
        assert!(decoded.entities.contains_key("product"));

        // Mismatched scope -> 410 sync_reset
        let err = SyncCursor::decode(Some(&encoded), "0000000000000000").unwrap_err();
        match err {
            AppError::Problem { status, code, .. } => {
                assert_eq!(status, StatusCode::GONE);
                assert_eq!(code, "sync_reset");
            }
            other => panic!("expected 410 sync_reset, got {other:?}"),
        }
    }

    #[test]
    fn snake_to_camel_works() {
        assert_eq!(snake_to_camel_key("sale_price"), "salePrice");
        assert_eq!(snake_to_camel_key("id"), "id");
        assert_eq!(snake_to_camel_key("city_ibge_code"), "cityIbgeCode");
    }
}
