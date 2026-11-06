//! The CRUD of a record of the company (CustomBaseResource), with the endpoints of the Java
//! API: GET /, GET /count, GET /{id}, POST /, PUT /{id} (upsert), DELETE /{id},
//! GET /{id}/revisions, GET /trash and POST /{id}/restore.
//!
//! Every endpoint checks a permission (04 §1): {p}.read for the reads, {p}.create,
//! {p}.update and {p}.delete for the writes (a PUT that creates needs .create), {p}.trash for
//! the trash and the restore, and {p}.audit for the revisions. The body is checked before the
//! permission, as Bean Validation runs first in the Java API.
//!
//! Writes run in their own transaction; a constraint violation answers 409 without a body,
//! and after_write runs once the change is committed. Children (the items of a document) are
//! kept with their record: a PUT updates those with an id, creates those without one and
//! deletes those missing.

use sea_orm::sea_query::{
    Alias, Asterisk, Expr, ExprTrait, LockType, Order, Query, SelectStatement,
};
use sea_orm::{ConnectionTrait, DbErr, QueryResult};

use super::db::{Conditions, DbConn, col, table};
use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post};
use serde_json::{Map, Value, json};
use uuid::Uuid;

use super::access::Caller;
use super::audit::{self, RevType, Tx};
use super::filters::{self, Column};
use super::http::{self, JsonBody, Origin};
use super::ids;
use super::model::{Child, ChildRecord, Field, Kind, Mode, Record, Val, decode, value};
use super::problem::{ApiError, ApiResult, Errors, Problem};
use crate::state::AppState;

/// What a resource adds to the generic CRUD
#[async_trait]
pub trait Hooks: Send + Sync {
    /// Before a create (existing None) or an update, in the transaction; refuse with a Problem
    async fn validate(
        &self,
        _tx: &mut Tx,
        _caller: &Caller,
        _record: &mut Record,
        _existing: Option<&Record>,
    ) -> ApiResult<()> {
        Ok(())
    }

    /// Rules of the body the fields cannot say (the items of a JSON list), checked with them
    /// before the permission
    fn check(&self, _record: &Record, _errors: &mut Errors) {}

    /// Inside the transaction, right after a record is created or restored
    async fn after_create(&self, _tx: &mut Tx, _record: &Record) -> ApiResult<()> {
        Ok(())
    }

    async fn before_delete(&self, _tx: &mut Tx, _record: &Record) -> ApiResult<()> {
        Ok(())
    }

    /// After any committed write (create, update, delete, restore)
    fn after_write(&self, _state: &AppState) {}

    /// On every record answered: the URLs of its images, what the caller may not see
    async fn present(
        &self,
        _state: &AppState,
        _caller: &Caller,
        _record: &Record,
        _view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        Ok(())
    }

    /// The fields of the users a record belongs to, when the caller sees only those of theirs
    /// (a seller's sales, a technician's orders): the others are left out of the list and
    /// answer 404
    async fn owner(
        &self,
        _state: &AppState,
        _caller: &Caller,
    ) -> ApiResult<Option<&'static [&'static str]>> {
        Ok(None)
    }

    /// Conditions of the list from parameters the generic filters do not know (Spec.extra)
    fn filter(&self, _origin: &Origin, _query: &mut Conditions) -> Result<(), Problem> {
        Ok(())
    }
}

pub struct NoHooks;

impl Hooks for NoHooks {}

/// A record of the company and its endpoints
pub struct Spec {
    /// The type in the history (audit_record.entity_type) and the tag of the OpenAPI document
    pub entity: &'static str,
    pub table: &'static str,
    /// The base of the permissions: brands -> brands.read, ...
    pub permission: &'static str,
    /// The permission of the trash and the restore, for catalogs without a .trash one
    pub trash_permission: Option<&'static str>,
    /// One permission for every action, the trash too (documents guarded by stock.transfer)
    pub guard: Option<&'static str>,
    pub fields: &'static [Field],
    pub children: &'static [Child],
    /// The fields ?q= searches (any of them containing the text), by JSON name
    pub search: &'static [&'static str],
    /// Parameters of Hooks::filter, skipped by the generic filters
    pub extra: &'static [&'static str],
    pub hooks: &'static dyn Hooks,
}

