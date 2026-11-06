//! Product categories in a tree with an image (03 §5), and how sales are paid: payment
//! methods and payment terms (03 §8).

use crate::core::db::DbConn;
use crate::core::db::sql::*;
use crate::entities::company::{financial_account, product_category};
use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, put};
use rust_decimal::Decimal;
use sea_orm::sea_query::{CommonTableExpression, IntoColumnRef, UnionType, WithClause};
use serde_json::{Map, Value, json};
use uuid::Uuid;

use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::http;
use crate::core::images::Upload;
use crate::core::json::parse_decimal;
use crate::core::model::{Default, Kind, Mode, Record, Transform, Val, field};
use crate::core::problem::{ApiResult, Errors, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{self, Rule, max};
use crate::state::AppState;

// 03 §5: at most 3 levels
const MAX_DEPTH: usize = 3;

pub static CATEGORY: Spec = Spec {
    entity: "ProductCategory",
    table: "product_category",
    permission: "categories",
    trash_permission: None,
    guard: None,
    fields: &[
        field("parentId", "parent_id", Kind::Uuid),
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        // From the name when not given: 'Peças e Acessórios' -> 'pecas-e-acessorios'
        field("slug", "slug", Kind::Text)
            .rules(&[
                max(255),
                Rule::Pattern(
                    "[a-z0-9]+(-[a-z0-9]+)*",
                    Some("Use letras minúsculas, números e hífens."),
                ),
            ])
            .transform(Transform::BlankNull),
        field("description", "description", Kind::Text).rules(&[max(5000)]),
        // Set by PUT/DELETE /{id}/image
        field("imagePath", "image_path", Kind::Text).mode(Mode::Hidden),
        field("sortOrder", "sort_order", Kind::Int).value(Default::Int(0)),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["name", "slug"],
    extra: &[],
    hooks: &CategoryHooks,
};

/// The letters without their accents, the rest as it is
fn fold(c: char) -> char {
    match c {
        'á' | 'à' | 'â' | 'ã' | 'ä' | 'å' => 'a',
        'é' | 'è' | 'ê' | 'ë' => 'e',
        'í' | 'ì' | 'î' | 'ï' => 'i',
        'ó' | 'ò' | 'ô' | 'õ' | 'ö' => 'o',
        'ú' | 'ù' | 'û' | 'ü' => 'u',
        'ç' => 'c',
        'ñ' => 'n',
        'ý' | 'ÿ' => 'y',
        other => other,
    }
}

pub fn slug_of(text: &str) -> String {
    let plain: String = text.to_lowercase().chars().map(fold).collect();
    plain
        .split(|c: char| !c.is_ascii_lowercase() && !c.is_ascii_digit())
        .filter(|part| !part.is_empty())
        .collect::<Vec<_>>()
        .join("-")
}

async fn parent_of(conn: &DbConn, id: Uuid) -> ApiResult<Option<Uuid>> {
    Ok(product_category::Entity::find_by_id(id)
        .select_only()
        .column(product_category::Column::ParentId)
        .into_tuple::<Option<Uuid>>()
        .one(conn)
        .await?
        .flatten())
}

// Levels of the subtree of a category (1 = no children)
async fn height(conn: &DbConn, id: Uuid) -> ApiResult<usize> {
    // The categories of a company are few: the tree is walked in memory, up to 50 levels
    let parents: Vec<(Uuid, Option<Uuid>)> = product_category::Entity::find()
        .select_only()
        .column(product_category::Column::Id)
        .column(product_category::Column::ParentId)
        .into_tuple()
        .all(conn)
        .await?;
    let mut children = std::collections::HashMap::<Uuid, Vec<Uuid>>::new();
    for (child, parent) in parents {
        if let Some(parent) = parent {
            children.entry(parent).or_default().push(child);
        }
    }
    let (mut levels, mut level) = (vec![id], 1);
    while level < 50 {
        let below: Vec<Uuid> = levels
            .iter()
            .filter_map(|id| children.get(id))
            .flatten()
            .copied()
            .collect();
        if below.is_empty() {
            break;
        }
        levels = below;
        level += 1;
    }
    Ok(level)
}

/// The ids of the category and of every category below it (a recursive CTE)
pub fn subcategories(category: Uuid) -> SelectStatement {
    let (tree, id) = (Alias::new("tree"), Alias::new("id"));
    let mut start = Query::select()
        .column(product_category::Column::Id)
        .from(product_category::Entity)
        .and_where(product_category::Column::Id.eq(category))
        .to_owned();
    let below = Query::select()
        .column((product_category::Entity, product_category::Column::Id))
        .from(product_category::Entity)
        .inner_join(
            tree.clone(),
            Expr::col((product_category::Entity, product_category::Column::ParentId))
                .equals((tree.clone(), id.clone())),
        )
        .to_owned();
    let cte = CommonTableExpression::new()
        .query(start.union(UnionType::Distinct, below).to_owned())
        .column(id.clone())
        .table_name(tree.clone())
        .to_owned();
    Query::select()
        .column(id)
        .from(tree)
        .with_cte(WithClause::new().recursive(true).cte(cte).to_owned())
        .to_owned()
}

/// column in (the category and every one below it)
pub fn in_subcategories(column: impl IntoColumnRef, category: Uuid) -> Expr {
    Expr::col(column).in_subquery(subcategories(category))
}

struct CategoryHooks;

#[async_trait]
impl Hooks for CategoryHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        existing: Option<&Record>,
    ) -> ApiResult<()> {
        if record.text("slug").is_none() {
            let slug = slug_of(record.text("name").unwrap_or(""));
            record.set("slug", Val::Text(slug));
        }
        let Some(parent) = record.uuid("parentId") else {
            return Ok(());
        };
        if !resource::exists(tx.db(), &CATEGORY, parent).await? {
            return Err(Problem::field("parentId", "Categoria pai não encontrada.").into());
        }
        // The levels below the category count too when it moves
        let id = record.id;
        let below = match (id, existing) {
            (Some(id), Some(_)) => height(tx.db(), id).await? - 1,
            _ => 0,
        };
        let max_depth = MAX_DEPTH.saturating_sub(below);
        let mut depth = 1;
        let mut each = Some(parent);
        while let Some(current) = each {
            if Some(current) == id {
                return Err(Problem::field(
                    "parentId",
                    "A categoria não pode ficar abaixo dela mesma.",
                )
                .into());
            }
            depth += 1;
            if depth > max_depth {
                return Err(
                    Problem::field("parentId", format!("Máximo de {max_depth} níveis.")).into(),
                );
            }
            each = parent_of(tx.db(), current).await?;
        }
        Ok(())
    }

    async fn present(
        &self,
        state: &AppState,
        _: &Caller,
        record: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        let path = record.text("imagePath");
        view.insert("imageUrl".into(), json!(state.images.url(path)));
        view.insert(
            "imageThumbUrl".into(),
            json!(state.images.thumbnail_url(path)),
        );
        Ok(())
    }
}

