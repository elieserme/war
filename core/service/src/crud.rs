//! The generic CRUD of the registers (docs/02-api.md §7–8.1) on SeaORM: a `Resource` names
//! its entity, the body it reads, the view it answers, the columns of the filters and its
//! hooks; these functions do the rest the same way for all: the filtered and sorted page, the
//! record, create, the PUT that creates or replaces, delete to the trash, the history and the
//! restore. Every query names the company of the caller (the leading column of the keys)
//! besides the row level security, and every write keeps its history in the same transaction.
//!
//! Children edited with the parent (the models of a brand) are a `Child`: `sync_children`
//! deletes the rows that left, updates the changed ones and inserts the new ones, in that
//! order, so a new row may take the unique value of one that left in the same PUT.

use std::collections::HashMap;
use std::future::Future;
use std::str::FromStr;

use sea_orm::{
    ActiveModelBehavior, ActiveModelTrait, ColumnTrait, Condition, ConnectionTrait, DatabaseConnection, DatabaseTransaction, EntityTrait,
    FromQueryResult, IntoActiveModel, ModelTrait, PaginatorTrait, QueryFilter, QueryOrder, QuerySelect, Select, TryIntoModel, Value,
};
use serde::Serialize;
use serde::de::DeserializeOwned;
use uuid::Uuid;

use crate::access::Access;
use crate::audit::{self, RevType, Revision, Trail};
use crate::error::{Error, Result};
use crate::images::Images;
use crate::filters::{self, Column, STANDARD};
use crate::{clock, tenant};

/// Who writes: the company, the user and what the user may do there (and the images, whose
/// URLs the answers carry)
#[derive(Clone)]
pub struct Actor {
    pub tenant: String,
    pub user: Uuid,
    pub access: Access,
    pub images: Images,
    /// The write slots of the companies (TENANT_WRITE_MAX_CONCURRENT)
    pub writes: tenant::WriteSlots,
}

impl Actor {
    pub fn require(&self, permission: &str) -> Result<()> {
        self.access.require(permission)
    }
}

/// A write of a company: the transaction, who writes and its history
pub struct Tx<'a> {
    pub txn: DatabaseTransaction,
    pub actor: &'a Actor,
    pub trail: Trail,
    /// The write slot of the company, held until the transaction ends
    _slot: tenant::Slot,
}

impl<'a> Tx<'a> {
    pub async fn begin(db: &DatabaseConnection, actor: &'a Actor) -> Result<Tx<'a>> {
        // The slot first: a write waiting for one holds no connection
        let slot = actor.writes.take(&actor.tenant).await?;
        Ok(Tx { txn: tenant::begin(db, &actor.tenant).await?, actor, trail: Trail::new(&actor.tenant, Some(actor.user)), _slot: slot })
    }

    pub async fn commit(self) -> Result<()> {
        Ok(self.txn.commit().await?)
    }

    pub fn tenant(&self) -> &str {
        &self.actor.tenant
    }

    async fn audit(&mut self, entity: &str, id: Uuid, rev: RevType, data: serde_json::Value) -> Result<()> {
        Ok(self.trail.record(&self.txn, entity, id, rev, data).await?)
    }
}

/// What a resource is made of; each register implements it
pub trait Resource: Send + Sync + 'static {
    type Entity: EntityTrait<Model = Self::Model, ActiveModel = Self::Active>;
    type Model: ModelTrait<Entity = Self::Entity> + FromQueryResult + IntoActiveModel<Self::Active> + Clone + Send + Sync;
    type Active: ActiveModelTrait<Entity = Self::Entity> + ActiveModelBehavior + TryIntoModel<Self::Model> + Send + Sync;
    /// The body of POST and PUT (its rules checked before the permission)
    type Body: DeserializeOwned + validator::Validate + utoipa::ToSchema + Send + Sync + 'static;
    /// The record as answered, and as the history keeps it (with its children)
    type View: Serialize + utoipa::ToSchema + Send + Sync + 'static;