impl std::fmt::Debug for Spec {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.write_str(self.entity)
    }
}

const STAMPS: [(&str, &str, Kind); 4] = [
    ("createdAt", "created_at", Kind::Instant),
    ("createdBy", "created_by", Kind::Uuid),
    ("updatedAt", "updated_at", Kind::Instant),
    ("updatedBy", "updated_by", Kind::Uuid),
];

impl Spec {
    pub fn action(&self, action: &str) -> String {
        match self.guard {
            Some(guard) => guard.to_string(),
            None => format!("{}.{action}", self.permission),
        }
    }

    fn trash(&self) -> String {
        self.trash_permission
            .filter(|_| self.guard.is_none())
            .map(str::to_string)
            .unwrap_or_else(|| self.action("trash"))
    }

    /// The columns of the filters and the sort: the id, the fields and the audit columns
    pub fn columns(&self) -> Vec<Column> {
        let mut columns = vec![Column::new("id", "id", Kind::Uuid, false)];
        columns.extend(
            self.fields
                .iter()
                .map(|f| Column::new(f.name, f.column, f.kind, !f.required_value)),
        );
        columns.extend(
            STAMPS
                .iter()
                .map(|(name, column, kind)| Column::new(name, column, *kind, true)),
        );
        columns
    }

    /// The select of the id and the fields, from the table
    pub fn select(&self) -> SelectStatement {
        let mut query = Query::select();
        query
            .column(Alias::new("id"))
            .columns(self.fields.iter().map(|f| Alias::new(f.column)))
            .from(table(self.table));
        query
    }
}

/// The records of the company that build selects (and_where, order_by, limit, lock), with
/// their children
pub async fn records(
    conn: &DbConn,
    spec: &'static Spec,
    build: impl FnOnce(&mut SelectStatement),
) -> ApiResult<Vec<Record>> {
    let mut query = spec.select();
    build(&mut query);
    let rows = conn.query_all(&query).await?;
    let mut records = rows
        .iter()
        .map(|row| row_record(spec, row))
        .collect::<Result<Vec<_>, _>>()?;
    load_children(conn, &mut records).await?;
    Ok(records)
}

/// Replaces (or with None removes) the image of a record, kept in its hidden field: the
/// files in {companyId}/{folder}/{id}, the change in the history
pub async fn replace_image(
    state: &AppState,
    caller: &Caller,
    spec: &'static Spec,
    field: &'static str,
    folder: &str,
    id: Uuid,
    bytes: Option<Vec<u8>>,
) -> ApiResult<()> {
    let tenant = company(caller)?;
    if !exists(&*state.db.read(&tenant).await?, spec, id).await? {
        return Err(Problem::not_found().into());
    }
    let (swap_state, user) = (state.clone(), caller.user_id);
    state
        .images
        .replace(
            &format!("{tenant}/{folder}/{id}"),
            bytes,
            |key| async move {
                let mut tx = Tx::begin(&swap_state, &tenant, user).await?;
                let existing = find(tx.db(), spec, id, true)
                    .await?
                    .ok_or_else(Problem::not_found)?;
                let previous = existing.text(field).map(str::to_string);
                let mut record = existing.clone();
                record.set(field, key.map(Val::Text).unwrap_or(Val::Null));
                write(&mut tx, &existing, &mut record).await?;
                tx.commit().await?;
                Ok(previous)
            },
        )
        .await
}

fn row_record(spec: &'static Spec, row: &QueryResult) -> Result<Record, DbErr> {
    let mut record = Record::empty(spec);
    record.id = Some(row.try_get_by_index(0)?);
    for (i, field) in spec.fields.iter().enumerate() {
        record.values[i] = decode(row, i + 1, field.kind)?;
    }
    Ok(record)
}

