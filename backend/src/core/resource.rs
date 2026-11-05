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

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::{get, post};
use serde_json::{Map, Value, json};
use sqlx::{PgConnection, Postgres, QueryBuilder};
use uuid::Uuid;

use super::access::Caller;
use super::audit::{self, RevType, Tx};
use super::filters::{self, Column};
use super::http::{self, JsonBody, Origin};
use super::ids;
use super::model::{Child, ChildRecord, Field, Kind, Mode, Record, Val, bind, decode};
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
    fn filter(&self, _origin: &Origin, _query: &mut QueryBuilder<Postgres>) -> Result<(), Problem> {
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

    fn select(&self) -> String {
        let mut columns = vec!["id".to_string()];
        columns.extend(self.fields.iter().map(|f| f.column.to_string()));
        format!("select {} from {}", columns.join(", "), self.table)
    }
}

/// The records of the company the condition pushed by build selects (" and ..." and an
/// " order by"), with their children
pub async fn records(
    conn: &mut PgConnection,
    spec: &'static Spec,
    tenant: &str,
    build: impl FnOnce(&mut QueryBuilder<Postgres>),
) -> ApiResult<Vec<Record>> {
    let mut query = QueryBuilder::<Postgres>::new(spec.select());
    query
        .push(" where tenant_id = ")
        .push_bind(tenant.to_string());
    build(&mut query);
    let rows = query.build().fetch_all(&mut *conn).await?;
    let mut records = rows
        .iter()
        .map(|row| row_record(spec, row))
        .collect::<Result<Vec<_>, _>>()?;
    load_children(conn, tenant, &mut records).await?;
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
    if !exists(&mut *state.db.acquire().await?, spec, &tenant, id).await? {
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
                let tenant = tx.tenant.clone();
                let existing = find(tx.db(), spec, &tenant, id, true)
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

fn row_record(spec: &'static Spec, row: &sqlx::postgres::PgRow) -> Result<Record, sqlx::Error> {
    let mut record = Record::empty(spec);
    record.id = Some(sqlx::Row::try_get(row, 0)?);
    for (i, field) in spec.fields.iter().enumerate() {
        record.values[i] = decode(row, i + 1, field.kind)?;
    }
    Ok(record)
}

/// The record of the company with this id, with its children; lock holds it until the commit
pub async fn find(
    conn: &mut PgConnection,
    spec: &'static Spec,
    tenant: &str,
    id: Uuid,
    lock: bool,
) -> ApiResult<Option<Record>> {
    let mut query = QueryBuilder::<Postgres>::new(spec.select());
    query
        .push(" where tenant_id = ")
        .push_bind(tenant.to_string())
        .push(" and id = ")
        .push_bind(id);
    if lock {
        query.push(" for update");
    }
    let Some(row) = query.build().fetch_optional(&mut *conn).await? else {
        return Ok(None);
    };
    let mut records = vec![row_record(spec, &row)?];
    load_children(conn, tenant, &mut records).await?;
    Ok(records.pop())
}

pub async fn exists(
    conn: &mut PgConnection,
    spec: &Spec,
    tenant: &str,
    id: Uuid,
) -> ApiResult<bool> {
    let sql = format!(
        "select exists (select 1 from {} where tenant_id = $1 and id = $2)",
        spec.table
    );
    Ok(sqlx::query_scalar(sqlx::AssertSqlSafe(sql))
        .bind(tenant)
        .bind(id)
        .fetch_one(conn)
        .await?)
}

/// The children of the records, in the order of their Child (the @OrderBy of the Java API)
pub async fn load_children(
    conn: &mut PgConnection,
    tenant: &str,
    records: &mut [Record],
) -> ApiResult<()> {
    let Some(spec) = records.first().map(|r| r.spec) else {
        return Ok(());
    };
    let ids: Vec<Uuid> = records.iter().map(Record::id).collect();
    for (c, child) in spec.children.iter().enumerate() {
        let mut columns = vec!["id".to_string(), child.parent_column.to_string()];
        columns.extend(child.fields.iter().map(|f| f.column.to_string()));
        let sql = format!(
            "select {} from {} where tenant_id = $1 and {} = any($2) order by {}",
            columns.join(", "),
            child.table,
            child.parent_column,
            child.order
        );
        let rows = sqlx::query(sqlx::AssertSqlSafe(sql))
            .bind(tenant)
            .bind(&ids)
            .fetch_all(&mut *conn)
            .await?;
        for row in rows {
            let parent: Uuid = sqlx::Row::try_get(&row, 1)?;
            let mut values = Vec::with_capacity(child.fields.len());
            for (i, field) in child.fields.iter().enumerate() {
                values.push(decode(&row, i + 2, field.kind)?);
            }
            if let Some(record) = records.iter_mut().find(|r| r.id == Some(parent)) {
                record.children[c].push(ChildRecord {
                    id: Some(sqlx::Row::try_get(&row, 0)?),
                    values,
                });
            }
        }
    }
    Ok(())
}

fn insert_sql(table: &str, extra: &[&str], fields: &[Field]) -> String {
    let mut columns = vec!["id", "tenant_id"];
    columns.extend_from_slice(extra);
    columns.extend(["created_at", "created_by", "updated_at", "updated_by"]);
    columns.extend(fields.iter().map(|f| f.column));
    format!("insert into {table} ({}) values (", columns.join(", "))
}

fn push_stamps(query: &mut QueryBuilder<Postgres>, tx: &Tx) {
    query
        .push(", ")
        .push_bind(tx.now)
        .push(", ")
        .push_bind(tx.actor)
        .push(", ")
        .push_bind(tx.now)
        .push(", ")
        .push_bind(tx.actor);
}

/// Adds the record and its children (new ids for those without one) and records the create
pub async fn insert(tx: &mut Tx, record: &mut Record) -> ApiResult<()> {
    let spec = record.spec;
    let id = *record.id.get_or_insert_with(ids::new_id);
    let mut query = QueryBuilder::<Postgres>::new(insert_sql(spec.table, &[], spec.fields));
    query.push_bind(id).push(", ").push_bind(tx.tenant.clone());
    push_stamps(&mut query, tx);
    for (field, value) in spec.fields.iter().zip(&record.values) {
        query.push(", ");
        bind(&mut query, field.kind, value);
    }
    query.push(")");
    query.build().execute(tx.db()).await?;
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
    let mut query = QueryBuilder::<Postgres>::new(insert_sql(
        child.table,
        &[child.parent_column],
        child.fields,
    ));
    query
        .push_bind(id)
        .push(", ")
        .push_bind(tx.tenant.clone())
        .push(", ")
        .push_bind(parent);
    push_stamps(&mut query, tx);
    for (field, value) in child.fields.iter().zip(&row.values) {
        query.push(", ");
        bind(&mut query, field.kind, value);
    }
    query.push(")");
    query.build().execute(tx.db()).await?;
    Ok(())
}

fn update_sql(table: &str, fields: &[Field], values: &[Val], tx: &Tx) -> QueryBuilder<Postgres> {
    let mut query = QueryBuilder::<Postgres>::new(format!("update {table} set updated_at = "));
    query
        .push_bind(tx.now)
        .push(", updated_by = ")
        .push_bind(tx.actor);
    for (field, value) in fields.iter().zip(values) {
        query.push(format!(", {} = ", field.column));
        bind(&mut query, field.kind, value);
    }
    query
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
        let mut query = update_sql(spec.table, spec.fields, &record.values, tx);
        query
            .push(" where tenant_id = ")
            .push_bind(tx.tenant.clone())
            .push(" and id = ")
            .push_bind(id);
        query.build().execute(tx.db()).await?;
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
            let sql = format!(
                "delete from {} where tenant_id = $1 and id = any($2)",
                child.table
            );
            sqlx::query(sqlx::AssertSqlSafe(sql))
                .bind(&tx.tenant)
                .bind(&removed)
                .execute(tx.db())
                .await?;
        }
        let mut new_rows = Vec::new();
        for (n, row) in record.children[c].iter().enumerate() {
            match stored.iter().find(|s| s.id.is_some() && s.id == row.id) {
                Some(found) if found.values == row.values => {}
                Some(_) => {
                    let mut query = update_sql(child.table, child.fields, &row.values, tx);
                    query
                        .push(" where tenant_id = ")
                        .push_bind(tx.tenant.clone())
                        .push(" and id = ")
                        .push_bind(row.id);
                    query.build().execute(tx.db()).await?;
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
        let sql = format!(
            "delete from {} where tenant_id = $1 and {} = $2",
            child.table, child.parent_column
        );
        sqlx::query(sqlx::AssertSqlSafe(sql))
            .bind(&tx.tenant)
            .bind(record.id())
            .execute(tx.db())
            .await?;
    }
    let sql = format!(
        "delete from {} where tenant_id = $1 and id = $2",
        spec.table
    );
    sqlx::query(sqlx::AssertSqlSafe(sql))
        .bind(&tx.tenant)
        .bind(record.id())
        .execute(tx.db())
        .await?;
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
    let filter = |query: &mut QueryBuilder<Postgres>| -> Result<(), Problem> {
        query.push(" where tenant_id = ").push_bind(tenant.clone());
        if let Some(columns) = &owner {
            query.push(" and (");
            for (i, column) in columns.iter().enumerate() {
                if i > 0 {
                    query.push(" or ");
                }
                query.push(format!("{column} = ")).push_bind(caller.user_id);
            }
            query.push(")");
        }
        filters::apply(query, &columns, &origin.params, spec.extra, &search)?;
        spec.hooks.filter(&origin, query)
    };
    let mut count = QueryBuilder::<Postgres>::new(format!("select count(*) from {}", spec.table));
    filter(&mut count)?;
    let order = filters::order_by(&columns, &origin.params, "id")?;
    let mut select = QueryBuilder::<Postgres>::new(spec.select());
    filter(&mut select)?;
    select
        .push(order)
        .push(" limit ")
        .push_bind(size)
        .push(" offset ")
        .push_bind(page * size);
    let mut conn = state.db.acquire().await?;
    let total: i64 = count.build_query_scalar().fetch_one(&mut *conn).await?;
    let rows = select.build().fetch_all(&mut *conn).await?;
    let mut records = rows
        .iter()
        .map(|row| row_record(spec, row))
        .collect::<Result<Vec<_>, _>>()?;
    load_children(&mut conn, &tenant, &mut records).await?;
    drop(conn);
    let mut items = Vec::with_capacity(records.len());
    for record in &records {
        items.push(present(&state, &caller, record).await?);
    }
    Ok(http::page(&origin, items, page, size, total))
}

async fn count(spec: &'static Spec, state: AppState, caller: Caller) -> ApiResult<Response> {
    caller.require(&state, &spec.action("read")).await?;
    let sql = format!("select count(*) from {} where tenant_id = $1", spec.table);
    let total: i64 = sqlx::query_scalar(sqlx::AssertSqlSafe(sql))
        .bind(company(&caller)?)
        .fetch_one(&state.db)
        .await?;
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
    let mut conn = state.db.acquire().await?;
    let record = find(&mut conn, spec, &company(&caller)?, id, false)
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
    let mut conn = state.db.acquire().await?;
    let record = find(&mut conn, spec, &company(caller)?, id, false)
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
    let tenant = tx.tenant.clone();
    let created = match find(tx.db(), spec, &tenant, id, true).await? {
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
    let tenant = tx.tenant.clone();
    let record = find(tx.db(), spec, &tenant, id, true)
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
    let tenant = company(&caller)?;
    let revisions = audit::revisions(&state.db, &tenant, spec.entity, id).await?;
    // A record made without history (the seed of the signup) has none yet; 404 is for an id
    // that never existed in the company
    if revisions.is_empty() && !exists(&mut *state.db.acquire().await?, spec, &tenant, id).await? {
        return Err(Problem::not_found().into());
    }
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
    let (revisions, total) =
        audit::trash(&state.db, &company(&caller)?, spec.entity, page, size).await?;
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
    let tenant = tx.tenant.clone();
    if exists(tx.db(), spec, &tenant, id).await? {
        return Err(ApiError::Conflict);
    }
    let snapshot = audit::deleted_snapshot(tx.db(), &tenant, spec.entity, id)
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
