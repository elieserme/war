use std::collections::{HashMap, HashSet};
use std::sync::{Arc, OnceLock};

use axum::{
    Json, Router,
    extract::{Multipart, Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Utc};
use regex::Regex;
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, Transaction};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::{REV_ADD, REV_DEL, REV_MOD, RevisionView, list_revisions, list_trash, record_audit},
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, slugify},
    pagination::{PageQuery, PageResponse, search_pattern},
    storage::read_multipart_file,
};

pub const CATEGORY_ENTITY: &str = "ProductCategory";
pub const PAYMENT_METHOD_ENTITY: &str = "PaymentMethod";
pub const PAYMENT_TERM_ENTITY: &str = "PaymentTerm";
const MAX_CATEGORY_DEPTH: i32 = 3;

const PAYMENT_METHOD_KINDS: &[&str] = &[
    "cash",
    "pix",
    "debit_card",
    "credit_card",
    "bank_slip",
    "bank_transfer",
    "store_credit",
    "voucher",
    "other",
];

fn slug_regex() -> &'static Regex {
    static RE: OnceLock<Regex> = OnceLock::new();
    RE.get_or_init(|| Regex::new(r"^[a-z0-9]+(-[a-z0-9]+)*$").unwrap())
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        // Product categories
        .route("/v1/product-categories", get(list_categories).post(create_category))
        .route("/v1/product-categories/tree", get(category_tree))
        .route("/v1/product-categories/trash", get(trash_categories))
        .route(
            "/v1/product-categories/{id}",
            get(get_category)
                .put(update_category)
                .delete(delete_category),
        )
        .route("/v1/product-categories/{id}/restore", post(restore_category))
        .route("/v1/product-categories/{id}/revisions", get(category_revisions))
        .route(
            "/v1/product-categories/{id}/image",
            put(put_category_image).delete(delete_category_image),
        )
        // Payment methods
        .route("/v1/payment-methods", get(list_payment_methods).post(create_payment_method))
        .route("/v1/payment-methods/trash", get(trash_payment_methods))
        .route(
            "/v1/payment-methods/{id}",
            get(get_payment_method)
                .put(update_payment_method)
                .delete(delete_payment_method),
        )
        .route("/v1/payment-methods/{id}/restore", post(restore_payment_method))
        .route("/v1/payment-methods/{id}/revisions", get(payment_method_revisions))
        // Payment terms
        .route("/v1/payment-terms", get(list_payment_terms).post(create_payment_term))
        .route("/v1/payment-terms/trash", get(trash_payment_terms))
        .route(
            "/v1/payment-terms/{id}",
            get(get_payment_term)
                .put(update_payment_term)
                .delete(delete_payment_term),
        )
        .route("/v1/payment-terms/{id}/restore", post(restore_payment_term))
        .route("/v1/payment-terms/{id}/revisions", get(payment_term_revisions))
}