    /// The type in the history (`audit_record.entity_type`)
    const ENTITY: &'static str;
    /// The prefix of the permissions: `colors` → `colors.read`, `colors.create`, ...
    const PERMISSION: &'static str;
    /// For modules without `.trash` in the catalog (roles use `roles.delete`)
    const TRASH_PERMISSION: Option<&'static str> = None;
    /// One permission for every action, the trash too (`stock.transfer`)
    const GUARD: Option<&'static str> = None;
    /// The fields the filters and the sort may name, besides the id and the stamps
    const COLUMNS: &'static [Column];
    /// The columns of `?q=`
    const SEARCH: &'static [&'static str] = &[];
    /// A write changes what the memberships may do (the roles)
    const CHANGES_ACCESS: bool = false;

    /// Query parameters of the resource's own (`lowStock`), which `filter` reads
    const EXTRA: &'static [&'static str] = &[];

    /// The record without its children
    fn view(model: &Self::Model) -> Self::View;

    /// The view as the caller sees it, unlike the history: the fields the caller may not read
    /// hidden, the URLs of the images
    fn show(_view: &mut Self::View, _actor: &Actor) {}

    /// The condition of the parameters of `EXTRA`
    fn filter(_params: &[(String, String)]) -> Result<Condition> {
        Ok(Condition::all())
    }

    /// What the setters did to the body before its rules (upper case, a CNPJ without
    /// punctuation)
    fn normalize(_body: &mut Self::Body) {}

    /// The fields of the body over the record; on a PUT, `existing` is the stored one, whose
    /// fields kept by the API (read only) stay
    fn fill(body: &Self::Body, active: &mut Self::Active, existing: Option<&Self::Model>);

    /// The rules that need the database, in the transaction, before the write
    fn validate<'a>(_tx: &'a mut Tx<'_>, _body: &'a mut Self::Body, _existing: Option<&'a Self::Model>)
        -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// After a create or a restore, in the transaction
    fn after_create<'a>(_tx: &'a mut Tx<'_>, _model: &'a Self::Model) -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The blocks of a delete (409 cannot_delete), and what goes with the record
    fn before_delete<'a>(_tx: &'a mut Tx<'_>, _model: &'a Self::Model) -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The children of the views (`sync_children` writes them)
    fn load_children<'a>(_txn: &'a DatabaseTransaction, _tenant: &'a str, _views: &'a mut [Self::View])
        -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The children of the body over the stored ones of the parent
    fn write_children<'a>(_tx: &'a mut Tx<'_>, _parent: Uuid, _body: &'a Self::Body) -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The columns of the user a caller who may not see every record is limited to (the
    /// seller of a sale): the list has only the records with the caller in one of them, and
    /// the others are 404
    fn owner(_actor: &Actor) -> Option<&'static [&'static str]> {
        None
    }

    /// What the answers carry besides the record (not its history): read in the transaction
    fn decorate<'a>(_txn: &'a DatabaseTransaction, _actor: &'a Actor, _views: &'a mut [Self::View])
        -> impl Future<Output = Result<()>> + Send + 'a {
        async { Ok(()) }
    }

    /// The id of a record about to be created, before its rules
    fn identify(_body: &mut Self::Body, _id: Uuid) {}

    /// What a restore keeps of the deleted record that a body does not carry (the number and
    /// the status of a document)
    fn restore(_body: &mut Self::Body, _snapshot: &serde_json::Value) {}

    fn action(action: &str) -> String {
        match Self::GUARD {
            Some(guard) => guard.to_string(),
            None => format!("{}.{action}", Self::PERMISSION),
        }
    }

    fn trash_permission() -> String {
        match (Self::GUARD, Self::TRASH_PERMISSION) {
            (None, Some(trash)) => trash.to_string(),
            _ => Self::action("trash"),
        }
    }
}

pub fn column<E: EntityTrait>(name: &str) -> E::Column {
    E::Column::from_str(name).ok().unwrap_or_else(|| panic!("{} has no column {name}", E::default().table_name()))
}

fn of_company<E: EntityTrait>(tenant: &str) -> Select<E> {
    E::find().filter(column::<E>("tenant_id").eq(tenant))
}

