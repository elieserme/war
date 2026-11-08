//! The memberships of a company (04 §2.2): a user in the company, its roles, the stores it
//! may operate (none means all) and whether it is active. Writes keep the global
//! `user_company` index in step; the last active owner can never be removed, suspended or
//! lose the owner role. Members are not a generic resource: their roles and stores are links,
//! and their user is global.

use std::collections::HashMap;

use entity::{custom_user, membership, membership_role, membership_store, refresh_token, role, store, user_company};
use rust_decimal::Decimal;
use sea_orm::sea_query::{Expr, OnConflict};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbErr, EntityTrait, PaginatorTrait,
    QueryFilter, QueryOrder, QuerySelect,
};
use serde::{Deserialize, Serialize};
use serde_json::json;
use uuid::Uuid;

use crate::audit::{self, RevType, Revision, Trail};
use crate::clock::{self, Instant};
use crate::crud::Actor;
use crate::error::{Error, Result};
use crate::{catalog, filters, tenant};

pub const ENTITY: &str = "Membership";

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, utoipa::ToSchema)]
pub struct RoleRef {
    pub id: Uuid,
    #[serde(default)]
    pub code: String,
    #[serde(default)]
    pub name: String,
}

#[derive(Debug, Clone, PartialEq)]
pub struct Membership {
    pub id: Uuid,
    pub user_id: Uuid,
    pub status: String,
    pub is_owner: bool,
    pub job_title: Option<String>,
    pub commission_percent: Decimal,
    pub default_store_id: Option<Uuid>,
    pub joined_at: Instant,
    /// Sorted by code
    pub roles: Vec<RoleRef>,
    /// Sorted
    pub store_ids: Vec<Uuid>,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UserRef {
    pub id: Uuid,
    pub name: String,
    pub email: String,
}

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MemberView {
    pub id: Uuid,
    pub user: Option<UserRef>,
    pub roles: Vec<RoleRef>,
    pub store_ids: Vec<Uuid>,
    pub status: String,
    pub is_owner: bool,
    pub job_title: Option<String>,
    pub commission_percent: String,
    pub default_store_id: Option<Uuid>,
    pub joined_at: String,
}

/// What `PUT /users/{id}` changes
#[derive(Debug, Default)]
pub struct MemberUpdate {
    pub role_ids: Vec<Uuid>,
    pub store_ids: Vec<Uuid>,
    pub status: Option<String>,
    pub job_title: Option<String>,
    pub commission_percent: Option<Decimal>,
    pub default_store_id: Option<Uuid>,
}

impl Membership {
    pub fn has_role(&self, code: &str) -> bool {
        self.roles.iter().any(|r| r.code == code)
    }

    pub fn active_owner(&self) -> bool {
        self.has_role(catalog::OWNER) && self.status == "active"
    }

    /// The membership as the history keeps it
    pub fn snapshot(&self) -> serde_json::Value {
        json!({
            "id": self.id, "userId": self.user_id, "status": self.status, "isOwner": self.is_owner, "jobTitle": self.job_title,
            "commissionPercent": crate::json::scaled(self.commission_percent, 4), "defaultStoreId": self.default_store_id,
            "joinedAt": crate::json::instant::text(&self.joined_at), "roles": self.roles,
            "stores": self.store_ids.iter().map(|s| json!({ "id": s })).collect::<Vec<_>>(),
        })
    }