/// The record of the company with this id, with its children; lock holds it until the commit
pub async fn find(
    conn: &DbConn,
    spec: &'static Spec,
    id: Uuid,
    lock: bool,
) -> ApiResult<Option<Record>> {
    let mut query = spec.select();
    query.and_where(col("id").eq(id));
    if lock {
        query.lock(LockType::Update);
    }
    let Some(row) = conn.query_one(&query).await? else {
        return Ok(None);
    };
    let mut records = vec![row_record(spec, &row)?];
    load_children(conn, &mut records).await?;
    Ok(records.pop())
}

pub async fn exists(conn: &DbConn, spec: &Spec, id: Uuid) -> ApiResult<bool> {
    let inner = Query::select()
        .expr(Expr::val(1))
        .from(table(spec.table))
        .and_where(col("id").eq(id))
        .to_owned();
    let query = Query::select().expr(Expr::exists(inner)).to_owned();
    let row = conn.query_one(&query).await?;
    Ok(row
        .map(|r| r.try_get_by_index(0))
        .transpose()?
        .unwrap_or(false))
}

/// The children of the records, in the order of their Child (the @OrderBy of the Java API)
pub async fn load_children(conn: &DbConn, records: &mut [Record]) -> ApiResult<()> {
    let Some(spec) = records.first().map(|r| r.spec) else {
        return Ok(());
    };
    let ids: Vec<Uuid> = records.iter().map(Record::id).collect();
    for (c, child) in spec.children.iter().enumerate() {
        let mut query = Query::select();
        query
            .column(Alias::new("id"))
            .column(Alias::new(child.parent_column))
            .columns(child.fields.iter().map(|f| Alias::new(f.column)))
            .from(table(child.table))
            .and_where(col(child.parent_column).is_in(ids.clone()));
        for column in child.order.split(',') {
            query.order_by(Alias::new(column.trim()), Order::Asc);
        }
        let rows = conn.query_all(&query).await?;
        for row in rows {
            let parent: Uuid = row.try_get_by_index(1)?;
            let mut values = Vec::with_capacity(child.fields.len());
            for (i, field) in child.fields.iter().enumerate() {
                values.push(decode(&row, i + 2, field.kind)?);
            }
            if let Some(record) = records.iter_mut().find(|r| r.id == Some(parent)) {
                record.children[c].push(ChildRecord {
                    id: Some(row.try_get_by_index(0)?),
                    values,
                });
            }
        }
    }
    Ok(())
}

/// The insert of a row: the id, the extra columns (a parent), the stamps and the fields
async fn insert_row(
    tx: &Tx,
    name: &str,
    extra: &[(&str, sea_orm::Value)],
    id: Uuid,
    fields: &[Field],
    values: &[Val],
) -> ApiResult<()> {
    let mut columns = vec![Alias::new("id")];
    let mut row: Vec<Expr> = vec![Expr::val(id)];
    for (column, value) in extra {
        columns.push(Alias::new(*column));
        row.push(Expr::val(value.clone()));
    }
    for column in ["created_at", "created_by", "updated_at", "updated_by"] {
        columns.push(Alias::new(column));
    }
    row.extend([
        Expr::val(tx.now),
        Expr::val(tx.actor),
        Expr::val(tx.now),
        Expr::val(tx.actor),
    ]);
    for (field, value) in fields.iter().zip(values) {
        columns.push(Alias::new(field.column));
        row.push(Expr::val(self::value(field.kind, value)));
    }
    let query = Query::insert()
        .into_table(table(name))
        .columns(columns)
        .values_panic(row)
        .to_owned();
    tx.db().execute(&query).await?;
    Ok(())
}

/// Adds the record and its children (new ids for those without one) and records the create
pub async fn insert(tx: &mut Tx, record: &mut Record) -> ApiResult<()> {
    let spec = record.spec;
    let id = *record.id.get_or_insert_with(ids::new_id);
    insert_row(tx, spec.table, &[], id, spec.fields, &record.values).await?;
    for (c, child) in spec.children.iter().enumerate() {
        for row in record.children[c].iter_mut() {
            insert_child(tx, child, id, row).await?;
        }
    }
    let snapshot = record.snapshot();
    tx.audit(spec.entity, id, RevType::Create, snapshot).await
}