fn json<T: Serialize>(value: &T) -> Result<serde_json::Value> {
    serde_json::to_value(value).map_err(|e| Error::Db(sea_orm::DbErr::Custom(e.to_string())))
}

fn id_of<M: ModelTrait>(model: &M) -> Uuid {
    match model.get(column::<M::Entity>("id")) {
        Value::Uuid(Some(id)) => id,
        _ => Uuid::nil(),
    }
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
    let mut select = of_company::<R::Entity>(tenant).filter(column::<R::Entity>("id").eq(id));
    if lock {
        select = select.lock_exclusive();
    }
    Ok(select.one(db).await?)
}

/// 404 when the record is another user's and the caller sees only their own
pub fn visible<R: Resource>(actor: &Actor, model: &R::Model) -> Result<()> {
    match R::owner(actor) {
        Some(names) if !names.iter().any(|n| model.get(column::<R::Entity>(n)) == Value::Uuid(Some(actor.user))) => Err(Error::NotFound),
        _ => Ok(()),
    }
}

/// The record, when the caller may see it
pub async fn find_visible<R: Resource>(db: &impl ConnectionTrait, actor: &Actor, id: Uuid, lock: bool) -> Result<Option<R::Model>> {
    match find::<R>(db, &actor.tenant, id, lock).await? {
        Some(m) => visible::<R>(actor, &m).map(|_| Some(m)),
        None => Ok(None),
    }
}