    /// The membership of a snapshot of the history
    pub fn from_snapshot(data: &serde_json::Value) -> Option<Membership> {
        let id = |key: &str| data.get(key).and_then(|v| v.as_str()).and_then(|s| Uuid::parse_str(s).ok());
        let refs = |key: &str| -> Vec<Uuid> {
            data.get(key).and_then(|v| v.as_array()).map_or_else(Vec::new, |items| {
                items.iter().filter_map(|i| i.get("id").and_then(|v| v.as_str()).and_then(|s| Uuid::parse_str(s).ok())).collect()
            })
        };
        Some(Membership {
            id: id("id")?,
            user_id: id("userId")?,
            status: data.get("status").and_then(|v| v.as_str()).unwrap_or("active").to_string(),
            is_owner: data.get("isOwner").and_then(|v| v.as_bool()).unwrap_or(false),
            job_title: data.get("jobTitle").and_then(|v| v.as_str()).map(str::to_string),
            commission_percent: data.get("commissionPercent").and_then(|v| v.as_str()).and_then(|s| s.parse().ok()).unwrap_or(Decimal::new(0, 4)),
            default_store_id: id("defaultStoreId"),
            joined_at: data.get("joinedAt").and_then(|v| v.as_str()).and_then(|s| chrono::DateTime::parse_from_rfc3339(s).ok()).unwrap_or_else(clock::now),
            roles: refs("roles").into_iter().map(|id| RoleRef { id, code: String::new(), name: String::new() }).collect(),
            store_ids: refs("stores"),
        })
    }
}

fn of(m: membership::Model) -> Membership {
    Membership {
        id: m.id, user_id: m.user_id, status: m.status, is_owner: m.is_owner, job_title: m.job_title,
        commission_percent: m.commission_percent, default_store_id: m.default_store_id, joined_at: m.joined_at,
        roles: Vec::new(), store_ids: Vec::new(),
    }
}

/// The roles and stores of the memberships
async fn fill(db: &impl ConnectionTrait, tenant: &str, rows: Vec<membership::Model>) -> Result<Vec<Membership>> {
    let mut list: Vec<Membership> = rows.into_iter().map(of).collect();
    let ids: Vec<Uuid> = list.iter().map(|m| m.id).collect();
    let at: HashMap<Uuid, usize> = list.iter().enumerate().map(|(i, m)| (m.id, i)).collect();
    let links = membership_role::Entity::find()
        .filter(membership_role::Column::TenantId.eq(tenant))
        .filter(membership_role::Column::MembershipId.is_in(ids.clone()))
        .all(db)
        .await?;
    let roles = existing_roles(db, tenant, &links.iter().map(|l| l.role_id).collect::<Vec<_>>()).await?;
    for r in &roles {
        for l in links.iter().filter(|l| l.role_id == r.id) {
            list[at[&l.membership_id]].roles.push(r.clone());
        }
    }
    let stores = membership_store::Entity::find()
        .filter(membership_store::Column::TenantId.eq(tenant))
        .filter(membership_store::Column::MembershipId.is_in(ids))
        .order_by_asc(membership_store::Column::StoreId)
        .all(db)
        .await?;
    for s in stores {
        list[at[&s.membership_id]].store_ids.push(s.store_id);
    }
    Ok(list)
}

pub async fn find(db: &impl ConnectionTrait, tenant: &str, id: Uuid, lock: bool) -> Result<Option<Membership>> {
    let mut select = membership::Entity::find().filter(membership::Column::TenantId.eq(tenant)).filter(membership::Column::Id.eq(id));
    if lock {
        select = select.lock_exclusive();
    }
    let Some(row) = select.one(db).await? else { return Ok(None) };
    Ok(fill(db, tenant, vec![row]).await?.pop())
}

/// The roles of the ids that still exist, by code (an invitation may point at a deleted one)
pub async fn existing_roles(db: &impl ConnectionTrait, tenant: &str, ids: &[Uuid]) -> Result<Vec<RoleRef>> {
    if ids.is_empty() {
        return Ok(Vec::new());
    }
    Ok(role::Entity::find()
        .filter(role::Column::TenantId.eq(tenant))
        .filter(role::Column::Id.is_in(ids.to_vec()))
        .order_by_asc(role::Column::Code)
        .all(db)
        .await?
        .into_iter()
        .map(|r| RoleRef { id: r.id, code: r.code, name: r.name })
        .collect())
}

pub async fn existing_stores(db: &impl ConnectionTrait, tenant: &str, ids: &[Uuid]) -> Result<Vec<Uuid>> {
    if ids.is_empty() {
        return Ok(Vec::new());
    }
    Ok(store::Entity::find()
        .filter(store::Column::TenantId.eq(tenant))
        .filter(store::Column::Id.is_in(ids.to_vec()))
        .select_only()
        .column(store::Column::Id)
        .order_by_asc(store::Column::Id)
        .into_tuple()
        .all(db)
        .await?)
}

fn dedup(ids: &[Uuid]) -> Vec<Uuid> {
    let mut list = ids.to_vec();
    list.sort();
    list.dedup();
    list
}

/// The roles of the ids, each of the company, or 422 invalid_reference
pub async fn roles(db: &impl ConnectionTrait, tenant: &str, ids: &[Uuid], field: &'static str) -> Result<Vec<RoleRef>> {
    let wanted = dedup(ids);
    let found = existing_roles(db, tenant, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Error::InvalidReference(field));
    }
    Ok(found)
}