async fn insert_child(
    tx: &mut Tx,
    child: &Child,
    parent: Uuid,
    row: &mut ChildRecord,
) -> ApiResult<()> {
    let id = *row.id.get_or_insert_with(ids::new_id);
    let extra = [(child.parent_column, parent.into())];
    insert_row(tx, child.table, &extra, id, child.fields, &row.values).await
}

/// The update of the row with this id: the stamps and every field
async fn update_row(
    tx: &Tx,
    name: &str,
    id: Uuid,
    fields: &[Field],
    values: &[Val],
) -> ApiResult<()> {
    let mut query = Query::update();
    query
        .table(table(name))
        .value(Alias::new("updated_at"), tx.now)
        .value(Alias::new("updated_by"), tx.actor);
    for (field, value) in fields.iter().zip(values) {
        query.value(Alias::new(field.column), self::value(field.kind, value));
    }
    query.and_where(col("id").eq(id));
    tx.db().execute(&query).await?;
    Ok(())
}

/// Deletes the rows of the table where the column is the value (or one of the values)
async fn delete_rows(tx: &Tx, name: &str, condition: Expr) -> ApiResult<()> {
    let query = Query::delete()
        .from_table(table(name))
        .and_where(condition)
        .to_owned();
    tx.db().execute(&query).await?;
    Ok(())
}

/// The fields of the body over the stored record: the fields the API keeps (read only,
/// hidden, derived) stay as they are
pub fn keep(existing: &Record, record: &mut Record) {
    record.id = existing.id;
    for (i, field) in existing.spec.fields.iter().enumerate() {
        if field.mode != Mode::ReadWrite {
            record.values[i] = existing.values[i].clone();
        }
    }
    for (c, child) in existing.spec.children.iter().enumerate() {
        for row in record.children[c].iter_mut() {
            let Some(stored) = existing.children[c]
                .iter()
                .find(|s| s.id.is_some() && s.id == row.id)
            else {
                continue;
            };
            for (i, field) in child.fields.iter().enumerate() {
                if field.mode != Mode::ReadWrite {
                    row.values[i] = stored.values[i].clone();
                }
            }
        }
    }
}

/// Stores the record over existing (see keep), merging the children by id, and records
/// the update when an audited value changed
pub async fn update(tx: &mut Tx, existing: &Record, record: &mut Record) -> ApiResult<()> {
    keep(existing, record);
    write(tx, existing, record).await
}

/// Stores the record over existing as it is, the fields the API keeps too (an image path
/// set by its own endpoint), and records the update when an audited value changed
pub async fn write(tx: &mut Tx, existing: &Record, record: &mut Record) -> ApiResult<()> {
    let spec = record.spec;
    let id = existing.id();
    record.id = existing.id;
    if record.values != existing.values {
        update_row(tx, spec.table, id, spec.fields, &record.values).await?;
    }
    for (c, child) in spec.children.iter().enumerate() {
        // Deletes, then updates, then inserts: a row that leaves (or changes) frees its
        // unique values (a model name) before a new row takes them in the same PUT
        let stored = &existing.children[c];
        let kept: Vec<Uuid> = record.children[c].iter().filter_map(|r| r.id).collect();
        let removed: Vec<Uuid> = stored
            .iter()
            .filter_map(|s| s.id)
            .filter(|id| !kept.contains(id))
            .collect();
        if !removed.is_empty() {
            delete_rows(tx, child.table, col("id").is_in(removed)).await?;
        }
        let mut new_rows = Vec::new();
        for (n, row) in record.children[c].iter().enumerate() {
            match stored.iter().find(|s| s.id.is_some() && s.id == row.id) {
                Some(found) if found.values == row.values => {}
                Some(found) => {
                    update_row(
                        tx,
                        child.table,
                        found.id.unwrap_or_default(),
                        child.fields,
                        &row.values,
                    )
                    .await?;
                }
                None => new_rows.push(n),
            }
        }
        for n in new_rows {
            insert_child(tx, child, id, &mut record.children[c][n]).await?;
        }
    }
    let snapshot = record.snapshot();
    if snapshot != existing.snapshot() {
        tx.audit(spec.entity, id, RevType::Update, snapshot).await?;
    }
    Ok(())
}