fn trim_opt(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn created_response<T: Serialize>(body: T, location: &str) -> Response {
    let mut res = (StatusCode::CREATED, Json(body)).into_response();
    if let Ok(loc) = HeaderValue::from_str(location) {
        res.headers_mut().insert(header::LOCATION, loc);
    }
    res
}

async fn load_deleted_snapshot(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    entity: &str,
    id: Uuid,
) -> AppResult<Value> {
    let last: Option<(i16, Value)> = sqlx::query_as(
        r#"
        SELECT rev_type, data FROM public.audit_record
        WHERE tenant_id = $1 AND entity_type = $2 AND entity_id = $3
        ORDER BY revision_id DESC LIMIT 1
        "#,
    )
    .bind(tenant)
    .bind(entity)
    .bind(id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some((rev_type, data)) = last else {
        return Err(AppError::not_found());
    };
    if rev_type != REV_DEL {
        return Err(AppError::conflict(
            "conflict",
            "Este registro não está na lixeira.",
        ));
    }
    Ok(data)
}

// ============================================================================
// PRODUCT CATEGORIES
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct CategoryRow {
    id: Uuid,
    parent_id: Option<Uuid>,
    name: String,
    slug: String,
    description: Option<String>,
    image_path: Option<String>,
    sort_order: i32,
    active: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CategoryView {
    pub id: Uuid,
    pub parent_id: Option<Uuid>,
    pub name: String,
    pub slug: String,
    pub description: Option<String>,
    pub sort_order: i32,
    pub active: bool,
    pub image_url: Option<String>,
    pub image_thumb_url: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Serialize, ToSchema)]
pub struct CategoryTreeNode {
    pub data: CategoryView,
    #[schema(no_recursion)]
    pub children: Vec<CategoryTreeNode>,
}

impl CategoryRow {
    fn to_view(&self, state: &AppState) -> CategoryView {
        CategoryView {
            id: self.id,
            parent_id: self.parent_id,
            name: self.name.clone(),
            slug: self.slug.clone(),
            description: self.description.clone(),
            sort_order: self.sort_order,
            active: self.active,
            image_url: state.images.url(self.image_path.as_deref()),
            image_thumb_url: state.images.thumbnail_url(self.image_path.as_deref()),
            created_at: self.created_at,
            updated_at: self.updated_at,
        }
    }

    fn snapshot(&self) -> Value {
        json!({
            "id": self.id,
            "parentId": self.parent_id,
            "name": self.name,
            "slug": self.slug,
            "description": self.description,
            "imagePath": self.image_path,
            "sortOrder": self.sort_order,
            "active": self.active,
            "createdAt": self.created_at,
            "updatedAt": self.updated_at,
        })
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CategoryRequest {
    pub parent_id: Option<Uuid>,
    pub name: Option<String>,
    pub slug: Option<String>,
    pub description: Option<String>,
    pub sort_order: Option<i32>,
    pub active: Option<bool>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct CategoryQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub active: Option<bool>,
}

async fn validate_category(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    self_id: Option<Uuid>,
    req: &CategoryRequest,
) -> AppResult<(Option<Uuid>, String, String, Option<String>, i32, bool)> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    if let Some(desc) = req.description.as_deref() {
        if desc.chars().count() > 5000 {
            errs.add("description", "deve ter no máximo 5000 caracteres");
        }
    }
    let slug = match trim_opt(req.slug.as_deref()) {
        Some(s) => {
            if s.chars().count() > 255 {
                errs.add("slug", "deve ter no máximo 255 caracteres");
            }
            if !slug_regex().is_match(&s) {
                errs.add("slug", "Use letras minúsculas, números e hífens.");
            }
            s
        }
        None => name.as_deref().map(slugify).unwrap_or_default(),
    };
    errs.check()?;

    if let Some(parent_id) = req.parent_id {
        let parent_exists: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.product_category WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(parent_id)
        .fetch_one(&mut **tx)
        .await?;
        if !parent_exists {
            return Err(AppError::invalid("parentId", "Categoria pai não encontrada."));
        }

        let below = if let Some(sid) = self_id {
            let max_level: Option<i32> = sqlx::query_scalar(
                r#"
                WITH RECURSIVE below (id, level) AS (
                    SELECT id, 1 FROM public.product_category WHERE tenant_id = $1 AND id = $2
                    UNION ALL
                    SELECT c.id, b.level + 1 FROM public.product_category c
                    JOIN below b ON c.parent_id = b.id
                    WHERE c.tenant_id = $1 AND b.level < 50
                )
                SELECT MAX(level) FROM below
                "#,
            )
            .bind(tenant)
            .bind(sid)
            .fetch_one(&mut **tx)
            .await?;
            max_level.unwrap_or(1).max(1) - 1
        } else {
            0
        };

        let limit = (MAX_CATEGORY_DEPTH - below).max(0);
        let mut depth = 1;
        let mut cur = Some(parent_id);
        while let Some(cid) = cur {
            if self_id == Some(cid) {
                return Err(AppError::invalid(
                    "parentId",
                    "A categoria não pode ficar abaixo dela mesma.",
                ));
            }
            depth += 1;
            if depth > limit {
                return Err(AppError::invalid(
                    "parentId",
                    format!("Máximo de {limit} níveis."),
                ));
            }
            let next: Option<Option<Uuid>> = sqlx::query_scalar(
                "SELECT parent_id FROM public.product_category WHERE tenant_id = $1 AND id = $2",
            )
            .bind(tenant)
            .bind(cid)
            .fetch_optional(&mut **tx)
            .await?;
            cur = next.flatten();
        }
    }

    Ok((
        req.parent_id,
        name.unwrap(),
        slug,
        trim_opt(req.description.as_deref()),
        req.sort_order.unwrap_or(0),
        req.active.unwrap_or(true),
    ))
}

fn build_category_tree(rows: Vec<CategoryView>) -> Vec<CategoryTreeNode> {
    let known: HashSet<Uuid> = rows.iter().map(|r| r.id).collect();
    let mut roots: Vec<CategoryView> = Vec::new();
    let mut by_parent: HashMap<Uuid, Vec<CategoryView>> = HashMap::new();
    for item in rows {
        match item.parent_id {
            Some(pid) if known.contains(&pid) => by_parent.entry(pid).or_default().push(item),
            _ => roots.push(item),
        }
    }
    let mut visited = HashSet::new();
    fn walk(
        list: Vec<CategoryView>,
        by_parent: &mut HashMap<Uuid, Vec<CategoryView>>,
        visited: &mut HashSet<Uuid>,
    ) -> Vec<CategoryTreeNode> {
        let mut out = Vec::with_capacity(list.len());
        for node in list {
            if !visited.insert(node.id) {
                continue;
            }
            let kids = by_parent.remove(&node.id).unwrap_or_default();
            let children = walk(kids, by_parent, visited);
            out.push(CategoryTreeNode {
                data: node,
                children,
            });
        }
        out
    }
    walk(roots, &mut by_parent, &mut visited)
}

#[utoipa::path(
    get,
    path = "/v1/product-categories/tree",
    tag = "registers",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Árvore de categorias de produtos", body = [CategoryTreeNode]))
)]
pub async fn category_tree(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<Vec<CategoryTreeNode>>> {
    let tenant = caller.allow("categories.read")?;
    let rows: Vec<CategoryRow> = sqlx::query_as(
        r#"
        SELECT id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        FROM public.product_category
        WHERE tenant_id = $1
        ORDER BY sort_order, name, id
        "#,
    )
    .bind(tenant)
    .fetch_all(&state.db)
    .await?;
    let views: Vec<CategoryView> = rows.iter().map(|r| r.to_view(&state)).collect();
    Ok(Json(build_category_tree(views)))
}

#[utoipa::path(
    get,
    path = "/v1/product-categories",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(CategoryQuery),
    responses((status = 200, description = "Categorias de produtos", body = [CategoryView]))
)]
pub async fn list_categories(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<CategoryQuery>,
) -> AppResult<PageResponse<CategoryView>> {
    let tenant = caller.allow("categories.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.product_category
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4)
               OR public.search_text(slug) LIKE public.search_text($4))
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<CategoryRow> = sqlx::query_as(
        r#"
        SELECT id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        FROM public.product_category
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4)
               OR public.search_text(slug) LIKE public.search_text($4))
        ORDER BY sort_order, name, id
        LIMIT $5 OFFSET $6
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    Ok(PageResponse {
        items: rows.iter().map(|r| r.to_view(&state)).collect(),
        page,
        size,
        total,
        base_path: "/v1/product-categories".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/product-categories/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 200, description = "Categoria encontrada", body = CategoryView))
)]
pub async fn get_category(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CategoryView>> {
    let tenant = caller.allow("categories.read")?;
    let row: CategoryRow = sqlx::query_as(
        r#"
        SELECT id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        FROM public.product_category WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row.to_view(&state)))
}

