//! The memberships of the company: a user in this company (company_users in the docs, 03 §2),
//! its roles, the stores it may operate (none means all) and whether it is active. Writes
//! keep the global user_company index in step; the last active owner can never be removed,
//! suspended or lose the owner role (04 §2.2).

use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde_json::{Value, json};
use sqlx::{PgConnection, Row};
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

const SELECT: &str = "select id, user_id, status, is_owner, job_title, commission_percent, default_store_id, joined_at
    from membership where tenant_id = $1";

fn read(row: &sqlx::postgres::PgRow) -> Result<Membership, sqlx::Error> {
    Ok(Membership {
        id: row.try_get(0)?,
        user_id: row.try_get(1)?,
        status: row.try_get(2)?,
        is_owner: row.try_get(3)?,
        job_title: row.try_get(4)?,
        commission_percent: row.try_get(5)?,
        default_store_id: row.try_get(6)?,
        joined_at: row.try_get(7)?,
        roles: vec![],
        store_ids: vec![],
    })
}

async fn fill(
    conn: &mut PgConnection,
    tenant: &str,
    memberships: &mut [Membership],
) -> ApiResult<()> {
    let ids: Vec<Uuid> = memberships.iter().map(|m| m.id).collect();
    let roles = sqlx::query(
        "select mr.membership_id, r.id, r.code, r.name from membership_role mr join role r on r.id = mr.role_id
         where mr.tenant_id = $1 and mr.membership_id = any($2) order by r.code",
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&mut *conn)
    .await?;
    for row in roles {
        let owner: Uuid = row.try_get(0)?;
        if let Some(m) = memberships.iter_mut().find(|m| m.id == owner) {
            m.roles.push(RoleRef {
                id: row.try_get(1)?,
                code: row.try_get(2)?,
                name: row.try_get(3)?,
            });
        }
    }
    let stores = sqlx::query(
        "select membership_id, store_id from membership_store where tenant_id = $1 and membership_id = any($2) order by store_id",
    )
    .bind(tenant)
    .bind(&ids)
    .fetch_all(&mut *conn)
    .await?;
    for row in stores {
        let owner: Uuid = row.try_get(0)?;
        if let Some(m) = memberships.iter_mut().find(|m| m.id == owner) {
            m.store_ids.push(row.try_get(1)?);
        }
    }
    Ok(())
}

pub async fn find(
    conn: &mut PgConnection,
    tenant: &str,
    id: Uuid,
    lock: bool,
) -> ApiResult<Option<Membership>> {
    let sql = format!(
        "{SELECT} and id = $2{}",
        if lock { " for update" } else { "" }
    );
    let Some(row) = sqlx::query(sqlx::AssertSqlSafe(sql))
        .bind(tenant)
        .bind(id)
        .fetch_optional(&mut *conn)
        .await?
    else {
        return Ok(None);
    };
    let mut list = vec![read(&row)?];
    fill(conn, tenant, &mut list).await?;
    Ok(list.pop())
}

/// A page of the memberships, by the date they joined
pub async fn page(
    conn: &mut PgConnection,
    tenant: &str,
    page: i64,
    size: i64,
) -> ApiResult<(Vec<Membership>, i64)> {
    let sql = format!("{SELECT} order by joined_at, id offset $2 limit $3");
    let rows = sqlx::query(sqlx::AssertSqlSafe(sql))
        .bind(tenant)
        .bind(page * size)
        .bind(size)
        .fetch_all(&mut *conn)
        .await?;
    let mut list = rows.iter().map(read).collect::<Result<Vec<_>, _>>()?;
    fill(conn, tenant, &mut list).await?;
    let total: i64 = sqlx::query_scalar("select count(*) from membership where tenant_id = $1")
        .bind(tenant)
        .fetch_one(&mut *conn)
        .await?;
    Ok((list, total))
}

/// The roles of the ids, each of this company, or 422 invalid_reference
pub async fn roles(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
    field: &str,
) -> ApiResult<Vec<RoleRef>> {
    let mut wanted = ids.to_vec();
    wanted.sort();
    wanted.dedup();
    let found = existing_roles(conn, tenant, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Problem::invalid_reference(field).into());
    }
    Ok(found)
}

/// The roles of the ids that still exist (an invitation may point at a deleted one)
pub async fn existing_roles(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
) -> ApiResult<Vec<RoleRef>> {
    let rows = sqlx::query(
        "select id, code, name from role where tenant_id = $1 and id = any($2) order by code",
    )
    .bind(tenant)
    .bind(ids)
    .fetch_all(conn)
    .await?;
    Ok(rows
        .iter()
        .map(|r| {
            Ok(RoleRef {
                id: r.try_get(0)?,
                code: r.try_get(1)?,
                name: r.try_get(2)?,
            })
        })
        .collect::<Result<_, sqlx::Error>>()?)
}