// Every category, as a tree ordered by sortOrder and name
async fn tree(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, &CATEGORY.action("read")).await?;
    let conn = state.db.read(caller.company()?).await?;
    let records = resource::records(&conn, &CATEGORY, |q| {
        q.order_by(Alias::new("sort_order"), Order::Asc)
            .order_by(Alias::new("name"), Order::Asc)
            .order_by(Alias::new("id"), Order::Asc);
    })
    .await?;
    drop(conn);
    let mut nodes: Vec<(Uuid, Option<Uuid>, Value)> = vec![];
    for record in &records {
        nodes.push((
            record.id(),
            record.uuid("parentId"),
            resource::present(&state, &caller, record).await?,
        ));
    }
    Ok(http::ok(Value::Array(build_tree(&nodes, None))))
}

/// The nodes {data, children} under parent, in their order; an unknown parent makes a root
pub fn build_tree(nodes: &[(Uuid, Option<Uuid>, Value)], parent: Option<Uuid>) -> Vec<Value> {
    let known = |id: Option<Uuid>| id.is_some_and(|id| nodes.iter().any(|n| n.0 == id));
    nodes
        .iter()
        .filter(|(_, p, _)| match parent {
            None => !known(*p),
            Some(_) => *p == parent,
        })
        .map(|(id, _, data)| json!({"data": data, "children": build_tree(nodes, Some(*id))}))
        .collect()
}

async fn put_image(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    Upload(bytes, _): Upload,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &CATEGORY.action("update")).await?;
    resource::replace_image(
        &state,
        &caller,
        &CATEGORY,
        "imagePath",
        "categories",
        id,
        Some(bytes),
    )
    .await?;
    Ok(http::ok(
        resource::answer(&state, &caller, &CATEGORY, id).await?,
    ))
}

async fn delete_image(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &CATEGORY.action("update")).await?;
    resource::replace_image(
        &state,
        &caller,
        &CATEGORY,
        "imagePath",
        "categories",
        id,
        None,
    )
    .await?;
    Ok(http::no_content())
}