#[utoipa::path(
    post,
    path = "/v1/product-categories",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = CategoryRequest,
    responses((status = 201, description = "Categoria criada", body = CategoryView))
)]
pub async fn create_category(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<CategoryRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("categories.create")?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let (parent_id, name, slug, description, sort_order, active) =
        validate_category(&mut tx, tenant, None, &req).await?;

    let row: CategoryRow = sqlx::query_as(
        r#"
        INSERT INTO public.product_category (
            tenant_id, id, parent_id, name, slug, description, sort_order, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$9,$10)
        RETURNING id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(parent_id)
    .bind(&name)
    .bind(&slug)
    .bind(&description)
    .bind(sort_order)
    .bind(active)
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
        CATEGORY_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(
        row.to_view(&state),
        &format!("/v1/product-categories/{id}"),
    ))
}

#[utoipa::path(
    put,
    path = "/v1/product-categories/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    request_body = CategoryRequest,
    responses((status = 200, description = "Categoria atualizada", body = CategoryView))
)]
pub async fn update_category(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<CategoryRequest>,
) -> AppResult<Json<CategoryView>> {
    let tenant = caller.allow("categories.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let exists: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.product_category WHERE tenant_id = $1 AND id = $2)",
    )
    .bind(tenant)
    .bind(id)
    .fetch_one(&mut *tx)
    .await?;
    if !exists {
        return Err(AppError::not_found());
    }
    let (parent_id, name, slug, description, sort_order, active) =
        validate_category(&mut tx, tenant, Some(id), &req).await?;

    let row: CategoryRow = sqlx::query_as(
        r#"
        UPDATE public.product_category
        SET parent_id = $3, name = $4, slug = $5, description = $6, sort_order = $7, active = $8,
            updated_at = $9, updated_by = $10
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(parent_id)
    .bind(&name)
    .bind(&slug)
    .bind(&description)
    .bind(sort_order)
    .bind(active)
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
        CATEGORY_ENTITY,
        row.id,
        REV_MOD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row.to_view(&state)))
}