/// Deletes the record (its children go with it) and records the delete with its snapshot
pub async fn delete(tx: &mut Tx, record: &Record) -> ApiResult<()> {
    let spec = record.spec;
    for child in spec.children {
        delete_rows(tx, child.table, col(child.parent_column).eq(record.id())).await?;
    }
    delete_rows(tx, spec.table, col("id").eq(record.id())).await?;
    tx.audit(spec.entity, record.id(), RevType::Delete, record.snapshot())
        .await
}

/// The record as answered
pub async fn present(state: &AppState, caller: &Caller, record: &Record) -> ApiResult<Value> {
    let mut view = record.view();
    record
        .spec
        .hooks
        .present(state, caller, record, &mut view)
        .await?;
    Ok(Value::Object(view))
}

/// The body as a record: 400 when it does not parse, 422 when a rule fails
pub fn read_body(spec: &'static Spec, body: JsonBody) -> ApiResult<Record> {
    let value = body.required("entity")?;
    let record = Record::from_body(spec, &value)?;
    let mut errors = Errors::new();
    record.check(&mut errors);
    spec.hooks.check(&record, &mut errors);
    errors.check()?;
    Ok(record)
}

fn company(caller: &Caller) -> ApiResult<String> {
    caller.company().map(str::to_string)
}

async fn list(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, &spec.action("read")).await?;
    let (page, size) = http::paging(&origin)?;
    let tenant = company(&caller)?;
    let columns = spec.columns();
    let search: Vec<&str> = spec
        .search
        .iter()
        .map(|name| {
            spec.fields
                .iter()
                .find(|f| f.name == *name)
                .map(|f| f.column)
                .unwrap_or(name)
        })
        .collect();
    let owner: Option<Vec<&str>> = spec.hooks.owner(&state, &caller).await?.map(|names| {
        names
            .iter()
            .map(|name| {
                spec.fields
                    .iter()
                    .find(|f| f.name == *name)
                    .map_or(*name, |f| f.column)
            })
            .collect()
    });
    let mut conditions = Conditions::new();
    if let Some(columns) = &owner {
        let any = columns
            .iter()
            .fold(sea_orm::sea_query::Condition::any(), |any, column| {
                any.add(col(column).eq(caller.user_id))
            });
        conditions.and(any);
    }
    filters::apply(
        &mut conditions,
        &columns,
        &origin.params,
        spec.extra,
        &search,
    )?;
    spec.hooks.filter(&origin, &mut conditions)?;
    let count = Query::select()
        .expr(Expr::col(Asterisk).count())
        .from(table(spec.table))
        .cond_where(conditions.condition())
        .to_owned();
    let mut select = spec.select();
    select.cond_where(conditions.condition());
    for (expr, order) in filters::order_by(&columns, &origin.params, "id")? {
        select.order_by_expr(expr, order);
    }
    select.limit(size as u64).offset((page * size) as u64);
    let conn = state.db.read(&tenant).await?;
    let total = total_of(&conn, &count).await?;
    let rows = conn.query_all(&select).await?;
    let mut records = rows
        .iter()
        .map(|row| row_record(spec, row))
        .collect::<Result<Vec<_>, _>>()?;
    load_children(&conn, &mut records).await?;
    drop(conn);
    let mut items = Vec::with_capacity(records.len());
    for record in &records {
        items.push(present(&state, &caller, record).await?);
    }
    Ok(http::page(&origin, items, page, size, total))
}

async fn count(spec: &'static Spec, state: AppState, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, &spec.action("read")).await?;
    let query = Query::select()
        .expr(Expr::col(Asterisk).count())
        .from(table(spec.table))
        .to_owned();
    let total = total_of(&*state.db.read(&company(&caller)?).await?, &query).await?;
    Ok(http::ok(json!(total)))
}

async fn one(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    id: String,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &spec.action("read")).await?;
    let conn = state.db.read(&company(&caller)?).await?;
    let record = find(&conn, spec, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    drop(conn);
    require_visible(&state, &caller, &record).await?;
    Ok(http::ok(present(&state, &caller, &record).await?))
}