pub async fn stores(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
    field: &str,
) -> ApiResult<Vec<Uuid>> {
    let mut wanted = ids.to_vec();
    wanted.sort();
    wanted.dedup();
    let found = existing_stores(conn, tenant, &wanted).await?;
    if found.len() != wanted.len() {
        return Err(Problem::invalid_reference(field).into());
    }
    Ok(found)
}

pub async fn existing_stores(
    conn: &mut PgConnection,
    tenant: &str,
    ids: &[Uuid],
) -> ApiResult<Vec<Uuid>> {
    Ok(
        sqlx::query_scalar(
            "select id from store where tenant_id = $1 and id = any($2) order by id",
        )
        .bind(tenant)
        .bind(ids)
        .fetch_all(conn)
        .await?,
    )
}

async fn insert_links(tx: &mut Tx, id: Uuid, roles: &[Uuid], stores: &[Uuid]) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    sqlx::query("insert into membership_role (tenant_id, membership_id, role_id) select $1, $2, unnest($3::uuid[])")
        .bind(&tenant)
        .bind(id)
        .bind(roles)
        .execute(tx.db())
        .await?;
    sqlx::query("insert into membership_store (tenant_id, membership_id, store_id) select $1, $2, unnest($3::uuid[])")
        .bind(&tenant)
        .bind(id)
        .bind(stores)
        .execute(tx.db())
        .await?;
    Ok(())
}

/// Adds the membership (in the company of tx), its index and its history
pub async fn insert(tx: &mut Tx, membership: &Membership) -> ApiResult<()> {
    sqlx::query(
        "insert into membership (id, tenant_id, created_at, created_by, updated_at, updated_by, user_id, status, is_owner,
             job_title, commission_percent, default_store_id, joined_at)
         values ($1, $2, $3, $4, $3, $4, $5, $6, $7, $8, $9, $10, $11)",
    )
    .bind(membership.id)
    .bind(tx.tenant.clone())
    .bind(tx.now)
    .bind(tx.actor)
    .bind(membership.user_id)
    .bind(&membership.status)
    .bind(membership.is_owner)
    .bind(&membership.job_title)
    .bind(membership.commission_percent)
    .bind(membership.default_store_id)
    .bind(membership.joined_at)
    .execute(tx.db())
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
    sqlx::query(
        "insert into user_company (membership_id, user_id, company_id, status, roles) values ($1, $2, $3, $4, $5)
         on conflict (membership_id) do update set status = excluded.status, roles = excluded.roles",
    )
    .bind(membership.id)
    .bind(membership.user_id)
    .bind(tx.tenant.clone())
    .bind(&membership.status)
    .bind(membership.role_codes())
    .execute(tx.db())
    .await?;
    Ok(())
}

/// Stores the changed membership (its roles and stores replaced), its index and history
pub async fn update(tx: &mut Tx, before: &Membership, after: &Membership) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    sqlx::query(
        "update membership set status = $1, job_title = $2, commission_percent = $3, default_store_id = $4,
             updated_at = $5, updated_by = $6 where tenant_id = $7 and id = $8",
    )
    .bind(&after.status)
    .bind(&after.job_title)
    .bind(after.commission_percent)
    .bind(after.default_store_id)
    .bind(tx.now)
    .bind(tx.actor)
    .bind(&tenant)
    .bind(after.id)
    .execute(tx.db())
    .await?;
    sqlx::query("delete from membership_role where tenant_id = $1 and membership_id = $2")
        .bind(&tenant)
        .bind(after.id)
        .execute(tx.db())
        .await?;
    sqlx::query("delete from membership_store where tenant_id = $1 and membership_id = $2")
        .bind(&tenant)
        .bind(after.id)
        .execute(tx.db())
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
    let tenant = tx.tenant.clone();
    let owners: i64 = sqlx::query_scalar(
        "select count(distinct m.id) from membership m join membership_role mr on mr.membership_id = m.id
         join role r on r.id = mr.role_id where m.tenant_id = $1 and m.status = 'active' and r.code = 'owner'",
    )
    .bind(&tenant)
    .fetch_one(tx.db())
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
    sqlx::query("update refresh_token set revoked_at = $1 where user_id = $2 and company_id = $3 and revoked_at is null")
        .bind(now)
        .bind(user_id)
        .bind(&tenant)
        .execute(tx.db())
        .await?;
    Ok(())
}

/// Removes the membership (to the trash), its index and its sessions in the company; the
/// global user stays
pub async fn remove(tx: &mut Tx, membership: &Membership) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    sqlx::query("delete from membership where tenant_id = $1 and id = $2")
        .bind(&tenant)
        .bind(membership.id)
        .execute(tx.db())
        .await?;
    sqlx::query("delete from user_company where membership_id = $1")
        .bind(membership.id)
        .execute(tx.db())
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