#[utoipa::path(
    delete,
    path = "/v1/product-categories/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 204, description = "Categoria excluída"))
)]
pub async fn delete_category(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("categories.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: CategoryRow = sqlx::query_as(
        r#"
        SELECT id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        FROM public.product_category WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    sqlx::query("DELETE FROM public.product_category WHERE tenant_id = $1 AND id = $2")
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
        CATEGORY_ENTITY,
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
    path = "/v1/product-categories/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Categorias na lixeira", body = [RevisionView]))
)]
pub async fn trash_categories(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("categories.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, CATEGORY_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/product-categories/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/product-categories/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 200, description = "Categoria restaurada", body = CategoryView))
)]
pub async fn restore_category(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CategoryView>> {
    let tenant = caller.allow("categories.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, CATEGORY_ENTITY, id).await?;
    let parent_id = data
        .get("parentId")
        .and_then(|v| v.as_str())
        .and_then(|s| Uuid::parse_str(s).ok());
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let slug = data.get("slug").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let description = data.get("description").and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let image_path = data.get("imagePath").and_then(|v| v.as_str()).map(ToOwned::to_owned);
    let sort_order = data.get("sortOrder").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    let row: CategoryRow = sqlx::query_as(
        r#"
        INSERT INTO public.product_category (
            tenant_id, id, parent_id, name, slug, description, image_path, sort_order, active,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$10,$11)
        RETURNING id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(parent_id)
    .bind(&name)
    .bind(&slug)
    .bind(&description)
    .bind(&image_path)
    .bind(sort_order)
    .bind(active)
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
        CATEGORY_ENTITY,
        row.id,
        REV_ADD,
        &row.snapshot(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row.to_view(&state)))
}

#[utoipa::path(
    get,
    path = "/v1/product-categories/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 200, description = "Histórico da categoria", body = [RevisionView]))
)]
pub async fn category_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("categories.audit")?;
    let revs = list_revisions(&state.db, tenant, CATEGORY_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

#[utoipa::path(
    put,
    path = "/v1/product-categories/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 200, description = "Imagem atualizada", body = CategoryView))
)]
pub async fn put_category_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    multipart: Multipart,
) -> AppResult<Json<CategoryView>> {
    let tenant = caller.allow("categories.update")?;
    caller.require_writable()?;
    let (data, _) = read_multipart_file(multipart).await?;
    let prefix = format!("{tenant}/categories/{id}");
    let new_key = state.images.upload_image(&prefix, data).await?;

    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.product_category WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        state.images.delete(&new_key).await;
        return Err(AppError::not_found());
    };
    let row: CategoryRow = match sqlx::query_as(
        r#"
        UPDATE public.product_category SET image_path = $3, updated_at = $4, updated_by = $5
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, parent_id, name, slug, description, image_path, sort_order, active, created_at, updated_at
        "#,
    )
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
    Ok(Json(row.to_view(&state)))
}