/// 404 when the record belongs to another user and the caller sees only their own
pub async fn require_visible(state: &AppState, caller: &Caller, record: &Record) -> ApiResult<()> {
    if let Some(names) = record.spec.hooks.owner(state, caller).await?
        && !names
            .iter()
            .any(|name| record.uuid(name) == Some(caller.user_id))
    {
        return Err(Problem::not_found().into());
    }
    Ok(())
}

/// The record after a write, as answered
pub async fn answer(
    state: &AppState,
    caller: &Caller,
    spec: &'static Spec,
    id: Uuid,
) -> ApiResult<Value> {
    let conn = state.db.read(&company(caller)?).await?;
    let record = find(&conn, spec, id, false)
        .await?
        .ok_or_else(Problem::not_found)?;
    drop(conn);
    present(state, caller, &record).await
}

fn check_id(record: &Record) -> ApiResult<()> {
    match record.id {
        Some(id) if !ids::is_v7(&id) => {
            Err(Problem::bad_request(format!("JSON inválido: {}", ids::not_v7_message(&id))).into())
        }
        _ => Ok(()),
    }
}

async fn create(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    origin: Origin,
    body: JsonBody,
) -> ApiResult<Response> {
    let mut record = read_body(spec, body)?;
    check_id(&record)?;
    caller.require(&state, &spec.action("create")).await?;
    let mut tx = Tx::begin(&state, &company(&caller)?, caller.user_id).await?;
    spec.hooks
        .validate(&mut tx, &caller, &mut record, None)
        .await?;
    insert(&mut tx, &mut record).await?;
    spec.hooks.after_create(&mut tx, &record).await?;
    tx.commit().await?;
    spec.hooks.after_write(&state);
    let id = record.id();
    let location = format!("{}/{id}", origin.url().trim_end_matches('/'));
    Ok(http::created(
        answer(&state, &caller, spec, id).await?,
        &location,
    ))
}

async fn put(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    origin: Origin,
    id: String,
    body: JsonBody,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    if !ids::is_v7(&id) {
        return Err(Problem::bad_request(ids::not_v7_message(&id)).into());
    }
    let mut record = read_body(spec, body)?;
    record.id = Some(id);
    // Loaded before the transaction holds a connection; checked once it is known whether
    // the PUT updates or creates
    caller.access(&state).await?;
    let mut tx = Tx::begin(&state, &company(&caller)?, caller.user_id).await?;
    let created = match find(tx.db(), spec, id, true).await? {
        Some(existing) => {
            caller.require(&state, &spec.action("update")).await?;
            require_visible(&state, &caller, &existing).await?;
            keep(&existing, &mut record);
            spec.hooks
                .validate(&mut tx, &caller, &mut record, Some(&existing))
                .await?;
            // Kept before validate, which may set what the API keeps (a total, a number)
            write(&mut tx, &existing, &mut record).await?;
            false
        }
        None => {
            caller.require(&state, &spec.action("create")).await?;
            spec.hooks
                .validate(&mut tx, &caller, &mut record, None)
                .await?;
            insert(&mut tx, &mut record).await?;
            spec.hooks.after_create(&mut tx, &record).await?;
            true
        }
    };
    tx.commit().await?;
    spec.hooks.after_write(&state);
    if created {
        Ok(http::created(
            answer(&state, &caller, spec, id).await?,
            &origin.url(),
        ))
    } else {
        Ok(http::no_content())
    }
}

async fn remove(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    id: String,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &spec.action("delete")).await?;
    let mut tx = Tx::begin(&state, &company(&caller)?, caller.user_id).await?;
    let record = find(tx.db(), spec, id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    require_visible(&state, &caller, &record).await?;
    spec.hooks.before_delete(&mut tx, &record).await?;
    delete(&mut tx, &record).await?;
    tx.commit().await?;
    spec.hooks.after_write(&state);
    Ok(http::no_content())
}

