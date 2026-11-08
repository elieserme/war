//! Product categories in a tree of at most 3 levels (03 §5), with a slug and an image (set by
//! PUT/DELETE /{id}/image, kept hidden; the answers carry its URLs).

use std::collections::HashSet;

use entity::{financial_account, product_category};
use sea_orm::ActiveValue::Set;
use sea_orm::{ColumnTrait, ConnectionTrait, DatabaseConnection, DbBackend, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder, Statement};
use serde::{Deserialize, Serialize};
use uuid::Uuid;
use validator::{Validate, ValidationError};

use crate::crud::{self, Actor, Resource, Tx};
use crate::error::{Error, Result};
use crate::filters::{Column, Kind, col};
use crate::rules::{self, blank_null, not_blank};
use crate::tenant;

/// 03 §5: at most 3 levels
const MAX_DEPTH: i32 = 3;

pub struct Categories;

fn slug_shape(value: &str) -> std::result::Result<(), ValidationError> {
    let ok = !value.is_empty()
        && value.split('-').all(|part| !part.is_empty() && part.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit()));
    if ok { Ok(()) } else { Err(rules::error("pattern", "Use letras minúsculas, números e hífens.")) }
}

#[derive(Debug, Deserialize, Validate, utoipa::ToSchema)]
#[schema(as = ProductCategoryBody)]
#[serde(rename_all = "camelCase")]
pub struct CategoryBody {
    pub parent_id: Option<Uuid>,
    #[validate(required(message = "não deve estar em branco"), custom(function = "not_blank"), length(max = 255, message = "tamanho deve ser entre 0 e 255"))]
    pub name: Option<String>,
    /// From the name when not given: 'Peças e Acessórios' → 'pecas-e-acessorios'
    #[validate(length(max = 255, message = "tamanho deve ser entre 0 e 255"), custom(function = "slug_shape"))]
    pub slug: Option<String>,
    #[validate(length(max = 5000, message = "tamanho deve ser entre 0 e 5000"))]
    pub description: Option<String>,
    pub sort_order: Option<i32>,
    pub active: Option<bool>,
}

#[derive(Debug, Serialize, Clone, utoipa::ToSchema)]
#[schema(as = ProductCategory)]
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
    #[serde(skip)]
    pub image_path: Option<String>,
}

/// The letters without accents, the rest as it is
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
    plain.split(|c: char| !c.is_ascii_lowercase() && !c.is_ascii_digit()).filter(|p| !p.is_empty()).collect::<Vec<_>>().join("-")
}