#[utoipa::path(
    delete,
    path = "/v1/product-categories/{id}/image",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da categoria")),
    responses((status = 204, description = "Imagem removida"))
)]
pub async fn delete_category_image(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("categories.update")?;
    caller.require_writable()?;
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> = sqlx::query_scalar(
        "SELECT image_path FROM public.product_category WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(old_path) = prev else {
        return Err(AppError::not_found());
    };
    sqlx::query(
        "UPDATE public.product_category SET image_path = NULL, updated_at = $3, updated_by = $4 WHERE tenant_id = $1 AND id = $2",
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

// ============================================================================
// PAYMENT METHODS
// ============================================================================

#[derive(Debug, Clone, FromRow)]
struct PaymentMethodRow {
    id: Uuid,
    name: String,
    kind: String,
    financial_account_id: Option<Uuid>,
    fee_percent: Decimal,
    days_to_settle: i32,
    max_installments: i16,
    generates_receivable: bool,
    allows_change: bool,
    available_in_pos: bool,
    sort_order: i32,
    active: bool,
    created_at: Option<DateTime<Utc>>,
    updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentMethodView {
    pub id: Uuid,
    pub name: String,
    pub kind: String,
    pub financial_account_id: Option<Uuid>,
    pub fee_percent: String,
    pub days_to_settle: i32,
    pub max_installments: i16,
    pub generates_receivable: bool,
    pub allows_change: bool,
    pub available_in_pos: bool,
    pub sort_order: i32,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

impl From<PaymentMethodRow> for PaymentMethodView {
    fn from(r: PaymentMethodRow) -> Self {
        Self {
            id: r.id,
            name: r.name,
            kind: r.kind,
            financial_account_id: r.financial_account_id,
            fee_percent: format!("{:.4}", r.fee_percent.round_dp(4)),
            days_to_settle: r.days_to_settle,
            max_installments: r.max_installments,
            generates_receivable: r.generates_receivable,
            allows_change: r.allows_change,
            available_in_pos: r.available_in_pos,
            sort_order: r.sort_order,
            active: r.active,
            created_at: r.created_at,
            updated_at: r.updated_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentMethodRequest {
    pub name: Option<String>,
    pub kind: Option<String>,
    pub financial_account_id: Option<Uuid>,
    pub fee_percent: Option<Decimal>,
    pub days_to_settle: Option<i32>,
    pub max_installments: Option<i16>,
    pub generates_receivable: Option<bool>,
    pub allows_change: Option<bool>,
    pub available_in_pos: Option<bool>,
    pub sort_order: Option<i32>,
    pub active: Option<bool>,
}

async fn validate_payment_method(
    tx: &mut Transaction<'_, Postgres>,
    tenant: &str,
    req: &PaymentMethodRequest,
) -> AppResult<(
    String,
    String,
    Option<Uuid>,
    Decimal,
    i32,
    i16,
    bool,
    bool,
    bool,
    i32,
    bool,
)> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let kind = req.kind.as_deref().unwrap_or_default().to_string();
    if !PAYMENT_METHOD_KINDS.contains(&kind.as_str()) {
        errs.add("kind", "tipo de forma de pagamento inválido");
    }
    let fee = req.fee_percent.unwrap_or(Decimal::ZERO);
    if fee.is_sign_negative() || fee > Decimal::from(100) {
        errs.add("feePercent", "deve estar entre 0 e 100");
    }
    let days = req.days_to_settle.unwrap_or(0);
    if !(0..=365).contains(&days) {
        errs.add("daysToSettle", "deve estar entre 0 e 365");
    }
    let max_inst = req.max_installments.unwrap_or(1);
    if !(1..=48).contains(&max_inst) {
        errs.add("maxInstallments", "deve estar entre 1 e 48");
    }
    errs.check()?;

    if let Some(acct) = req.financial_account_id {
        let found: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.financial_account WHERE tenant_id = $1 AND id = $2)",
        )
        .bind(tenant)
        .bind(acct)
        .fetch_one(&mut **tx)
        .await?;
        if !found {
            return Err(AppError::invalid(
                "financialAccountId",
                "Conta financeira não encontrada.",
            ));
        }
    }

    Ok((
        name.unwrap(),
        kind,
        req.financial_account_id,
        fee.round_dp(4),
        days,
        max_inst,
        req.generates_receivable.unwrap_or(false),
        req.allows_change.unwrap_or(false),
        req.available_in_pos.unwrap_or(true),
        req.sort_order.unwrap_or(0),
        req.active.unwrap_or(true),
    ))
}

#[utoipa::path(
    get,
    path = "/v1/payment-methods",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(CategoryQuery),
    responses((status = 200, description = "Formas de pagamento", body = [PaymentMethodView]))
)]
pub async fn list_payment_methods(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<CategoryQuery>,
) -> AppResult<PageResponse<PaymentMethodView>> {
    let tenant = caller.allow("payment_methods.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.payment_method
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4))
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let rows: Vec<PaymentMethodRow> = sqlx::query_as(
        r#"
        SELECT id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
               generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        FROM public.payment_method
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4))
        ORDER BY sort_order, name, id
        LIMIT $5 OFFSET $6
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    Ok(PageResponse {
        items: rows.into_iter().map(Into::into).collect(),
        page,
        size,
        total,
        base_path: "/v1/payment-methods".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/payment-methods/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da forma de pagamento")),
    responses((status = 200, description = "Forma de pagamento", body = PaymentMethodView))
)]
pub async fn get_payment_method(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PaymentMethodView>> {
    let tenant = caller.allow("payment_methods.read")?;
    let row: PaymentMethodRow = sqlx::query_as(
        r#"
        SELECT id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
               generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        FROM public.payment_method WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row.into()))
}

#[utoipa::path(
    post,
    path = "/v1/payment-methods",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = PaymentMethodRequest,
    responses((status = 201, description = "Forma de pagamento criada", body = PaymentMethodView))
)]
pub async fn create_payment_method(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<PaymentMethodRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("payment_methods.create")?;
    caller.require_writable()?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let (name, kind, acct, fee, days, max_inst, gen_rec, allows_chg, pos, sort_order, active) =
        validate_payment_method(&mut tx, tenant, &req).await?;

    let row: PaymentMethodRow = sqlx::query_as(
        r#"
        INSERT INTO public.payment_method (
            tenant_id, id, name, kind, financial_account_id, fee_percent, days_to_settle,
            max_installments, generates_receivable, allows_change, available_in_pos, sort_order,
            active, created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$14,$15)
        RETURNING id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                  generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&kind)
    .bind(acct)
    .bind(fee)
    .bind(days)
    .bind(max_inst)
    .bind(gen_rec)
    .bind(allows_chg)
    .bind(pos)
    .bind(sort_order)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let view: PaymentMethodView = row.into();
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PAYMENT_METHOD_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(view, &format!("/v1/payment-methods/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/payment-methods/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da forma de pagamento")),
    request_body = PaymentMethodRequest,
    responses((status = 200, description = "Forma de pagamento atualizada", body = PaymentMethodView))
)]
pub async fn update_payment_method(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<PaymentMethodRequest>,
) -> AppResult<Json<PaymentMethodView>> {
    let tenant = caller.allow("payment_methods.update")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let (name, kind, acct, fee, days, max_inst, gen_rec, allows_chg, pos, sort_order, active) =
        validate_payment_method(&mut tx, tenant, &req).await?;

    let row: PaymentMethodRow = sqlx::query_as(
        r#"
        UPDATE public.payment_method
        SET name = $3, kind = $4, financial_account_id = $5, fee_percent = $6, days_to_settle = $7,
            max_installments = $8, generates_receivable = $9, allows_change = $10, available_in_pos = $11,
            sort_order = $12, active = $13, updated_at = $14, updated_by = $15
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                  generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&kind)
    .bind(acct)
    .bind(fee)
    .bind(days)
    .bind(max_inst)
    .bind(gen_rec)
    .bind(allows_chg)
    .bind(pos)
    .bind(sort_order)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let view: PaymentMethodView = row.into();
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PAYMENT_METHOD_ENTITY,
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
    path = "/v1/payment-methods/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da forma de pagamento")),
    responses((status = 204, description = "Forma de pagamento excluída"))
)]
pub async fn delete_payment_method(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("payment_methods.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: PaymentMethodRow = sqlx::query_as(
        r#"
        SELECT id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
               generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        FROM public.payment_method WHERE tenant_id = $1 AND id = $2 FOR UPDATE
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;
    let view: PaymentMethodView = row.into();

    sqlx::query("DELETE FROM public.payment_method WHERE tenant_id = $1 AND id = $2")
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
        PAYMENT_METHOD_ENTITY,
        view.id,
        REV_DEL,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/payment-methods/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Formas de pagamento na lixeira", body = [RevisionView]))
)]
pub async fn trash_payment_methods(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("payment_methods.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, PAYMENT_METHOD_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/payment-methods/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/payment-methods/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da forma de pagamento")),
    responses((status = 200, description = "Forma de pagamento restaurada", body = PaymentMethodView))
)]
pub async fn restore_payment_method(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PaymentMethodView>> {
    let tenant = caller.allow("payment_methods.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, PAYMENT_METHOD_ENTITY, id).await?;
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let kind = data.get("kind").and_then(|v| v.as_str()).unwrap_or("other").to_string();
    let acct = data.get("financialAccountId").and_then(|v| v.as_str()).and_then(|s| Uuid::parse_str(s).ok());
    let fee = data
        .get("feePercent")
        .and_then(|v| v.as_str())
        .and_then(|s| s.parse::<Decimal>().ok())
        .unwrap_or(Decimal::ZERO);
    let days = data.get("daysToSettle").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
    let max_inst = data.get("maxInstallments").and_then(|v| v.as_i64()).unwrap_or(1) as i16;
    let gen_rec = data.get("generatesReceivable").and_then(|v| v.as_bool()).unwrap_or(false);
    let allows_chg = data.get("allowsChange").and_then(|v| v.as_bool()).unwrap_or(false);
    let pos = data.get("availableInPos").and_then(|v| v.as_bool()).unwrap_or(true);
    let sort_order = data.get("sortOrder").and_then(|v| v.as_i64()).unwrap_or(0) as i32;
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    let row: PaymentMethodRow = sqlx::query_as(
        r#"
        INSERT INTO public.payment_method (
            tenant_id, id, name, kind, financial_account_id, fee_percent, days_to_settle,
            max_installments, generates_receivable, allows_change, available_in_pos, sort_order,
            active, created_at, created_by, updated_at, updated_by
        )
        VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$14,$15)
        RETURNING id, name, kind, financial_account_id, fee_percent, days_to_settle, max_installments,
                  generates_receivable, allows_change, available_in_pos, sort_order, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&kind)
    .bind(acct)
    .bind(fee)
    .bind(days)
    .bind(max_inst)
    .bind(gen_rec)
    .bind(allows_chg)
    .bind(pos)
    .bind(sort_order)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_one(&mut *tx)
    .await?;

    let view: PaymentMethodView = row.into();
    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PAYMENT_METHOD_ENTITY,
        view.id,
        REV_ADD,
        &serde_json::to_value(&view).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(view))
}

