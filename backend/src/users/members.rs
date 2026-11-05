//! The memberships of the company: a user in this company (company_users in the docs, 03 §2),
//! its roles, the stores it may operate (none means all) and whether it is active. Writes
//! keep the global user_company index in step; the last active owner can never be removed,
//! suspended or lose the owner role (04 §2.2).

use sea_orm::sea_query::{Expr, JoinType, OnConflict};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
    QuerySelect, RelationTrait,
};

use crate::core::db::DbConn;
use crate::entities::company::{membership, membership_role, membership_store, role, store};
use crate::entities::global::{refresh_token, user_company};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::access::OWNER_ROLE;
use crate::core::audit::{RevType, Tx};
use crate::core::ids;
use crate::core::json::{decimal, instant};
use crate::core::model::parse_uuid;
use crate::core::problem::{ApiResult, Problem};

pub const ENTITY: &str = "Membership";

#[derive(Clone, Debug)]
pub struct RoleRef {
    pub id: Uuid,
    pub code: String,
    pub name: String,
}

#[derive(Clone, Debug)]
pub struct Membership {
    pub id: Uuid,
    pub user_id: Uuid,
    pub status: String,
    pub is_owner: bool,
    pub job_title: Option<String>,
    pub commission_percent: Decimal,
    pub default_store_id: Option<Uuid>,
    pub joined_at: DateTime<Utc>,
    /// Sorted by code
    pub roles: Vec<RoleRef>,
    /// Sorted
    pub store_ids: Vec<Uuid>,
}

impl Membership {
    pub fn has_role(&self, code: &str) -> bool {
        self.roles.iter().any(|r| r.code == code)
    }

    pub fn active_owner(&self) -> bool {
        self.has_role(OWNER_ROLE) && self.status == "active"
    }

    pub fn role_codes(&self) -> Vec<String> {
        self.roles.iter().map(|r| r.code.clone()).collect()
    }

    /// As the history keeps it
    pub fn snapshot(&self) -> Value {
        json!({
            "id": self.id,
            "userId": self.user_id,
            "status": self.status,
            "isOwner": self.is_owner,
            "jobTitle": self.job_title,
            "commissionPercent": decimal(&self.commission_percent, 4),
            "defaultStoreId": self.default_store_id,
            "joinedAt": instant(&self.joined_at),
            "roles": self.roles.iter().map(|r| json!({"id": r.id, "code": r.code, "name": r.name})).collect::<Vec<_>>(),
            "stores": self.store_ids.iter().map(|id| json!({"id": id})).collect::<Vec<_>>(),
        })
    }
}

fn read(row: membership::Model) -> Membership {
    Membership {
        id: row.id,
        user_id: row.user_id,
        status: row.status,
        is_owner: row.is_owner,
        job_title: row.job_title,
        commission_percent: row.commission_percent,
        default_store_id: row.default_store_id,
        joined_at: row.joined_at,
        roles: vec![],
        store_ids: vec![],
    }
}

async fn fill(conn: &DbConn, memberships: &mut [Membership]) -> ApiResult<()> {
    let ids: Vec<Uuid> = memberships.iter().map(|m| m.id).collect();
    let roles: Vec<(Uuid, Uuid, String, String)> = membership_role::Entity::find()
        .select_only()
        .column(membership_role::Column::MembershipId)
        .column(role::Column::Id)
        .column(role::Column::Code)
        .column(role::Column::Name)
        .join(JoinType::InnerJoin, membership_role::Relation::Role.def())
        .filter(membership_role::Column::MembershipId.is_in(ids.clone()))
        .order_by_asc(role::Column::Code)
        .into_tuple()
        .all(conn)
        .await?;
    for (owner, id, code, name) in roles {
        if let Some(m) = memberships.iter_mut().find(|m| m.id == owner) {
            m.roles.push(RoleRef { id, code, name });
        }
    }
    let stores: Vec<(Uuid, Uuid)> = membership_store::Entity::find()
        .select_only()
        .columns([
            membership_store::Column::MembershipId,
            membership_store::Column::StoreId,
        ])
        .filter(membership_store::Column::MembershipId.is_in(ids))
        .order_by_asc(membership_store::Column::StoreId)
        .into_tuple()
        .all(conn)
        .await?;
    for (owner, store) in stores {
        if let Some(m) = memberships.iter_mut().find(|m| m.id == owner) {
            m.store_ids.push(store);
        }
    }
    Ok(())
}

pub async fn find(conn: &DbConn, id: Uuid, lock: bool) -> ApiResult<Option<Membership>> {
    let mut query = membership::Entity::find_by_id(id);
    if lock {
        query = query.lock_exclusive();
    }
    let Some(row) = query.one(conn).await? else {
        return Ok(None);
    };
    let mut list = vec![read(row)];
    fill(conn, &mut list).await?;
    Ok(list.pop())
}

