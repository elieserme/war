//! The transaction of a request and the history of the audited records (the Envers
//! revisions of the Java API): one revision per transaction, each record with its snapshot
//! (children included) after the change.

use std::collections::HashMap;
use std::sync::{Arc, Mutex, Weak};
use std::time::Duration;

use chrono::{DateTime, TimeZone, Utc};
use serde_json::{Value, json};
use tokio::sync::{OwnedSemaphorePermit, Semaphore};
use uuid::Uuid;

use crate::entities::company::{audit_record, audit_revision};
use sea_orm::sea_query::{Alias, Condition, Expr, ExprTrait, JoinType, OnConflict, Query};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
    QuerySelect, RelationTrait, Select,
};

use super::db::{Conn, DbConn};
use super::ids;
use super::json::instant;
use super::problem::{ApiResult, Problem};
use crate::state::AppState;

/// Envers rev types
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum RevType {
    Create = 0,
    Update = 1,
    Delete = 2,
}

pub fn type_name(rev_type: i16) -> &'static str {
    match rev_type {
        0 => "create",
        1 => "update",
        _ => "delete",
    }
}

/// The write slots of each company (TENANT_WRITE_MAX_CONCURRENT). The documents of a company
/// share hot rows (its sequences, its account balances) locked until the commit, so its
/// writes queue there anyway; taking a slot before the connection makes them queue here,
/// without a connection, and a burst of one company cannot take the pool from the others.
pub struct WriteSlots {
    limit: usize,
    wait: Duration,
    companies: Mutex<HashMap<String, Weak<Semaphore>>>,
}

impl WriteSlots {
    pub fn new(limit: usize, wait: Duration) -> Self {
        WriteSlots {
            limit: limit.max(1),
            wait,
            companies: Mutex::new(HashMap::new()),
        }
    }

    /// A slot of the company, held until it is dropped; 503 after waiting `wait`
    pub async fn take(&self, tenant: &str) -> ApiResult<OwnedSemaphorePermit> {
        let slots = {
            let mut companies = self.companies.lock().unwrap_or_else(|e| e.into_inner());
            match companies.get(tenant).and_then(Weak::upgrade) {
                Some(slots) => slots,
                None => {
                    // A company without writes in flight has no semaphore left
                    companies.retain(|_, slots| slots.strong_count() > 0);
                    let slots = Arc::new(Semaphore::new(self.limit));
                    companies.insert(tenant.to_string(), Arc::downgrade(&slots));
                    slots
                }
            }
        };
        match tokio::time::timeout(self.wait, slots.acquire_owned()).await {
            Ok(Ok(permit)) => Ok(permit),
            _ => Err(Problem::unavailable().into()),
        }
    }
}

/// A transaction as a company, on the tables of its schema: who writes (actor, the system
/// user of zeros without one), the revision of its changes, and the services
pub struct Tx {
    pub conn: Conn,
    // The write slot of the company (none for the global rows), released with the transaction
    _slot: Option<OwnedSemaphorePermit>,
    pub state: AppState,
    pub tenant: String,
    pub actor: Uuid,
    /// Off for the rows of the system (the seed of a company), which Envers never saw either
    pub auditing: bool,
    pub now: DateTime<Utc>,
    revision: Option<i64>,
}

impl Tx {
    pub async fn begin(state: &AppState, tenant: &str, actor: Uuid) -> ApiResult<Tx> {
        let slot = if tenant.is_empty() {
            None
        } else {
            Some(state.write_slots.take(tenant).await?)
        };
        Ok(Tx {
            conn: state.db.begin(tenant).await?,
            _slot: slot,
            state: state.clone(),
            tenant: tenant.to_string(),
            actor,
            auditing: true,
            now: ids::now(),
            revision: None,
        })
    }

    pub async fn commit(self) -> ApiResult<()> {
        self.conn.commit().await?;
        Ok(())
    }

    pub fn db(&self) -> &DbConn {
        &self.conn
    }

    /// Records the record as it is after the change, in the revision of this transaction;
    /// a record created and then changed in it stays a create
    pub async fn audit(
        &mut self,
        entity: &str,
        id: Uuid,
        rev_type: RevType,
        data: Value,
    ) -> ApiResult<()> {
        if !self.auditing {
            return Ok(());
        }
        let revision = match self.revision {
            Some(revision) => revision,
            None => {
                let revision = audit_revision::Entity::insert(audit_revision::ActiveModel {
                    timestamp: Set(self.now.timestamp_millis()),
                    user_id: Set(Some(self.actor)),
                    ..Default::default()
                })
                .exec(&*self.conn)
                .await?
                .last_insert_id;
                self.revision = Some(revision);
                revision
            }
        };
        // Changed again in the same revision: an add stays an add, unless it is deleted
        audit_record::Entity::insert(audit_record::ActiveModel {
            revision_id: Set(revision),
            entity_type: Set(entity.to_string()),
            entity_id: Set(id),
            rev_type: Set(rev_type as i16),
            data: Set(data),
        })
        .on_conflict(
            OnConflict::columns([
                audit_record::Column::RevisionId,
                audit_record::Column::EntityType,
                audit_record::Column::EntityId,
            ])
            .update_column(audit_record::Column::Data)
            .value(
                audit_record::Column::RevType,
                // A create stays a create unless the record is deleted in the same revision
                Expr::case(
                    Condition::all()
                        .add(Expr::col((audit_record::Entity, audit_record::Column::RevType)).eq(0))
                        .add(
                            Expr::col((Alias::new("excluded"), audit_record::Column::RevType))
                                .ne(2),
                        ),
                    0,
                )
                .finally(Expr::col((
                    Alias::new("excluded"),
                    audit_record::Column::RevType,
                ))),
            )
            .to_owned(),
        )
        .exec_without_returning(&*self.conn)
        .await?;
        Ok(())
    }
}