pub async fn stores(db: &impl ConnectionTrait, tenant: &str, ids: &[Uuid], field: &'static str) -> Result<Vec<Uuid>> {
    let wanted = dedup(ids);
    let found = existing_stores(db, tenant, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Error::InvalidReference(field));
    }
    Ok(found)
}

async fn insert_links(db: &impl ConnectionTrait, tenant: &str, m: &Membership) -> Result<()> {
    if !m.roles.is_empty() {
        membership_role::Entity::insert_many(m.roles.iter().map(|r| membership_role::ActiveModel {
            tenant_id: Set(tenant.to_string()), membership_id: Set(m.id), role_id: Set(r.id),
        }))
        .exec_without_returning(db)
        .await?;
    }
    if !m.store_ids.is_empty() {
        membership_store::Entity::insert_many(m.store_ids.iter().map(|s| membership_store::ActiveModel {
            tenant_id: Set(tenant.to_string()), membership_id: Set(m.id), store_id: Set(*s),
        }))
        .exec_without_returning(db)
        .await?;
    }
    Ok(())
}

/// The global index of the membership: its status and the codes of its roles
async fn index(db: &impl ConnectionTrait, tenant: &str, m: &Membership) -> Result<()> {
    user_company::Entity::insert(user_company::ActiveModel {
        membership_id: Set(m.id),
        user_id: Set(m.user_id),
        company_id: Set(tenant.to_string()),
        status: Set(m.status.clone()),
        roles: Set(m.roles.iter().map(|r| r.code.clone()).collect()),
    })
    .on_conflict(
        OnConflict::column(user_company::Column::MembershipId)
            .update_columns([user_company::Column::Status, user_company::Column::Roles])
            .to_owned(),
    )
    .exec_without_returning(db)
    .await?;
    Ok(())
}

/// Adds the membership (in the company of the transaction), its links, index and history
pub async fn insert(db: &impl ConnectionTrait, trail: &mut Trail, tenant: &str, actor: Option<Uuid>, m: &Membership) -> Result<()> {
    let now = Some(clock::now());
    membership::Entity::insert(membership::ActiveModel {
        tenant_id: Set(tenant.to_string()),
        id: Set(m.id),
        user_id: Set(m.user_id),
        status: Set(m.status.clone()),
        is_owner: Set(m.is_owner),
        job_title: Set(m.job_title.clone()),
        commission_percent: Set(m.commission_percent),
        default_store_id: Set(m.default_store_id),
        joined_at: Set(m.joined_at),
        created_at: Set(now),
        created_by: Set(actor),
        updated_at: Set(now),
        updated_by: Set(actor),
    })
    .exec_without_returning(db)
    .await?;
    insert_links(db, tenant, m).await?;
    index(db, tenant, m).await?;
    trail.record(db, ENTITY, m.id, RevType::Create, m.snapshot()).await?;
    Ok(())
}

