//! The generic CRUD of the registers (docs/02-api.md §7–8.1) on SeaORM: a `Resource` names
//! its entity, the body it reads, the view it answers, the columns of the filters and its
//! hooks; these functions do the rest the same way for all: the filtered and sorted page, the
//! record, create, the PUT that creates or replaces, delete to the trash, the history and the
//! restore. Every query names the company of the caller (the leading column of the keys)
//! besides the row level security, and every write keeps its history in the same transaction.

use std::future::Future;
use std::str::FromStr;

use sea_orm::{
    ActiveModelBehavior, ActiveModelTrait, ColumnTrait, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait,
    FromQueryResult, IntoActiveModel, ModelTrait, PaginatorTrait, QueryFilter, QueryOrder, QuerySelect, Select, TryIntoModel, Value,
};
use serde::Serialize;
use serde::de::DeserializeOwned;
use uuid::Uuid;

use crate::access::Access;
use crate::audit::{self, RevType, Revision, Trail};
use crate::error::{Error, Result};
use crate::filters::{self, Column, STANDARD};
use crate::{clock, tenant};

/// Who writes: the company, the user and what the user may do there
#[derive(Debug, Clone)]
pub struct Actor {
    pub tenant: String,
    pub user: Uuid,
    pub access: Access,
}

impl Actor {
    pub fn require(&self, permission: &str) -> Result<()> {
        self.access.require(permission)
    }
}

pub trait Resource: Send + Sync + 'static {
    type Entity: EntityTrait<Model = Self::Model, ActiveModel = Self::Active>;
    type Model: ModelTrait<Entity = Self::Entity> + FromQueryResult + IntoActiveModel<Self::Active> + Clone + Send + Sync;
    type Active: ActiveModelTrait<Entity = Self::Entity> + ActiveModelBehavior + TryIntoModel<Self::Model> + Send + Sync;
    /// The body of POST and PUT (its rules checked before the permission)
    type Body: DeserializeOwned + validator::Validate + Send + Sync + 'static;
    /// The record as answered, and as the history keeps it
    type View: Serialize + Send + Sync + 'static;

    /// The type in the history (`audit_record.entity_type`)
    const ENTITY: &'static str;
    /// The prefix of the permissions: `colors` → `colors.read`, `colors.create`, ...
    const PERMISSION: &'static str;
    /// For modules without `.trash` in the catalog (roles use `roles.delete`)
    const TRASH_PERMISSION: Option<&'static str> = None;
    /// The fields the filters and the sort may name, besides the id and the stamps
    const COLUMNS: &'static [Column];
    /// The columns of `?q=`
    const SEARCH: &'static [&'static str] = &[];
    /// A write changes what the memberships may do (the roles)
    const CHANGES_ACCESS: bool = false;

    fn view(model: &Self::Model) -> Self::View;

    /// The fields of the body over the record; on a PUT, `existing` is the stored one, whose
    /// fields kept by the API (read only) stay
    fn fill(body: Self::Body, active: &mut Self::Active, existing: Option<&Self::Model>);

    /// The rules that need the database, in the transaction, before the write
    fn validate<'a>(_txn: &'a DatabaseTransaction, _actor: &'a Actor, _body: &'a mut Self::Body,
        _existing: Option<&'a Self::Model>) -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The blocks of a delete (409 cannot_delete)
    fn before_delete<'a>(_txn: &'a DatabaseTransaction, _model: &'a Self::Model) -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    fn action(action: &str) -> String {
        format!("{}.{action}", Self::PERMISSION)
    }

    fn trash_permission() -> String {
        Self::TRASH_PERMISSION.map_or_else(|| Self::action("trash"), str::to_string)
    }
}

fn column<E: EntityTrait>(name: &str) -> E::Column {
    E::Column::from_str(name).ok().unwrap_or_else(|| panic!("{} has no column {name}", E::default().table_name()))
}

fn of_company<R: Resource>(tenant: &str) -> Select<R::Entity> {
    R::Entity::find().filter(column::<R::Entity>("tenant_id").eq(tenant))
}

fn snapshot<R: Resource>(model: &R::Model) -> Result<serde_json::Value> {
    serde_json::to_value(R::view(model)).map_err(|e| Error::Db(sea_orm::DbErr::Custom(e.to_string())))
}