#[utoipa::path(
    get,
    path = "/v1/payment-methods/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da forma de pagamento")),
    responses((status = 200, description = "Histórico da forma de pagamento", body = [RevisionView]))
)]
pub async fn payment_method_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("payment_methods.audit")?;
    let revs = list_revisions(&state.db, tenant, PAYMENT_METHOD_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}

// ============================================================================
// PAYMENT TERMS
// ============================================================================

#[derive(Debug, Clone, FromRow, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentTermView {
    pub id: Uuid,
    pub name: String,
    pub installments: Value,
    pub active: bool,
    pub created_at: Option<DateTime<Utc>>,
    pub updated_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct PaymentTermInstallmentInput {
    pub days: Option<i64>,
    pub percent: Option<Decimal>,
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct PaymentTermRequest {
    pub name: Option<String>,
    pub installments: Option<Vec<PaymentTermInstallmentInput>>,
    pub active: Option<bool>,
}

fn validate_payment_term(req: &PaymentTermRequest) -> AppResult<(String, Value, bool)> {
    let mut errs = ValidationErrors::new();
    let name = trim_opt(req.name.as_deref());
    match &name {
        None => errs.add("name", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("name", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let list = req.installments.as_deref().unwrap_or(&[]);
    if list.is_empty() {
        errs.add("installments", "não deve estar vazio");
    } else if list.len() > 48 {
        errs.add("installments", "deve ter no máximo 48 parcelas");
    }
    for (i, item) in list.iter().enumerate() {
        match item.days {
            None => errs.add(format!("installments[{i}].days"), "não deve ser nulo"),
            Some(d) if !(0..=3650).contains(&d) => {
                errs.add(format!("installments[{i}].days"), "deve estar entre 0 e 3650");
            }
            _ => {}
        }
        match item.percent {
            None => errs.add(format!("installments[{i}].percent"), "não deve ser nulo"),
            Some(p) if !p.is_sign_positive() || p.is_zero() || p > Decimal::from(100) => {
                errs.add(
                    format!("installments[{i}].percent"),
                    "deve ser maior que 0 e menor ou igual a 100",
                );
            }
            _ => {}
        }
    }
    errs.check()?;

    let mut total = Decimal::ZERO;
    for item in list {
        total += item.percent.unwrap();
    }
    if total != Decimal::from(100) {
        return Err(AppError::invalid(
            "installments",
            format!("A soma dos percentuais deve ser 100 (hoje {}).", total.normalize()),
        ));
    }
    for i in 1..list.len() {
        if list[i].days.unwrap() <= list[i - 1].days.unwrap() {
            return Err(AppError::invalid(
                format!("installments[{i}].days"),
                "Os prazos devem ser crescentes.",
            ));
        }
    }

    let stored: Vec<Value> = list
        .iter()
        .map(|item| {
            json!({
                "days": item.days.unwrap(),
                "percent": item.percent.unwrap().normalize().to_string(),
            })
        })
        .collect();
    Ok((name.unwrap(), Value::Array(stored), req.active.unwrap_or(true)))
}

#[utoipa::path(
    get,
    path = "/v1/payment-terms",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(CategoryQuery),
    responses((status = 200, description = "Condições de pagamento", body = [PaymentTermView]))
)]
pub async fn list_payment_terms(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<CategoryQuery>,
) -> AppResult<PageResponse<PaymentTermView>> {
    let tenant = caller.allow("payment_terms.read")?;
    let page = query.page.unwrap_or(0);
    let size = query.size.unwrap_or(20).min(crate::core::pagination::MAX_PAGE_SIZE);
    if page < 0 || size <= 0 {
        return Err(AppError::bad_request("Parâmetros de paginação inválidos."));
    }
    let q = query.q.unwrap_or_default().trim().to_string();
    let pat = search_pattern(&q);

    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*) FROM public.payment_term
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4))
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .fetch_one(&state.db)
    .await?;

    let items: Vec<PaymentTermView> = sqlx::query_as(
        r#"
        SELECT id, name, installments, active, created_at, updated_at
        FROM public.payment_term
        WHERE tenant_id = $1
          AND ($2::bool IS NULL OR active = $2)
          AND ($3 = '' OR public.search_text(name) LIKE public.search_text($4))
        ORDER BY name, id
        LIMIT $5 OFFSET $6
        "#,
    )
    .bind(tenant)
    .bind(query.active)
    .bind(&q)
    .bind(&pat)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;

    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/payment-terms".to_string(),
    })
}