pub async fn exists<R: Resource>(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<bool> {
    Ok(of_company::<R::Entity>(tenant).filter(column::<R::Entity>("id").eq(id)).count(db).await? > 0)
}

/// The records as answered, with their children
pub async fn present<R: Resource>(txn: &DatabaseTransaction, tenant: &str, models: &[R::Model]) -> Result<Vec<R::View>> {
    let mut views: Vec<R::View> = models.iter().map(R::view).collect();
    R::load_children(txn, tenant, &mut views).await?;
    Ok(views)
}

async fn present_one<R: Resource>(txn: &DatabaseTransaction, tenant: &str, model: &R::Model) -> Result<R::View> {
    present::<R>(txn, tenant, std::slice::from_ref(model)).await?.pop().ok_or(Error::NotFound)
}

pub(crate) fn stamp<A: ActiveModelTrait>(active: &mut A, created: bool, actor: &Actor) {
    let c = column::<A::Entity>;
    let now: Value = Some(clock::now()).into();
    let by: Value = Some(actor.user).into();
    if created {
        active.set(c("created_at"), now.clone());
        active.set(c("created_by"), by.clone());
    }
    active.set(c("updated_at"), now);
    active.set(c("updated_by"), by);
}

/// Adds the record with the id (its children, its history); answers it
pub async fn insert<R: Resource>(tx: &mut Tx<'_>, id: Uuid, body: &R::Body) -> Result<R::Model> {
    let mut active = <R::Active as ActiveModelTrait>::default();
    R::fill(body, &mut active, None);
    active.set(column::<R::Entity>("tenant_id"), tx.tenant().to_string().into());
    active.set(column::<R::Entity>("id"), id.into());
    stamp(&mut active, true, tx.actor);
    let model = active.clone().try_into_model()?;
    R::Entity::insert(active).exec_without_returning(&tx.txn).await?;
    R::write_children(tx, id, body).await?;
    let snapshot = json(&present_one::<R>(&tx.txn, tx.tenant(), &model).await?)?;
    tx.audit(R::ENTITY, id, RevType::Create, snapshot).await?;
    Ok(model)
}

/// The stored record changed by `change`: an update of the row only when a field changed,
/// and of the history only when the record (with its children) changed
pub async fn modify<R: Resource>(tx: &mut Tx<'_>, existing: &R::Model, change: impl FnOnce(&mut R::Active),
    body: Option<&R::Body>) -> Result<R::Model> {
    let id = id_of(existing);
    let before = json(&present_one::<R>(&tx.txn, tx.tenant(), existing).await?)?;
    let mut active = existing.clone().into_active_model();
    change(&mut active);
    if let Some(body) = body {
        R::write_children(tx, id, body).await?;
    }
    finish::<R>(tx, existing, before, active).await
}

/// Writes the changed record (when a column changed) and its history (when the record with
/// its children changed since `before`)
async fn finish<R: Resource>(tx: &mut Tx<'_>, existing: &R::Model, before: serde_json::Value, mut active: R::Active) -> Result<R::Model> {
    let model = active.clone().try_into_model()?;
    if changed::<R>(&model, existing) {
        stamp(&mut active, false, tx.actor);
        R::Entity::update(active).exec(&tx.txn).await?;
    }
    let after = json(&present_one::<R>(&tx.txn, tx.tenant(), &model).await?)?;
    if after != before {
        tx.audit(R::ENTITY, id_of(existing), RevType::Update, after).await?;
    }
    Ok(model)
}

/// An action on a document (complete, cancel): the permission, the document locked, `work`
/// changing it (and its children) in the transaction; answers it as changed
pub async fn act<R: Resource>(db: &DatabaseConnection, actor: &Actor, permission: &str, id: Uuid,
    work: impl AsyncFnOnce(&mut Tx<'_>, &R::Model) -> Result<R::Active>) -> Result<R::View> {
    actor.require(permission)?;
    let mut tx = Tx::begin(db, actor).await?;
    let existing = find_visible::<R>(&tx.txn, actor, id, true).await?.ok_or(Error::NotFound)?;
    let model = edit::<R>(&mut tx, &existing, work).await?;
    let view = answer::<R>(&tx, &model).await?;
    tx.commit().await?;
    Ok(view)
}

/// The stored record (locked by the caller) changed by `work`, which may change its children
/// too, in the transaction: written with its history as `modify` does
pub async fn edit<R: Resource>(tx: &mut Tx<'_>, existing: &R::Model,
    work: impl AsyncFnOnce(&mut Tx<'_>, &R::Model) -> Result<R::Active>) -> Result<R::Model> {
    let before = json(&present_one::<R>(&tx.txn, tx.tenant(), existing).await?)?;
    let active = work(tx, existing).await?;
    finish::<R>(tx, existing, before, active).await
}

/// The next number of the sequence of the company and its code: (1, "TRF-000001")
pub async fn next_number(tx: &Tx<'_>, key: &str) -> Result<(i64, String)> {
    let row = tx.txn.query_one_raw(sea_orm::Statement::from_sql_and_values(sea_orm::DbBackend::Postgres,
        "update document_sequence set next_value = next_value + 1 where tenant_id = $1 and key = $2 \
         returning next_value - 1, prefix, padding",
        [tx.tenant().into(), key.into()])).await?
        .ok_or_else(|| Error::Internal(format!("no document sequence {key}")))?;
    let number: i64 = row.try_get_by_index(0)?;
    let prefix: String = row.try_get_by_index(1)?;
    let padding: i16 = row.try_get_by_index(2)?;
    Ok((number, format!("{prefix}{number:0width$}", width = padding.max(0) as usize)))
}

/// 409 invalid_status of an action not allowed in the status
pub fn invalid_status(status: &str, action: &str) -> Error {
    Error::Conflict("invalid_status", format!("Não é possível {action} um documento em {status}."))
}

/// 409 unless the stored document is in one of the statuses that may be changed
pub fn require_editable(status: &str, editable: &[&str]) -> Result<()> {
    if editable.contains(&status) {
        return Ok(());
    }
    Err(Error::Conflict("invalid_status", format!("Um documento em {status} não pode ser alterado nem excluído.")))
}

/// Whether a column (besides the stamps) changed: a field hidden from the view (an image)
/// is written too
fn changed<R: Resource>(model: &R::Model, existing: &R::Model) -> bool {
    use sea_orm::Iterable;
    <R::Entity as EntityTrait>::Column::iter().any(|c| model.get(c) != existing.get(c))
}

/// The views as the caller sees them
pub fn shown<R: Resource>(actor: &Actor, mut views: Vec<R::View>) -> Vec<R::View> {
    for v in &mut views {
        R::show(v, actor);
    }
    views
}

fn shown_one<R: Resource>(actor: &Actor, mut view: R::View) -> R::View {
    R::show(&mut view, actor);
    view
}

/// Replaces the image of a record (`image_path`; none removes it), in `{tenant}/{folder}/{id}`:
/// the file is uploaded before the transaction and the old one deleted after it
pub async fn replace_image<R: Resource>(db: &DatabaseConnection, actor: &Actor, folder: &str, id: Uuid, data: Option<Vec<u8>>) -> Result<()> {
    actor.require(&R::action("update"))?;
    if !read(db, &actor.tenant, async |txn| exists::<R>(txn, &actor.tenant, id).await).await? {
        return Err(Error::NotFound);
    }
    let field = column::<R::Entity>("image_path");
    actor.images.replace(&format!("{}/{folder}/{id}", actor.tenant), data, async |key: Option<String>| {
        let mut tx = Tx::begin(db, actor).await?;
        let existing = find::<R>(&tx.txn, &actor.tenant, id, true).await?.ok_or(Error::NotFound)?;
        let previous = match existing.get(field) {
            Value::String(Some(p)) => Some(p.to_string()),
            _ => None,
        };
        modify::<R>(&mut tx, &existing, |a| a.set(field, key.clone().into()), None).await?;
        tx.commit().await?;
        Ok((previous, ()))
    })
    .await
}

/// Deletes the record after its `before_delete` (its children go with it, by the hook or the
/// cascade) with its history
pub async fn remove<R: Resource>(tx: &mut Tx<'_>, model: &R::Model) -> Result<()> {
    R::before_delete(tx, model).await?;
    delete_row::<R>(tx, model).await
}

/// Deletes the record without its hook (what goes with another record), with its history
pub async fn delete_row<R: Resource>(tx: &mut Tx<'_>, model: &R::Model) -> Result<()> {
    let id = id_of(model);
    let snapshot = json(&present_one::<R>(&tx.txn, tx.tenant(), model).await?)?;
    R::Entity::delete_many()
        .filter(column::<R::Entity>("tenant_id").eq(tx.tenant()))
        .filter(column::<R::Entity>("id").eq(id))
        .exec(&tx.txn)
        .await?;
    tx.audit(R::ENTITY, id, RevType::Delete, snapshot).await
}

/// A read in the company (a transaction, for the setting of the row level security)
/// A read of the company: the transaction is dropped, not committed (`tenant::read`)
async fn read<T>(db: &DatabaseConnection, tenant: &str, work: impl AsyncFnOnce(&DatabaseTransaction) -> Result<T>) -> Result<T> {
    let txn = tenant::read(db, tenant).await?;
    work(&txn).await
}

/// A page of the records that pass the filters of the parameters, and how many pass
pub async fn list<R: Resource>(db: &DatabaseConnection, actor: &Actor, params: &[(String, String)]) -> Result<(Vec<R::View>, u64, u64, u64)> {
    actor.require(&R::action("read"))?;
    let (page, size) = filters::paging(params)?;
    let columns: Vec<Column> = STANDARD.iter().chain(R::COLUMNS).copied().collect();
    let mut condition = filters::conditions(&columns, params, R::EXTRA, R::SEARCH)?.add(R::filter(params)?);
    if let Some(names) = R::owner(actor) {
        condition = condition.add(names.iter().fold(Condition::any(), |any, n| any.add(column::<R::Entity>(n).eq(actor.user))));
    }
    let order = filters::order(&columns, params)?;
    read(db, &actor.tenant, async |txn| {
        let select = of_company::<R::Entity>(&actor.tenant).filter(condition);
        let total = select.clone().count(txn).await?;
        let mut sorted = select;
        for (expr, o) in order {
            sorted = sorted.order_by(expr, o);
        }
        let models = sorted.offset(page * size).limit(size).all(txn).await?;
        let mut views = shown::<R>(actor, present::<R>(txn, &actor.tenant, &models).await?);
        R::decorate(txn, actor, &mut views).await?;
        Ok((views, total, page, size))
    })
    .await
}

/// How many records there are, without filters
pub async fn count<R: Resource>(db: &DatabaseConnection, actor: &Actor) -> Result<u64> {
    actor.require(&R::action("read"))?;
    read(db, &actor.tenant, async |txn| Ok(of_company::<R::Entity>(&actor.tenant).count(txn).await?)).await
}

pub async fn one<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<R::View> {
    actor.require(&R::action("read"))?;
    read(db, &actor.tenant, async |txn| {
        let model = find_visible::<R>(txn, actor, id, false).await?.ok_or(Error::NotFound)?;
        let mut view = shown_one::<R>(actor, present_one::<R>(txn, &actor.tenant, &model).await?);
        R::decorate(txn, actor, std::slice::from_mut(&mut view)).await?;
        Ok(view)
    })
    .await
}

/// The record as the caller of the transaction sees it
pub async fn answer<R: Resource>(tx: &Tx<'_>, model: &R::Model) -> Result<R::View> {
    let mut view = shown_one::<R>(tx.actor, present_one::<R>(&tx.txn, tx.tenant(), model).await?);
    R::decorate(&tx.txn, tx.actor, std::slice::from_mut(&mut view)).await?;
    Ok(view)
}

pub async fn create<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Option<Uuid>, mut body: R::Body) -> Result<(Uuid, R::View)> {
    actor.require(&R::action("create"))?;
    let id = id.unwrap_or_else(Uuid::now_v7);
    let mut tx = Tx::begin(db, actor).await?;
    R::identify(&mut body, id);
    R::validate(&mut tx, &mut body, None).await?;
    let model = insert::<R>(&mut tx, id, &body).await?;
    R::after_create(&mut tx, &model).await?;
    let view = answer::<R>(&tx, &model).await?;
    tx.commit().await?;
    Ok((id, view))
}

/// Replaces the record of the id, or creates it with the id: `Some` view when created
pub async fn put<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid, mut body: R::Body) -> Result<Option<R::View>> {
    let mut tx = Tx::begin(db, actor).await?;
    let created = match find_visible::<R>(&tx.txn, actor, id, true).await? {
        None => {
            actor.require(&R::action("create"))?;
            R::identify(&mut body, id);
            R::validate(&mut tx, &mut body, None).await?;
            let model = insert::<R>(&mut tx, id, &body).await?;
            R::after_create(&mut tx, &model).await?;
            Some(answer::<R>(&tx, &model).await?)
        }
        Some(existing) => {
            actor.require(&R::action("update"))?;
            R::validate(&mut tx, &mut body, Some(&existing)).await?;
            modify::<R>(&mut tx, &existing, |a| R::fill(&body, a, Some(&existing)), Some(&body)).await?;
            None
        }
    };
    tx.commit().await?;
    Ok(created)
}

pub async fn delete<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<()> {
    actor.require(&R::action("delete"))?;
    let mut tx = Tx::begin(db, actor).await?;
    let model = find_visible::<R>(&tx.txn, actor, id, true).await?.ok_or(Error::NotFound)?;
    remove::<R>(&mut tx, &model).await?;
    tx.commit().await
}

/// The history of the record, the oldest first: `[]` for a record without one (the seed),
/// 404 for an id that never was in the company
pub async fn revisions<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<Vec<Revision<serde_json::Value>>> {
    actor.require(&R::action("audit"))?;
    read(db, &actor.tenant, async |txn| {
        let rows = audit::revisions(txn, &actor.tenant, R::ENTITY, id).await?;
        if rows.is_empty() && !exists::<R>(txn, &actor.tenant, id).await? {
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

/// The record again with its id (and its children), as it was deleted: 409 without a body
/// when it exists
pub async fn restore<R: Resource>(db: &DatabaseConnection, actor: &Actor, id: Uuid) -> Result<R::View> {
    actor.require(&R::trash_permission())?;
    let mut tx = Tx::begin(db, actor).await?;
    if exists::<R>(&tx.txn, &actor.tenant, id).await? {
        return Err(Error::Conflicted);
    }
    let data = audit::deleted_snapshot(&tx.txn, &actor.tenant, R::ENTITY, id).await?.ok_or(Error::NotFound)?;
    let mut body: R::Body = serde_json::from_value(data.clone()).map_err(|_| Error::NotFound)?;
    R::restore(&mut body, &data);
    R::identify(&mut body, id);
    R::validate(&mut tx, &mut body, None).await?;
    let model = insert::<R>(&mut tx, id, &body).await?;
    R::after_create(&mut tx, &model).await?;
    let view = answer::<R>(&tx, &model).await?;
    tx.commit().await?;
    Ok(view)
}

/// A collection edited with its parent (the models of a brand), in the body and the view
pub trait Child: Send + Sync + 'static {
    type Entity: EntityTrait<Model = Self::Model, ActiveModel = Self::Active>;
    type Model: ModelTrait<Entity = Self::Entity> + FromQueryResult + IntoActiveModel<Self::Active> + Clone + Send + Sync;
    type Active: ActiveModelTrait<Entity = Self::Entity> + ActiveModelBehavior + TryIntoModel<Self::Model> + Send + Sync;
    type Body: Send + Sync;
    type View: Serialize + Send + Sync;

    /// The column of the parent's id
    const PARENT: &'static str;

    fn id(body: &Self::Body) -> Option<Uuid>;
    fn fill(body: &Self::Body, active: &mut Self::Active);
    fn view(model: &Self::Model) -> Self::View;
}

/// The children of the parents, each list by id
pub async fn children_of<C: Child>(db: &impl ConnectionTrait, tenant: &str, parents: &[Uuid]) -> Result<HashMap<Uuid, Vec<C::View>>> {
    let parent = column::<C::Entity>(C::PARENT);
    let rows = of_company::<C::Entity>(tenant)
        .filter(parent.is_in(parents.to_vec()))
        .order_by_asc(column::<C::Entity>("id"))
        .all(db)
        .await?;
    let mut by: HashMap<Uuid, Vec<C::View>> = HashMap::new();
    for row in rows {
        if let Value::Uuid(Some(p)) = row.get(parent) {
            by.entry(p).or_default().push(C::view(&row));
        }
    }
    Ok(by)
}

/// The rows of the body over the stored children of the parent: the ones that left are
/// deleted, the changed ones updated, the new ones (without a stored id) inserted
pub async fn sync_children<C: Child>(tx: &mut Tx<'_>, parent: Uuid, rows: &[C::Body]) -> Result<()> {
    let parent_column = column::<C::Entity>(C::PARENT);
    let id = column::<C::Entity>("id");
    let stored = of_company::<C::Entity>(tx.tenant()).filter(parent_column.eq(parent)).all(&tx.txn).await?;
    let kept: Vec<Uuid> = rows.iter().filter_map(C::id).collect();
    let removed: Vec<Uuid> = stored.iter().map(id_of).filter(|s| !kept.contains(s)).collect();
    if !removed.is_empty() {
        C::Entity::delete_many()
            .filter(column::<C::Entity>("tenant_id").eq(tx.tenant()))
            .filter(id.is_in(removed))
            .exec(&tx.txn)
            .await?;
    }
    let mut fresh = Vec::new();
    for row in rows {
        match C::id(row).and_then(|i| stored.iter().find(|s| id_of(*s) == i)) {
            None => fresh.push(row),
            Some(existing) => {
                let mut active = existing.clone().into_active_model();
                C::fill(row, &mut active);
                let model = active.clone().try_into_model()?;
                if json(&C::view(&model))? != json(&C::view(existing))? {
                    stamp(&mut active, false, tx.actor);
                    C::Entity::update(active).exec(&tx.txn).await?;
                }
            }
        }
    }
    for row in fresh {
        let mut active = <C::Active as ActiveModelTrait>::default();
        C::fill(row, &mut active);
        active.set(column::<C::Entity>("tenant_id"), tx.tenant().to_string().into());
        active.set(id, C::id(row).unwrap_or_else(Uuid::now_v7).into());
        active.set(parent_column, parent.into());
        stamp(&mut active, true, tx.actor);
        C::Entity::insert(active).exec_without_returning(&tx.txn).await?;
    }
    Ok(())
}