pub static PAYMENT_METHOD: Spec = Spec {
    entity: "PaymentMethod",
    table: "payment_method",
    permission: "payment_methods",
    trash_permission: None,
    guard: None,
    fields: &[
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("kind", "kind", Kind::Text).rules(&[
            Rule::NotNull,
            Rule::Pattern("cash|pix|debit_card|credit_card|bank_slip|bank_transfer|store_credit|voucher|other", None),
        ]),
        // Account where the money goes
        field("financialAccountId", "financial_account_id", Kind::Uuid),
        // Fee of the card operator
        field("feePercent", "fee_percent", Kind::Decimal(4))
            .rules(&[Rule::DecimalMin("0", true), Rule::DecimalMax("100", true), Rule::Digits(3, 4)])
            .value(Default::Decimal("0")),
        // D+N
        field("daysToSettle", "days_to_settle", Kind::Int).rules(&[Rule::Min(0), Rule::Max(365)]).value(Default::Int(0)),
        field("maxInstallments", "max_installments", Kind::SmallInt).rules(&[Rule::Min(1), Rule::Max(48)]).value(Default::Int(1)),
        // Store credit and bank slip: the sale leaves an open receivable
        field("generatesReceivable", "generates_receivable", Kind::Bool).value(Default::Bool(false)),
        // Cash: the payment may be larger, with change
        field("allowsChange", "allows_change", Kind::Bool).value(Default::Bool(false)),
        field("availableInPos", "available_in_pos", Kind::Bool).value(Default::Bool(true)),
        field("sortOrder", "sort_order", Kind::Int).value(Default::Int(0)),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["name"],
    extra: &[],
    hooks: &PaymentMethodHooks,
};

struct PaymentMethodHooks;

#[async_trait]
impl Hooks for PaymentMethodHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        _: Option<&Record>,
    ) -> ApiResult<()> {
        if let Some(account) = record.uuid("financialAccountId") {
            let found = exists(financial_account::Entity::find_by_id(account), tx.db()).await?;
            if !found {
                return Err(Problem::field(
                    "financialAccountId",
                    "Conta financeira não encontrada.",
                )
                .into());
            }
        }
        Ok(())
    }
}

pub static PAYMENT_TERM: Spec = Spec {
    entity: "PaymentTerm",
    table: "payment_term",
    permission: "payment_terms",
    trash_permission: None,
    guard: None,
    fields: &[
        // '30/60/90'
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        // [{days, percent}]: due days after the date, whose percents add to 100
        field("installments", "installments", Kind::Json)
            .rules(&[Rule::NotEmpty, max(48)])
            .or(Default::EmptyList),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    children: &[],
    search: &["name"],
    extra: &[],
    hooks: &PaymentTermHooks,
};

struct PaymentTermHooks;

/// The installments as numbers: (days, percent) of each, None for what is missing or of
/// another type
fn installments(record: &Record) -> Vec<(Option<i64>, Option<Decimal>)> {
    match record.get("installments") {
        Val::Json(Value::Array(list)) => list
            .iter()
            .map(|item| {
                let days = item.get("days").and_then(|d| {
                    d.as_i64()
                        .or_else(|| d.as_str().and_then(|s| s.trim().parse().ok()))
                });
                (days, item.get("percent").and_then(parse_decimal))
            })
            .collect(),
        _ => vec![],
    }
}

#[async_trait]
impl Hooks for PaymentTermHooks {
    // The rules of each installment, as Bean Validation checks the items of the list
    fn check(&self, record: &Record, errors: &mut Errors) {
        for (i, (days, percent)) in installments(record).into_iter().enumerate() {
            let days = days.map(Val::Int).unwrap_or(Val::Null);
            validation::check(
                errors,
                &format!("installments[{i}].days"),
                &days,
                &[Rule::NotNull, Rule::Min(0), Rule::Max(3650)],
            );
            let percent = percent.map(Val::Decimal).unwrap_or(Val::Null);
            let rules = [
                Rule::NotNull,
                Rule::DecimalMin("0", false),
                Rule::DecimalMax("100", true),
                Rule::Digits(3, 4),
            ];
            validation::check(
                errors,
                &format!("installments[{i}].percent"),
                &percent,
                &rules,
            );
        }
    }

    // Percents add to exactly 100 and days go up (04 §8)
    async fn validate(
        &self,
        _: &mut Tx,
        _: &Caller,
        record: &mut Record,
        _: Option<&Record>,
    ) -> ApiResult<()> {
        let list = installments(record);
        let total: Decimal = list.iter().filter_map(|(_, p)| *p).sum();
        if total != Decimal::from(100) {
            return Err(Problem::field(
                "installments",
                format!("A soma dos percentuais deve ser 100 (hoje {total})."),
            )
            .into());
        }
        for i in 1..list.len() {
            if list[i].0 <= list[i - 1].0 {
                return Err(Problem::field(
                    format!("installments[{i}].days"),
                    "Os prazos devem ser crescentes.",
                )
                .into());
            }
        }
        let stored: Vec<Value> = list
            .iter()
            .map(|(days, percent)| json!({"days": days, "percent": percent.map(|p| p.to_string())}))
            .collect();
        record.set("installments", Val::Json(Value::Array(stored)));
        Ok(())
    }
}

pub fn routes() -> Router<AppState> {
    let categories = Router::new()
        .route("/tree", get(tree))
        .route("/{id}/image", put(put_image).delete(delete_image))
        .merge(resource::routes(&CATEGORY));
    Router::new()
        .nest("/v1/product-categories", categories)
        .nest("/v1/payment-methods", resource::routes(&PAYMENT_METHOD))
        .nest("/v1/payment-terms", resource::routes(&PAYMENT_TERM))
}