#[utoipa::path(
    get,
    path = "/v1/payment-terms/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da condição de pagamento")),
    responses((status = 200, description = "Condição de pagamento", body = PaymentTermView))
)]
pub async fn get_payment_term(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PaymentTermView>> {
    let tenant = caller.allow("payment_terms.read")?;
    let row: PaymentTermView = sqlx::query_as(
        "SELECT id, name, installments, active, created_at, updated_at FROM public.payment_term WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    post,
    path = "/v1/payment-terms",
    tag = "registers",
    security(("bearerAuth" = [])),
    request_body = PaymentTermRequest,
    responses((status = 201, description = "Condição de pagamento criada", body = PaymentTermView))
)]
pub async fn create_payment_term(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<PaymentTermRequest>,
) -> AppResult<Response> {
    let tenant = caller.allow("payment_terms.create")?;
    caller.require_writable()?;
    let (name, installments, active) = validate_payment_term(&req)?;
    let id = new_id();
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: PaymentTermView = sqlx::query_as(
        r#"
        INSERT INTO public.payment_term (tenant_id, id, name, installments, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        RETURNING id, name, installments, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&installments)
    .bind(active)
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
        PAYMENT_TERM_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(created_response(row, &format!("/v1/payment-terms/{id}")))
}

#[utoipa::path(
    put,
    path = "/v1/payment-terms/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da condição de pagamento")),
    request_body = PaymentTermRequest,
    responses((status = 200, description = "Condição de pagamento atualizada", body = PaymentTermView))
)]
pub async fn update_payment_term(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
    Json(req): Json<PaymentTermRequest>,
) -> AppResult<Json<PaymentTermView>> {
    let tenant = caller.allow("payment_terms.update")?;
    caller.require_writable()?;
    let (name, installments, active) = validate_payment_term(&req)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: PaymentTermView = sqlx::query_as(
        r#"
        UPDATE public.payment_term
        SET name = $3, installments = $4, active = $5, updated_at = $6, updated_by = $7
        WHERE tenant_id = $1 AND id = $2
        RETURNING id, name, installments, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&installments)
    .bind(active)
    .bind(now)
    .bind(caller.user_id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;

    let mut rev_id = None;
    record_audit(
        &mut tx,
        &mut rev_id,
        tenant,
        Some(caller.user_id),
        now,
        PAYMENT_TERM_ENTITY,
        row.id,
        REV_MOD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    delete,
    path = "/v1/payment-terms/{id}",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da condição de pagamento")),
    responses((status = 204, description = "Condição de pagamento excluída"))
)]
pub async fn delete_payment_term(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("payment_terms.delete")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let row: PaymentTermView = sqlx::query_as(
        "SELECT id, name, installments, active, created_at, updated_at FROM public.payment_term WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&mut *tx)
    .await?
    .ok_or_else(AppError::not_found)?;
    sqlx::query("DELETE FROM public.payment_term WHERE tenant_id = $1 AND id = $2")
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
        PAYMENT_TERM_ENTITY,
        row.id,
        REV_DEL,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/payment-terms/trash",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(PageQuery),
    responses((status = 200, description = "Condições na lixeira", body = [RevisionView]))
)]
pub async fn trash_payment_terms(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<PageQuery>,
) -> AppResult<PageResponse<RevisionView>> {
    let tenant = caller.allow("payment_terms.trash")?;
    let (page, size) = query.paging()?;
    let (items, total) = list_trash(&state.db, tenant, PAYMENT_TERM_ENTITY, page, size).await?;
    Ok(PageResponse {
        items,
        page,
        size,
        total,
        base_path: "/v1/payment-terms/trash".to_string(),
    })
}

#[utoipa::path(
    post,
    path = "/v1/payment-terms/{id}/restore",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da condição de pagamento")),
    responses((status = 200, description = "Condição restaurada", body = PaymentTermView))
)]
pub async fn restore_payment_term(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PaymentTermView>> {
    let tenant = caller.allow("payment_terms.trash")?;
    caller.require_writable()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let data = load_deleted_snapshot(&mut tx, tenant, PAYMENT_TERM_ENTITY, id).await?;
    let name = data.get("name").and_then(|v| v.as_str()).unwrap_or_default().to_string();
    let installments = data.get("installments").cloned().unwrap_or_else(|| json!([]));
    let active = data.get("active").and_then(|v| v.as_bool()).unwrap_or(true);

    let row: PaymentTermView = sqlx::query_as(
        r#"
        INSERT INTO public.payment_term (tenant_id, id, name, installments, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
        RETURNING id, name, installments, active, created_at, updated_at
        "#,
    )
    .bind(tenant)
    .bind(id)
    .bind(&name)
    .bind(&installments)
    .bind(active)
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
        PAYMENT_TERM_ENTITY,
        row.id,
        REV_ADD,
        &serde_json::to_value(&row).unwrap(),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/payment-terms/{id}/revisions",
    tag = "registers",
    security(("bearerAuth" = [])),
    params(("id" = Uuid, Path, description = "ID da condição de pagamento")),
    responses((status = 200, description = "Histórico da condição de pagamento", body = [RevisionView]))
)]
pub async fn payment_term_revisions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(id): Path<Uuid>,
) -> AppResult<Json<Vec<RevisionView>>> {
    let tenant = caller.allow("payment_terms.audit")?;
    let revs = list_revisions(&state.db, tenant, PAYMENT_TERM_ENTITY, id).await?;
    if revs.is_empty() {
        return Err(AppError::not_found());
    }
    Ok(Json(revs))
}