async fn parent_of(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<Option<Uuid>> {
    Ok(product_category::Entity::find_by_id((tenant.to_string(), id)).one(db).await?.and_then(|c| c.parent_id))
}

/// The levels of the subtree of a category (1 = no children)
async fn height(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<i32> {
    let row = db
        .query_one_raw(Statement::from_sql_and_values(DbBackend::Postgres,
            "with recursive below (id, level) as ( \
                select id, 1 from product_category where tenant_id = $1 and id = $2 \
                union all \
                select c.id, b.level + 1 from product_category c join below b on c.tenant_id = $1 and c.parent_id = b.id where b.level < 50 \
             ) select max(level) from below",
            [tenant.into(), id.into()]))
        .await?;
    Ok(row.and_then(|r| r.try_get_by_index::<Option<i32>>(0).ok().flatten()).filter(|h| *h >= 1).unwrap_or(1))
}

impl Resource for Categories {
    type Entity = product_category::Entity;
    type Model = product_category::Model;
    type Active = product_category::ActiveModel;
    type Body = CategoryBody;
    type View = CategoryView;

    const ENTITY: &'static str = "ProductCategory";
    const PERMISSION: &'static str = "categories";
    const COLUMNS: &'static [Column] = &[
        col("parentId", "parent_id", Kind::Uuid, true),
        col("name", "name", Kind::Text, false),
        col("slug", "slug", Kind::Text, false),
        col("description", "description", Kind::Text, true),
        col("sortOrder", "sort_order", Kind::Int, false),
        col("active", "active", Kind::Bool, false),
    ];
    const SEARCH: &'static [&'static str] = &["name", "slug"];

    fn show(v: &mut CategoryView, actor: &Actor) {
        v.image_url = actor.images.url(v.image_path.as_deref());
        v.image_thumb_url = actor.images.thumbnail_url(v.image_path.as_deref());
    }

    fn view(m: &product_category::Model) -> CategoryView {
        CategoryView {
            id: m.id, parent_id: m.parent_id, name: m.name.clone(), slug: m.slug.clone(), description: m.description.clone(),
            sort_order: m.sort_order, active: m.active, image_url: None, image_thumb_url: None,
            image_path: m.image_path.clone(),
        }
    }

    fn normalize(body: &mut CategoryBody) {
        blank_null(&mut body.slug);
    }

    fn fill(body: &CategoryBody, active: &mut product_category::ActiveModel, existing: Option<&product_category::Model>) {
        active.parent_id = Set(body.parent_id);
        active.name = Set(body.name.clone().unwrap_or_default());
        active.slug = Set(body.slug.clone().unwrap_or_else(|| slug_of(body.name.as_deref().unwrap_or_default())));
        active.description = Set(body.description.clone());
        // Set by the image routes
        active.image_path = Set(existing.and_then(|e| e.image_path.clone()));
        active.sort_order = Set(body.sort_order.unwrap_or(0));
        active.active = Set(body.active.unwrap_or(true));
    }

    async fn validate(tx: &mut Tx<'_>, body: &mut CategoryBody, existing: Option<&product_category::Model>) -> Result<()> {
        if body.slug.is_none() {
            body.slug = Some(slug_of(body.name.as_deref().unwrap_or_default()));
        }
        let Some(parent) = body.parent_id else { return Ok(()) };
        let tenant = tx.tenant().to_string();
        if !crud::exists::<Categories>(&tx.txn, &tenant, parent).await? {
            return Err(Error::invalid("parentId", "Categoria pai não encontrada."));
        }
        // The levels below the category count too when it moves
        let me = existing.map(|e| e.id);
        let below = match me {
            Some(id) => height(&tx.txn, &tenant, id).await? - 1,
            None => 0,
        };
        let limit = (MAX_DEPTH - below).max(0);
        let mut depth = 1;
        let mut each = Some(parent);
        while let Some(id) = each {
            if me == Some(id) {
                return Err(Error::invalid("parentId", "A categoria não pode ficar abaixo dela mesma."));
            }
            depth += 1;
            if depth > limit {
                return Err(Error::invalid("parentId", format!("Máximo de {limit} níveis.")));
            }
            each = parent_of(&tx.txn, &tenant, id).await?;
        }
        Ok(())
    }
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
pub struct TreeNode<T> {
    pub data: T,
    pub children: Vec<TreeNode<T>>,
}

/// The nodes as {data, children}, in their order; an unknown parent makes a root
pub fn tree<T: Clone>(nodes: &[(Uuid, Option<Uuid>, T)]) -> Vec<TreeNode<T>> {
    let known: HashSet<Uuid> = nodes.iter().map(|(id, _, _)| *id).collect();
    fn under<T: Clone>(nodes: &[(Uuid, Option<Uuid>, T)], parent: Uuid) -> Vec<TreeNode<T>> {
        nodes
            .iter()
            .filter(|(_, p, _)| *p == Some(parent))
            .map(|(id, _, data)| TreeNode { data: data.clone(), children: under(nodes, *id) })
            .collect()
    }
    nodes
        .iter()
        .filter(|(_, p, _)| p.is_none_or(|p| !known.contains(&p)))
        .map(|(id, _, data)| TreeNode { data: data.clone(), children: under(nodes, *id) })
        .collect()
}

/// Every category, as a tree ordered by sortOrder and name
pub async fn category_tree(db: &DatabaseConnection, actor: &Actor) -> Result<Vec<TreeNode<CategoryView>>> {
    actor.require(&Categories::action("read"))?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let models = product_category::Entity::find()
        .filter(product_category::Column::TenantId.eq(&actor.tenant))
        .order_by_asc(product_category::Column::SortOrder)
        .order_by_asc(product_category::Column::Name)
        .order_by_asc(product_category::Column::Id)
        .all(&txn)
        .await?;
    let nodes: Vec<_> = models
        .iter()
        .map(|m| {
            let mut view = Categories::view(m);
            Categories::show(&mut view, actor);
            (m.id, m.parent_id, view)
        })
        .collect();
    Ok(tree(&nodes))
}

/// The account of the money exists in the company
pub(crate) async fn check_account(tx: &Tx<'_>, account: Option<Uuid>) -> Result<()> {
    let Some(account) = account else { return Ok(()) };
    let found = financial_account::Entity::find()
        .filter(financial_account::Column::TenantId.eq(tx.tenant()))
        .filter(financial_account::Column::Id.eq(account))
        .count(&tx.txn)
        .await?;
    if found == 0 {
        return Err(Error::invalid("financialAccountId", "Conta financeira não encontrada."));
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    #[test]
    fn slugs() {
        assert_eq!(super::slug_of("Peças e Acessórios"), "pecas-e-acessorios");
        assert_eq!(super::slug_of("  10% Off!! "), "10-off");
    }
}