/// A change of a record: the revision, who made it, when, and the record after it (as stored)
pub struct Revision {
    pub revision: i64,
    pub timestamp: i64,
    pub user_id: Option<Uuid>,
    pub rev_type: i16,
    pub data: Value,
}

impl Revision {
    /// The JSON of the API, with the record as the resource answers it
    pub fn to_json(&self, data: Value) -> Value {
        let at = Utc
            .timestamp_millis_opt(self.timestamp)
            .single()
            .unwrap_or_default();
        json!({
            "revision": self.revision,
            "timestamp": instant(&at),
            "userId": self.user_id,
            "type": type_name(self.rev_type),
            "data": data,
        })
    }
}

type RevisionRow = (i64, i64, Option<Uuid>, i16, Value);

fn revision((revision, timestamp, user_id, rev_type, data): RevisionRow) -> Revision {
    Revision {
        revision,
        timestamp,
        user_id,
        rev_type,
        data,
    }
}

/// The records of the entity with their revision, as RevisionRow
fn records(entity: &str) -> Select<audit_record::Entity> {
    audit_record::Entity::find()
        .select_only()
        .column(audit_record::Column::RevisionId)
        .column(audit_revision::Column::Timestamp)
        .column(audit_revision::Column::UserId)
        .column(audit_record::Column::RevType)
        .column(audit_record::Column::Data)
        .join(
            JoinType::InnerJoin,
            audit_record::Relation::AuditRevision.def(),
        )
        .filter(audit_record::Column::EntityType.eq(entity))
}

/// Oldest first; empty when the record never existed
pub async fn revisions(conn: &DbConn, entity: &str, id: Uuid) -> ApiResult<Vec<Revision>> {
    let rows: Vec<RevisionRow> = records(entity)
        .filter(audit_record::Column::EntityId.eq(id))
        .order_by_asc(audit_record::Column::RevisionId)
        .into_tuple()
        .all(conn)
        .await?;
    Ok(rows.into_iter().map(revision).collect())
}

/// Records whose last revision is a delete: deleted and not restored since
fn deleted() -> Condition {
    Condition::all()
        .add(audit_record::Column::RevType.eq(RevType::Delete as i16))
        .add({
            // The last revision of the same record
            let x = Alias::new("x");
            let last = Query::select()
                .expr(Expr::col((x.clone(), audit_record::Column::RevisionId)).max())
                .from_as(audit_record::Entity, x.clone())
                .and_where(
                    Expr::col((x.clone(), audit_record::Column::EntityType))
                        .equals((audit_record::Entity, audit_record::Column::EntityType)),
                )
                .and_where(
                    Expr::col((x, audit_record::Column::EntityId))
                        .equals((audit_record::Entity, audit_record::Column::EntityId)),
                )
                .to_owned();
            Expr::col((audit_record::Entity, audit_record::Column::RevisionId)).eq(Expr::from(last))
        })
}

/// The deleted records, newest first, and how many there are
pub async fn trash(
    conn: &DbConn,
    entity: &str,
    page: i64,
    size: i64,
) -> ApiResult<(Vec<Revision>, i64)> {
    let rows: Vec<RevisionRow> = records(entity)
        .filter(deleted())
        .order_by_desc(audit_record::Column::RevisionId)
        .offset((page * size) as u64)
        .limit(size as u64)
        .into_tuple()
        .all(conn)
        .await?;
    let total = audit_record::Entity::find()
        .filter(audit_record::Column::EntityType.eq(entity))
        .filter(deleted())
        .count(conn)
        .await? as i64;
    Ok((rows.into_iter().map(revision).collect(), total))
}

/// The record as it was deleted, to be added again with the same id
pub async fn deleted_snapshot(conn: &DbConn, entity: &str, id: Uuid) -> ApiResult<Option<Value>> {
    Ok(audit_record::Entity::find()
        .select_only()
        .column(audit_record::Column::Data)
        .filter(audit_record::Column::EntityType.eq(entity))
        .filter(audit_record::Column::EntityId.eq(id))
        .filter(deleted())
        .into_tuple()
        .one(conn)
        .await?)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::problem::ApiError;

    #[tokio::test]
    async fn write_slots_are_per_company() {
        let slots = WriteSlots::new(2, Duration::from_millis(50));
        let first = slots.take("A").await.unwrap();
        let _second = slots.take("A").await.unwrap();
        // A third write of A waits, then answers 503
        match slots.take("A").await {
            Err(ApiError::Problem(problem)) => assert_eq!(problem.status, 503),
            other => panic!("expected 503, got {:?}", other.map(|_| ())),
        }
        // Another company is not held back by A
        let _other = slots.take("B").await.unwrap();
        // A slot returns when its transaction ends
        drop(first);
        let _again = slots.take("A").await.unwrap();
    }
}