/// A page of the memberships, by the date they joined
pub async fn page(conn: &DbConn, page: i64, size: i64) -> ApiResult<(Vec<Membership>, i64)> {
    let rows = membership::Entity::find()
        .order_by_asc(membership::Column::JoinedAt)
        .order_by_asc(membership::Column::Id)
        .offset((page * size) as u64)
        .limit(size as u64)
        .all(conn)
        .await?;
    let mut list: Vec<Membership> = rows.into_iter().map(read).collect();
    fill(conn, &mut list).await?;
    let total = membership::Entity::find().count(conn).await? as i64;
    Ok((list, total))
}

/// The roles of the ids, each of this company, or 422 invalid_reference
pub async fn roles(conn: &DbConn, ids: &[Uuid], field: &str) -> ApiResult<Vec<RoleRef>> {
    let mut wanted = ids.to_vec();
    wanted.sort();
    wanted.dedup();
    let found = existing_roles(conn, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Problem::invalid_reference(field).into());
    }
    Ok(found)
}

/// The roles of the ids that still exist (an invitation may point at a deleted one)
pub async fn existing_roles(conn: &DbConn, ids: &[Uuid]) -> ApiResult<Vec<RoleRef>> {
    let rows: Vec<(Uuid, String, String)> = role::Entity::find()
        .select_only()
        .columns([role::Column::Id, role::Column::Code, role::Column::Name])
        .filter(role::Column::Id.is_in(ids.to_vec()))
        .order_by_asc(role::Column::Code)
        .into_tuple()
        .all(conn)
        .await?;
    Ok(rows
        .into_iter()
        .map(|(id, code, name)| RoleRef { id, code, name })
        .collect())
}

pub async fn stores(conn: &DbConn, ids: &[Uuid], field: &str) -> ApiResult<Vec<Uuid>> {
    let mut wanted = ids.to_vec();
    wanted.sort();
    wanted.dedup();
    let found = existing_stores(conn, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Problem::invalid_reference(field).into());
    }
    Ok(found)
}

pub async fn existing_stores(conn: &DbConn, ids: &[Uuid]) -> ApiResult<Vec<Uuid>> {
    Ok(store::Entity::find()
        .select_only()
        .column(store::Column::Id)
        .filter(store::Column::Id.is_in(ids.to_vec()))
        .order_by_asc(store::Column::Id)
        .into_tuple()
        .all(conn)
        .await?)
}

async fn insert_links(tx: &mut Tx, id: Uuid, roles: &[Uuid], stores: &[Uuid]) -> ApiResult<()> {
    if !roles.is_empty() {
        membership_role::Entity::insert_many(roles.iter().map(|role| {
            membership_role::ActiveModel {
                membership_id: Set(id),
                role_id: Set(*role),
            }
        }))
        .exec_without_returning(tx.db())
        .await?;
    }
    if !stores.is_empty() {
        membership_store::Entity::insert_many(stores.iter().map(|store| {
            membership_store::ActiveModel {
                membership_id: Set(id),
                store_id: Set(*store),
            }
        }))
        .exec_without_returning(tx.db())
        .await?;
    }
    Ok(())
}

/// Adds the membership (in the company of tx), its index and its history
pub async fn insert(tx: &mut Tx, membership: &Membership) -> ApiResult<()> {
    membership::Entity::insert(membership::ActiveModel {
        id: Set(membership.id),
        created_at: Set(Some(tx.now)),
        created_by: Set(Some(tx.actor)),
        updated_at: Set(Some(tx.now)),
        updated_by: Set(Some(tx.actor)),
        user_id: Set(membership.user_id),
        status: Set(membership.status.clone()),
        is_owner: Set(membership.is_owner),
        job_title: Set(membership.job_title.clone()),
        commission_percent: Set(membership.commission_percent),
        default_store_id: Set(membership.default_store_id),
        joined_at: Set(membership.joined_at),
    })
    .exec_without_returning(tx.db())
    .await?;
    let roles: Vec<Uuid> = membership.roles.iter().map(|r| r.id).collect();
    insert_links(tx, membership.id, &roles, &membership.store_ids).await?;
    index(tx, membership).await?;
    tx.audit(
        ENTITY,
        membership.id,
        RevType::Create,
        membership.snapshot(),
    )
    .await
}

/// A new active membership of the user, with the roles and stores
pub async fn create(
    tx: &mut Tx,
    user_id: Uuid,
    mut roles: Vec<RoleRef>,
    mut store_ids: Vec<Uuid>,
    is_owner: bool,
) -> ApiResult<Membership> {
    roles.sort_by(|a, b| a.code.cmp(&b.code));
    store_ids.sort();
    let membership = Membership {
        id: ids::new_id(),
        user_id,
        status: "active".into(),
        is_owner,
        job_title: None,
        commission_percent: Decimal::new(0, 4),
        default_store_id: None,
        joined_at: tx.now,
        roles,
        store_ids,
    };
    insert(tx, &membership).await?;
    Ok(membership)
}

/// The global index of the membership: its status and the codes of its roles
pub async fn index(tx: &mut Tx, membership: &Membership) -> ApiResult<()> {
    user_company::Entity::insert(user_company::ActiveModel {
        membership_id: Set(membership.id),
        user_id: Set(membership.user_id),
        company_id: Set(tx.tenant.clone()),
        status: Set(membership.status.clone()),
        roles: Set(membership.role_codes()),
    })
    .on_conflict(
        OnConflict::column(user_company::Column::MembershipId)
            .update_columns([user_company::Column::Status, user_company::Column::Roles])
            .to_owned(),
    )
    .exec_without_returning(tx.db())
    .await?;
    Ok(())
}