/// `Invalid UUID version: expected version 7, got version 4`: an id must be a v7
pub fn check_v7(id: Uuid) -> std::result::Result<(), String> {
    if id.get_version_num() == 7 && id.get_variant() == uuid::Variant::RFC4122 {
        return Ok(());
    }
    let version = id.to_string().chars().nth(14).unwrap_or('0');
    Err(format!("Invalid UUID version: expected version 7, got version {version}"))
}

pub async fn find<R: Resource>(db: &impl ConnectionTrait, tenant: &str, id: Uuid, lock: bool) -> Result<Option<R::Model>> {
    let mut select = of_company::<R>(tenant).filter(column::<R::Entity>("id").eq(id));
    if lock {
        select = select.lock_exclusive();
    }
    Ok(select.one(db).await?)
}

/// A read in the company (a transaction, for the setting of the row level security)
async fn read<T>(db: &DatabaseConnection, tenant: &str, work: impl AsyncFnOnce(&DatabaseTransaction) -> Result<T>) -> Result<T> {
    let txn = tenant::begin(db, tenant).await?;
    let value = work(&txn).await?;
    txn.commit().await?;
    Ok(value)
}

/// A page of the records that pass the filters of the parameters, and how many pass
pub async fn list<R: Resource>(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<(Vec<R::View>, u64, u64, u64)> {
    actor.require(&R::action("read"))?;
    let (page, size) = filters::paging(params)?;
    let columns: Vec<Column> = STANDARD.iter().chain(R::COLUMNS).copied().collect();
    let condition = filters::conditions(&columns, params, &[], R::SEARCH)?;
    let order = filters::order(&columns, params)?;
    read(db, &actor.tenant, async |txn| {
        let select = of_company::<R>(&actor.tenant).filter(condition);
        let total = select.clone().count(txn).await?;
        let mut sorted = select;
        for (expr, o) in order {
            sorted = sorted.order_by(expr, o);
        }
        let models = sorted.offset(page * size).limit(size).all(txn).await?;
        Ok((models.iter().map(R::view).collect(), total, page, size))
    })
    .await
}

/// How many records there are, without filters
pub async fn count<R: Resource>(db: &DatabaseConnection, actor: &Actor) -> Result<u64> {
    actor.require(&R::action("read"))?;
    read(db, &actor.tenant, async |txn| Ok(of_company::<R>(&actor.tenant).count(txn).await?)).await
}

pub async fn one<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<R::View> {
    actor.require(&R::action("read"))?;
    let model = read(db, &actor.tenant, async |txn| find::<R>(txn, &actor.tenant, id, false).await).await?;
    model.as_ref().map(R::view).ok_or(Error::NotFound)
}

async fn insert<R: Resource>(txn: &DatabaseTransaction, actor: &Actor, trail: &mut Trail, id: Uuid, body: R::Body) -> Result<R::Model> {
    let mut active = <R::Active as ActiveModelTrait>::default();
    R::fill(body, &mut active, None);
    let now: Value = Some(clock::now()).into();
    let by: Value = Some(actor.user).into();
    let c = column::<R::Entity>;
    active.set(c("tenant_id"), actor.tenant.clone().into());
    active.set(c("id"), id.into());
    active.set(c("created_at"), now.clone());
    active.set(c("created_by"), by.clone());
    active.set(c("updated_at"), now);
    active.set(c("updated_by"), by);
    let model = active.clone().try_into_model()?;
    R::Entity::insert(active).exec_without_returning(txn).await?;
    trail.record(txn, R::ENTITY, id, RevType::Create, snapshot::<R>(&model)?).await?;
    Ok(model)
}

/// The stored record replaced by the body; an update (and its history) only when it changed
async fn write<R: Resource>(txn: &DatabaseTransaction, actor: &Actor, trail: &mut Trail, existing: &R::Model, body: R::Body) -> Result<R::Model> {
    let mut active = existing.clone().into_active_model();
    R::fill(body, &mut active, Some(existing));
    let model = active.clone().try_into_model()?;
    let after = snapshot::<R>(&model)?;
    if after == snapshot::<R>(existing)? {
        return Ok(model);
    }
    let c = column::<R::Entity>;
    active.set(c("updated_at"), Some(clock::now()).into());
    active.set(c("updated_by"), Some(actor.user).into());
    let id = model.get(c("id"));
    R::Entity::update(active).exec(txn).await?;
    let id = match id {
        Value::Uuid(Some(id)) => id,
        _ => return Err(Error::NotFound),
    };
    trail.record(txn, R::ENTITY, id, RevType::Update, after).await?;
    Ok(model)
}

pub async fn create<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Option<Uuid>, mut body: R::Body) -> Result<(Uuid, R::View)> {
    actor.require(&R::action("create"))?;
    let id = id.unwrap_or_else(Uuid::now_v7);
    let txn = tenant::begin(db, &actor.tenant).await?;
    R::validate(&txn, actor, &mut body, None).await?;
    let mut trail = Trail::new(&actor.tenant, Some(actor.user));
    let model = insert::<R>(&txn, actor, &mut trail, id, body).await?;
    txn.commit().await?;
    Ok((id, R::view(&model)))
}