/// Adds a new active membership of the user, with the roles and stores; answers its id
#[allow(clippy::too_many_arguments)]
pub async fn create(db: &impl ConnectionTrait, trail: &mut Trail, company: &str, actor: Option<Uuid>, user: Uuid,
    mut roles: Vec<RoleRef>, stores: Vec<Uuid>, owner: bool) -> std::result::Result<Uuid, DbErr> {
    roles.sort_by(|a, b| a.code.cmp(&b.code));
    let m = Membership {
        id: Uuid::now_v7(), user_id: user, status: "active".into(), is_owner: owner, job_title: None,
        commission_percent: Decimal::new(0, 4), default_store_id: None, joined_at: clock::now(), roles, store_ids: dedup(&stores),
    };
    insert(db, trail, company, actor, &m).await.map_err(|e| match e {
        Error::Db(e) => e,
        other => DbErr::Custom(other.to_string()),
    })?;
    Ok(m.id)
}

/// 409 last_owner unless another active owner remains
async fn require_other_owner(db: &impl ConnectionTrait, tenant: &str) -> Result<()> {
    let owners = membership::Entity::find()
        .filter(membership::Column::TenantId.eq(tenant))
        .filter(membership::Column::Status.eq("active"))
        .filter(Expr::cust_with_values(
            "exists (select 1 from membership_role mr join role r on r.tenant_id = mr.tenant_id and r.id = mr.role_id \
             where mr.tenant_id = membership.tenant_id and mr.membership_id = membership.id and r.code = $1)",
            [catalog::OWNER],
        ))
        .count(db)
        .await?;
    if owners <= 1 {
        return Err(Error::Conflict("last_owner", "A empresa precisa de ao menos um proprietário ativo.".into()));
    }
    Ok(())
}

/// Ends the sessions of the user in the company
async fn revoke_in_company(db: &impl ConnectionTrait, tenant: &str, user: Uuid) -> Result<()> {
    refresh_token::Entity::update_many()
        .col_expr(refresh_token::Column::RevokedAt, Expr::value(clock::now()))
        .filter(refresh_token::Column::UserId.eq(user))
        .filter(refresh_token::Column::CompanyId.eq(tenant))
        .filter(refresh_token::Column::RevokedAt.is_null())
        .exec(db)
        .await?;
    Ok(())
}

/// The members with their users (global), as answered
pub async fn views(db: &impl ConnectionTrait, list: Vec<Membership>) -> Result<Vec<MemberView>> {
    let users: HashMap<Uuid, custom_user::Model> = custom_user::Entity::find()
        .filter(custom_user::Column::Id.is_in(list.iter().map(|m| m.user_id).collect::<Vec<_>>()))
        .all(db)
        .await?
        .into_iter()
        .map(|u| (u.id, u))
        .collect();
    Ok(list
        .into_iter()
        .map(|m| MemberView {
            id: m.id,
            user: users.get(&m.user_id).map(|u| UserRef { id: u.id, name: u.name.clone(), email: u.email.clone() }),
            commission_percent: crate::json::scaled(m.commission_percent, 4),
            joined_at: crate::json::instant::text(&m.joined_at),
            roles: m.roles,
            store_ids: m.store_ids,
            status: m.status,
            is_owner: m.is_owner,
            job_title: m.job_title,
            default_store_id: m.default_store_id,
        })
        .collect())
}

async fn answer(db: &DatabaseConnection, tenant: &str, id: Uuid) -> Result<MemberView> {
    let txn = tenant::read(db, tenant).await?;
    let m = find(&txn, tenant, id, false).await?.ok_or(Error::NotFound)?;
    let view = views(&txn, vec![m]).await?.pop().ok_or(Error::NotFound)?;
    Ok(view)
}

