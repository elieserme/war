//! What a membership may do in its company (docs/02-api.md §5): its roles, permissions and
//! stores, read in the company (row level security) and kept 60 s per instance. A change of
//! roles or memberships invalidates it at once here; another instance takes up to a minute.
//! The owner role has every permission.

use std::collections::HashSet;
use std::sync::Arc;
use std::time::Duration;

use entity::{company, membership, membership_role, membership_store, role};
use moka::future::Cache;
use sea_orm::{ColumnTrait, ConnectionTrait, DatabaseConnection, DbErr, EntityTrait, QueryFilter, QueryOrder, QuerySelect};
use uuid::Uuid;

use crate::catalog;

#[derive(Debug, Clone, Default)]
pub struct Access {
    pub active: bool,
    pub owner: bool,
    /// The codes of its roles, sorted
    pub roles: Vec<String>,
    pub permissions: Arc<HashSet<String>>,
    /// The stores it may operate (none: all), sorted
    pub stores: Vec<Uuid>,
}

impl Access {
    pub fn can(&self, permission: &str) -> bool {
        self.active && self.permissions.contains(permission)
    }

    /// 403 membership_inactive for a suspended membership, 403 forbidden without the permission
    pub fn require(&self, permission: &str) -> crate::error::Result<()> {
        if !self.active {
            return Err(crate::error::Error::inactive());
        }
        if !self.permissions.contains(permission) {
            return Err(crate::error::Error::Forbidden("forbidden", format!("Permissão necessária: {permission}")));
        }
        Ok(())
    }

    /// The permissions shown to the client: `*` for the owner
    pub fn visible_permissions(&self) -> Vec<String> {
        if self.owner {
            return vec!["*".into()];
        }
        let mut list: Vec<String> = self.permissions.iter().cloned().collect();
        list.sort();
        list
    }
}

/// The access of the membership, read on a connection in its company
pub async fn read(db: &impl ConnectionTrait, company: &str, membership: Uuid) -> Result<Access, DbErr> {
    let Some(m) = membership::Entity::find().filter(membership::Column::Id.eq(membership)).one(db).await? else {
        return Ok(Access::default());
    };
    let company_active = company::Entity::find_by_id(company.to_string()).one(db).await?.is_some_and(|c| c.status == "active");
    let role_ids: Vec<Uuid> = membership_role::Entity::find()
        .filter(membership_role::Column::MembershipId.eq(membership))
        .select_only()
        .column(membership_role::Column::RoleId)
        .into_tuple()
        .all(db)
        .await?;
    let roles = role::Entity::find().filter(role::Column::Id.is_in(role_ids)).all(db).await?;
    let stores: Vec<Uuid> = membership_store::Entity::find()
        .filter(membership_store::Column::MembershipId.eq(membership))
        .select_only()
        .column(membership_store::Column::StoreId)
        .order_by_asc(membership_store::Column::StoreId)
        .into_tuple()
        .all(db)
        .await?;
    let mut codes: Vec<String> = roles.iter().map(|r| r.code.clone()).collect();
    codes.sort();
    let owner = codes.iter().any(|c| c == catalog::OWNER);
    let permissions: HashSet<String> = if owner {
        catalog::PERMISSIONS.iter().map(|p| p.code.to_string()).collect()
    } else {
        roles.iter().flat_map(|r| r.permission_codes.iter().cloned()).collect()
    };
    Ok(Access { active: m.status == "active" && company_active, owner, roles: codes, permissions: Arc::new(permissions), stores })
}

/// The cache of the accesses; concurrent misses of a key share one read
#[derive(Clone)]
pub struct Accesses {
    cache: Cache<(String, Uuid), Access>,
}

impl Default for Accesses {
    fn default() -> Self {
        Self { cache: Cache::builder().max_capacity(100_000).time_to_live(Duration::from_secs(60)).build() }
    }
}

impl Accesses {
    pub async fn load(&self, db: &DatabaseConnection, company: &str, membership: Uuid) -> Result<Access, DbErr> {
        let key = (company.to_string(), membership);
        self.cache
            .try_get_with(key, async {
                let txn = crate::tenant::begin(db, company).await?;
                let access = read(&txn, company, membership).await?;
                txn.commit().await?;
                Ok::<_, DbErr>(access)
            })
            .await
            .map_err(|e: Arc<DbErr>| DbErr::Custom(e.to_string()))
    }

    pub fn invalidate(&self) {
        self.cache.invalidate_all();
    }
}