/// Replaces the record of the id, or creates it with the id: `Some` view when created
pub async fn put<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid, mut body: R::Body) -> Result<Option<R::View>> {
    let txn = tenant::begin(db, &actor.tenant).await?;
    let mut trail = Trail::new(&actor.tenant, Some(actor.user));
    let created = match find::<R>(&txn, &actor.tenant, id, true).await? {
        None => {
            actor.require(&R::action("create"))?;
            R::validate(&txn, actor, &mut body, None).await?;
            Some(R::view(&insert::<R>(&txn, actor, &mut trail, id, body).await?))
        }
        Some(existing) => {
            actor.require(&R::action("update"))?;
            R::validate(&txn, actor, &mut body, Some(&existing)).await?;
            write::<R>(&txn, actor, &mut trail, &existing, body).await?;
            None
        }
    };
    txn.commit().await?;
    Ok(created)
}

pub async fn delete<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<()> {
    actor.require(&R::action("delete"))?;
    let txn = tenant::begin(db, &actor.tenant).await?;
    let model = find::<R>(&txn, &actor.tenant, id, true).await?.ok_or(Error::NotFound)?;
    R::before_delete(&txn, &model).await?;
    R::Entity::delete_many()
        .filter(column::<R::Entity>("tenant_id").eq(&actor.tenant))
        .filter(column::<R::Entity>("id").eq(id))
        .exec(&txn)
        .await?;
    let mut trail = Trail::new(&actor.tenant, Some(actor.user));
    trail.record(&txn, R::ENTITY, id, RevType::Delete, snapshot::<R>(&model)?).await?;
    txn.commit().await?;
    Ok(())
}

/// The history of the record, the oldest first: `[]` for a record without one (the seed),
/// 404 for an id that never was in the company
pub async fn revisions<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<Revision<serde_json::Value>>> {
    actor.require(&R::action("audit"))?;
    read(db, &actor.tenant, async |txn| {
        let rows = audit::revisions(txn, &actor.tenant, R::ENTITY, id).await?;
        if rows.is_empty() && find::<R>(txn, &actor.tenant, id, false).await?.is_none() {
            return Err(Error::NotFound);
        }
        Ok(rows.into_iter().map(audit::RevisionRow::raw).collect())
    })
    .await
}

/// The deleted records, the newest first
pub async fn trash<R: Resource>(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)])
    -> Result<(Vec<Revision<serde_json::Value>>, u64, u64, u64)> {
    actor.require(&R::trash_permission())?;
    let (page, size) = filters::paging(params)?;
    read(db, &actor.tenant, async |txn| {
        let (rows, total) = audit::trash(txn, &actor.tenant, R::ENTITY, page, size).await?;
        Ok((rows.into_iter().map(audit::RevisionRow::raw).collect(), total, page, size))
    })
    .await
}

/// The record again with its id, as it was deleted: 409 without a body when it exists
pub async fn restore<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<R::View> {
    actor.require(&R::trash_permission())?;
    let txn = tenant::begin(db, &actor.tenant).await?;
    if find::<R>(&txn, &actor.tenant, id, false).await?.is_some() {
        return Err(Error::Conflicted);
    }
    let data = audit::deleted_snapshot(&txn, &actor.tenant, R::ENTITY, id).await?.ok_or(Error::NotFound)?;
    let mut body: R::Body = serde_json::from_value(data).map_err(|_| Error::NotFound)?;
    R::validate(&txn, actor, &mut body, None).await?;
    let mut trail = Trail::new(&actor.tenant, Some(actor.user));
    let model = insert::<R>(&txn, actor, &mut trail, id, body).await?;
    txn.commit().await?;
    Ok(R::view(&model))
}