/// A page of the members, by the date they joined
pub async fn page(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<(Vec<MemberView>, u64, u64, u64)> {
    actor.require("users.read")?;
    let (page, size) = filters::paging(params)?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let select = membership::Entity::find().filter(membership::Column::TenantId.eq(&actor.tenant));
    let total = select.clone().count(&txn).await?;
    let rows = select
        .order_by_asc(membership::Column::JoinedAt)
        .order_by_asc(membership::Column::Id)
        .offset(page * size)
        .limit(size)
        .all(&txn)
        .await?;
    let list = views(&txn, fill(&txn, &actor.tenant, rows).await?).await?;
    Ok((list, total, page, size))
}

pub async fn one(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<MemberView> {
    actor.require("users.read")?;
    answer(db, &actor.tenant, id).await
}

async fn write(txn: &DatabaseTransaction, trail: &mut Trail, tenant: &str, actor: Uuid, before: &Membership, after: &Membership) -> Result<()> {
    membership::Entity::update_many()
        .col_expr(membership::Column::Status, Expr::value(after.status.clone()))
        .col_expr(membership::Column::JobTitle, Expr::value(after.job_title.clone()))
        .col_expr(membership::Column::CommissionPercent, Expr::value(after.commission_percent))
        .col_expr(membership::Column::DefaultStoreId, Expr::value(after.default_store_id))
        .col_expr(membership::Column::UpdatedAt, Expr::value(clock::now()))
        .col_expr(membership::Column::UpdatedBy, Expr::value(actor))
        .filter(membership::Column::TenantId.eq(tenant))
        .filter(membership::Column::Id.eq(after.id))
        .exec(txn)
        .await?;
    membership_role::Entity::delete_many()
        .filter(membership_role::Column::TenantId.eq(tenant))
        .filter(membership_role::Column::MembershipId.eq(after.id))
        .exec(txn)
        .await?;
    membership_store::Entity::delete_many()
        .filter(membership_store::Column::TenantId.eq(tenant))
        .filter(membership_store::Column::MembershipId.eq(after.id))
        .exec(txn)
        .await?;
    insert_links(txn, tenant, after).await?;
    index(txn, tenant, after).await?;
    let snapshot = after.snapshot();
    if snapshot != before.snapshot() {
        trail.record(txn, ENTITY, after.id, RevType::Update, snapshot).await?;
    }
    Ok(())
}

/// The roles, stores, status, job and commission of a member. Only an owner gives or takes
/// the owner role; the last active owner keeps it. A member no longer active leaves its
/// sessions in the company.
pub async fn update(db: &DatabaseConnection, actor: &Actor, id: Uuid, request: MemberUpdate) -> Result<MemberView> {
    actor.require("users.update")?;
    let tenant = actor.tenant.as_str();
    let _slot = actor.writes.take(tenant).await?;
    let txn = tenant::begin(db, tenant).await?;
    let before = find(&txn, tenant, id, true).await?.ok_or(Error::NotFound)?;
    let roles = roles(&txn, tenant, &request.role_ids, "roleIds").await?;
    let owner_after = roles.iter().any(|r| r.code == catalog::OWNER);
    if before.has_role(catalog::OWNER) != owner_after && !actor.access.owner {
        return Err(Error::Forbidden("forbidden", "Só um proprietário pode dar ou tirar o perfil owner.".into()));
    }
    let stores = stores(&txn, tenant, &request.store_ids, "storeIds").await?;
    if let Some(s) = request.default_store_id
        && existing_stores(&txn, tenant, &[s]).await?.is_empty() {
            return Err(Error::InvalidReference("defaultStoreId"));
        }
    let status = request.status.unwrap_or_else(|| before.status.clone());
    if before.active_owner() && !(owner_after && status == "active") {
        require_other_owner(&txn, tenant).await?;
    }
    let after = Membership {
        roles,
        store_ids: stores,
        status,
        job_title: request.job_title,
        default_store_id: request.default_store_id,
        commission_percent: request.commission_percent.map_or(Decimal::new(0, 4), |p| {
            let mut p = p.round_dp_with_strategy(4, rust_decimal::RoundingStrategy::MidpointNearestEven);
            p.rescale(4);
            p
        }),
        ..before.clone()
    };
    let mut trail = Trail::new(tenant, Some(actor.user));
    write(&txn, &mut trail, tenant, actor.user, &before, &after).await?;
    if after.status != "active" {
        revoke_in_company(&txn, tenant, after.user_id).await?;
    }
    txn.commit().await?;
    answer(db, tenant, id).await
}

/// The member leaves the company (to the trash) with its sessions there; the user stays
pub async fn remove(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<()> {
    actor.require("users.delete")?;
    let tenant = actor.tenant.as_str();
    let _slot = actor.writes.take(tenant).await?;
    let txn = tenant::begin(db, tenant).await?;
    let m = find(&txn, tenant, id, true).await?.ok_or(Error::NotFound)?;
    if m.active_owner() {
        require_other_owner(&txn, tenant).await?;
    }
    membership::Entity::delete_many()
        .filter(membership::Column::TenantId.eq(tenant))
        .filter(membership::Column::Id.eq(id))
        .exec(&txn)
        .await?;
    user_company::Entity::delete_by_id(id).exec(&txn).await?;
    revoke_in_company(&txn, tenant, m.user_id).await?;
    let mut trail = Trail::new(tenant, Some(actor.user));
    trail.record(&txn, ENTITY, id, RevType::Delete, m.snapshot()).await?;
    txn.commit().await?;
    Ok(())
}

pub async fn trash(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<(Vec<Revision<serde_json::Value>>, u64, u64, u64)> {
    actor.require("users.delete")?;
    let (page, size) = filters::paging(params)?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let (rows, total) = audit::trash(&txn, &actor.tenant, ENTITY, page, size).await?;
    Ok((rows.into_iter().map(audit::RevisionRow::raw).collect(), total, page, size))
}

pub async fn revisions(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<Revision<serde_json::Value>>> {
    actor.require("users.audit")?;
    let txn = tenant::read(db, &actor.tenant).await?;
    let rows = audit::revisions(&txn, &actor.tenant, ENTITY, id).await?;
    if rows.is_empty() {
        return Err(Error::NotFound);
    }
    Ok(rows.into_iter().map(audit::RevisionRow::raw).collect())
}

/// The member again, as it was deleted, with the roles and stores that still exist
pub async fn restore(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<MemberView> {
    actor.require("users.delete")?;
    let tenant = actor.tenant.as_str();
    let _slot = actor.writes.take(tenant).await?;
    let txn = tenant::begin(db, tenant).await?;
    if find(&txn, tenant, id, false).await?.is_some() {
        return Err(Error::Conflict("conflict", "O registro já existe.".into()));
    }
    let data = audit::deleted_snapshot(&txn, tenant, ENTITY, id).await?.ok_or(Error::NotFound)?;
    let mut m = Membership::from_snapshot(&data).ok_or(Error::NotFound)?;
    let member = membership::Entity::find()
        .filter(membership::Column::TenantId.eq(tenant))
        .filter(membership::Column::UserId.eq(m.user_id))
        .count(&txn)
        .await?;
    if member > 0 {
        return Err(Error::Conflict("restore_conflict", "O usuário já faz parte da empresa.".into()));
    }
    m.roles = existing_roles(&txn, tenant, &m.roles.iter().map(|r| r.id).collect::<Vec<_>>()).await?;
    m.store_ids = existing_stores(&txn, tenant, &m.store_ids).await?;
    if let Some(s) = m.default_store_id
        && !m.store_ids.contains(&s) && existing_stores(&txn, tenant, &[s]).await?.is_empty() {
            m.default_store_id = None;
        }
    let mut trail = Trail::new(tenant, Some(actor.user));
    insert(&txn, &mut trail, tenant, Some(actor.user), &m).await?;
    txn.commit().await?;
    answer(db, tenant, id).await
}