/// Stores the changed membership (its roles and stores replaced), its index and history
pub async fn update(tx: &mut Tx, before: &Membership, after: &Membership) -> ApiResult<()> {
    membership::Entity::update_many()
        .col_expr(membership::Column::Status, Expr::val(after.status.clone()))
        .col_expr(
            membership::Column::JobTitle,
            Expr::val(after.job_title.clone()),
        )
        .col_expr(
            membership::Column::CommissionPercent,
            Expr::val(after.commission_percent),
        )
        .col_expr(
            membership::Column::DefaultStoreId,
            Expr::val(after.default_store_id),
        )
        .col_expr(membership::Column::UpdatedAt, Expr::val(tx.now))
        .col_expr(membership::Column::UpdatedBy, Expr::val(tx.actor))
        .filter(membership::Column::Id.eq(after.id))
        .exec(tx.db())
        .await?;
    membership_role::Entity::delete_many()
        .filter(membership_role::Column::MembershipId.eq(after.id))
        .exec(tx.db())
        .await?;
    membership_store::Entity::delete_many()
        .filter(membership_store::Column::MembershipId.eq(after.id))
        .exec(tx.db())
        .await?;
    let roles: Vec<Uuid> = after.roles.iter().map(|r| r.id).collect();
    insert_links(tx, after.id, &roles, &after.store_ids).await?;
    index(tx, after).await?;
    let snapshot = after.snapshot();
    if snapshot != before.snapshot() {
        tx.audit(ENTITY, after.id, RevType::Update, snapshot)
            .await?;
    }
    Ok(())
}

/// 409 last_owner unless another active owner remains; checked before any change
pub async fn require_other_owner(tx: &mut Tx) -> ApiResult<()> {
    // A membership has the owner role once, so the rows are the owners
    let owners = membership_role::Entity::find()
        .join(
            JoinType::InnerJoin,
            membership_role::Relation::Membership.def(),
        )
        .join(JoinType::InnerJoin, membership_role::Relation::Role.def())
        .filter(membership::Column::Status.eq("active"))
        .filter(role::Column::Code.eq(OWNER_ROLE))
        .count(tx.db())
        .await?;
    if owners <= 1 {
        return Err(Problem::conflict(
            "last_owner",
            "A empresa precisa de ao menos um proprietário ativo.",
        )
        .into());
    }
    Ok(())
}

/// Ends the sessions of the user in the company of tx
pub async fn revoke_user_in_company(tx: &mut Tx, user_id: Uuid) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    let now = tx.now;
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, Expr::val(now))
        .filter(refresh_token::Column::UserId.eq(user_id))
        .filter(refresh_token::Column::CompanyId.eq(tenant))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .exec(tx.db())
        .await?;
    Ok(())
}

/// Removes the membership (to the trash), its index and its sessions in the company; the
/// global user stays
pub async fn remove(tx: &mut Tx, membership: &Membership) -> ApiResult<()> {
    membership::Entity::delete_by_id(membership.id)
        .exec(tx.db())
        .await?;
    user_company::Entity::delete_by_id(membership.id)
        .exec(tx.db())
        .await?;
    revoke_user_in_company(tx, membership.user_id).await?;
    tx.audit(
        ENTITY,
        membership.id,
        RevType::Delete,
        membership.snapshot(),
    )
    .await
}

/// The membership of a snapshot of the history
pub fn from_snapshot(data: &Value) -> Option<Membership> {
    let uuid = |key: &str| data.get(key).and_then(Value::as_str).and_then(parse_uuid);
    let refs = |key: &str| -> Vec<Uuid> {
        data.get(key)
            .and_then(Value::as_array)
            .map(|list| {
                list.iter()
                    .filter_map(|i| i.get("id").and_then(Value::as_str).and_then(parse_uuid))
                    .collect()
            })
            .unwrap_or_default()
    };
    Some(Membership {
        id: uuid("id")?,
        user_id: uuid("userId")?,
        status: data
            .get("status")
            .and_then(Value::as_str)
            .unwrap_or("active")
            .to_string(),
        is_owner: data
            .get("isOwner")
            .and_then(Value::as_bool)
            .unwrap_or(false),
        job_title: data
            .get("jobTitle")
            .and_then(Value::as_str)
            .map(str::to_string),
        commission_percent: data
            .get("commissionPercent")
            .and_then(crate::core::json::parse_decimal)
            .unwrap_or_else(|| Decimal::new(0, 4)),
        default_store_id: uuid("defaultStoreId"),
        joined_at: data
            .get("joinedAt")
            .and_then(Value::as_str)
            .and_then(crate::core::json::parse_instant)
            .unwrap_or_else(ids::now),
        roles: refs("roles")
            .into_iter()
            .map(|id| RoleRef {
                id,
                code: String::new(),
                name: String::new(),
            })
            .collect(),
        store_ids: refs("stores"),
    })
}