async fn revisions(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    id: String,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &spec.action("audit")).await?;
    let conn = state.db.read(&company(&caller)?).await?;
    let revisions = audit::revisions(&conn, spec.entity, id).await?;
    // A record made without history (the seed of the signup) has none yet; 404 is for an id
    // that never existed in the company
    if revisions.is_empty() && !exists(&conn, spec, id).await? {
        return Err(Problem::not_found().into());
    }
    drop(conn);
    let mut items = vec![];
    for revision in &revisions {
        let record = Record::from_snapshot(spec, &revision.data)?;
        items.push(revision.to_json(present(&state, &caller, &record).await?));
    }
    Ok(http::ok(Value::Array(items)))
}

async fn trash(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, &spec.trash()).await?;
    let (page, size) = http::paging(&origin)?;
    let (revisions, total) = audit::trash(
        &*state.db.read(&company(&caller)?).await?,
        spec.entity,
        page,
        size,
    )
    .await?;
    let mut items = vec![];
    for revision in &revisions {
        let record = Record::from_snapshot(spec, &revision.data)?;
        items.push(revision.to_json(present(&state, &caller, &record).await?));
    }
    Ok(http::page(&origin, items, page, size, total))
}

async fn restore(
    spec: &'static Spec,
    state: AppState,
    caller: Caller,
    id: String,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &spec.trash()).await?;
    let mut tx = Tx::begin(&state, &company(&caller)?, caller.user_id).await?;
    if exists(tx.db(), spec, id).await? {
        return Err(ApiError::Conflict);
    }
    let snapshot = audit::deleted_snapshot(tx.db(), spec.entity, id)
        .await?
        .ok_or_else(Problem::not_found)?;
    let mut record = Record::from_snapshot(spec, &snapshot)?;
    record.id = Some(id);
    spec.hooks
        .validate(&mut tx, &caller, &mut record, None)
        .await?;
    insert(&mut tx, &mut record).await?;
    spec.hooks.after_create(&mut tx, &record).await?;
    tx.commit().await?;
    spec.hooks.after_write(&state);
    Ok(http::ok(answer(&state, &caller, spec, id).await?))
}

/// The routes of the CRUD of spec, to be nested at its path
pub fn routes(spec: &'static Spec) -> Router<AppState> {
    Router::new()
        .route(
            "/",
            get(
                move |State(state): State<AppState>, caller: Caller, origin: Origin| {
                    list(spec, state, caller, origin)
                },
            )
            .post(
                move |State(state): State<AppState>,
                      caller: Caller,
                      origin: Origin,
                      body: JsonBody| { create(spec, state, caller, origin, body) },
            ),
        )
        .route(
            "/count",
            get(move |State(state): State<AppState>, caller: Caller| count(spec, state, caller)),
        )
        .route(
            "/trash",
            get(
                move |State(state): State<AppState>, caller: Caller, origin: Origin| {
                    trash(spec, state, caller, origin)
                },
            ),
        )
        .route(
            "/{id}",
            get(
                move |State(state): State<AppState>, caller: Caller, Path(id): Path<String>| {
                    one(spec, state, caller, id)
                },
            )
            .put(
                move |State(state): State<AppState>,
                      caller: Caller,
                      origin: Origin,
                      Path(id): Path<String>,
                      body: JsonBody| {
                    put(spec, state, caller, origin, id, body)
                },
            )
            .delete(
                move |State(state): State<AppState>, caller: Caller, Path(id): Path<String>| {
                    remove(spec, state, caller, id)
                },
            ),
        )
        .route(
            "/{id}/revisions",
            get(
                move |State(state): State<AppState>, caller: Caller, Path(id): Path<String>| {
                    revisions(spec, state, caller, id)
                },
            ),
        )
        .route(
            "/{id}/restore",
            post(
                move |State(state): State<AppState>, caller: Caller, Path(id): Path<String>| {
                    restore(spec, state, caller, id)
                },
            ),
        )
}

/// The count of a select count(*)
async fn total_of(conn: &DbConn, query: &SelectStatement) -> Result<i64, DbErr> {
    match conn.query_one(query).await? {
        Some(row) => row.try_get_by_index(0),
        None => Ok(0),
    }
}
