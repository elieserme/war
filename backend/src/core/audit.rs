//! The transaction of a request and the history of the audited records (the Envers
//! revisions of the Java API): one revision per transaction, each record with its snapshot
//! (children included) after the change.

use std::collections::HashMap;
use std::sync::{Arc, Mutex, Weak};
use std::time::Duration;

use chrono::{DateTime, TimeZone, Utc};
use serde_json::{Value, json};
use sqlx::{PgConnection, Postgres, Row};
use tokio::sync::{OwnedSemaphorePermit, Semaphore};
use uuid::Uuid;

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

/// A transaction as a company: who writes (actor, the system user of zeros without one),
/// the revision of its changes, and the services
pub struct Tx {
    pub conn: sqlx::Transaction<'static, Postgres>,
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
            conn: state.db.begin().await?,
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

    pub fn db(&mut self) -> &mut PgConnection {
        &mut self.conn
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
                let revision: i64 = sqlx::query_scalar(
                    "insert into audit_revision (tenant_id, timestamp, user_id) values ($1, $2, $3) returning id",
                )
                .bind(&self.tenant)
                .bind(self.now.timestamp_millis())
                .bind(self.actor)
                .fetch_one(&mut *self.conn)
                .await?;
                self.revision = Some(revision);
                revision
            }
        };
        sqlx::query(
            "insert into audit_record (revision_id, tenant_id, entity_type, entity_id, rev_type, data)
             values ($1, $2, $3, $4, $5, $6)
             on conflict (revision_id, entity_type, entity_id) do update set data = excluded.data,
                 rev_type = case when audit_record.rev_type = 0 and excluded.rev_type <> 2 then 0 else excluded.rev_type end",
        )
        .bind(revision)
        .bind(&self.tenant)
        .bind(entity)
        .bind(id)
        .bind(rev_type as i16)
        .bind(sqlx::types::Json(data))
        .execute(&mut *self.conn)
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

fn revision(row: &sqlx::postgres::PgRow) -> Result<Revision, sqlx::Error> {
    Ok(Revision {
        revision: row.try_get(0)?,
        timestamp: row.try_get(1)?,
        user_id: row.try_get(2)?,
        rev_type: row.try_get(3)?,
        data: row.try_get::<sqlx::types::Json<Value>, _>(4)?.0,
    })
}

/// Oldest first; empty when the record never existed
pub async fn revisions(
    db: &sqlx::PgPool,
    tenant: &str,
    entity: &str,
    id: Uuid,
) -> ApiResult<Vec<Revision>> {
    let rows = sqlx::query(
        "select r.revision_id, v.timestamp, v.user_id, r.rev_type, r.data from audit_record r
         join audit_revision v on v.id = r.revision_id
         where r.tenant_id = $1 and r.entity_type = $2 and r.entity_id = $3 order by r.revision_id",
    )
    .bind(tenant)
    .bind(entity)
    .bind(id)
    .fetch_all(db)
    .await?;
    Ok(rows.iter().map(revision).collect::<Result<_, _>>()?)
}

// Records whose last revision is a delete: deleted and not restored since
const DELETED: &str = "from audit_record r where r.tenant_id = $1 and r.entity_type = $2 and r.rev_type = 2
    and r.revision_id = (select max(x.revision_id) from audit_record x
                         where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)";

/// The deleted records, newest first, and how many there are
pub async fn trash(
    db: &sqlx::PgPool,
    tenant: &str,
    entity: &str,
    page: i64,
    size: i64,
) -> ApiResult<(Vec<Revision>, i64)> {
    let sql = format!(
        "select r.revision_id, v.timestamp, v.user_id, r.rev_type, r.data {DELETED_JOIN} order by r.revision_id desc offset $3 limit $4",
        DELETED_JOIN = DELETED.replacen(
            "from audit_record r",
            "from audit_record r join audit_revision v on v.id = r.revision_id",
            1
        )
    );
    let rows = sqlx::query(sqlx::AssertSqlSafe(sql))
        .bind(tenant)
        .bind(entity)
        .bind(page * size)
        .bind(size)
        .fetch_all(db)
        .await?;
    let total: i64 = sqlx::query_scalar(sqlx::AssertSqlSafe(format!("select count(*) {DELETED}")))
        .bind(tenant)
        .bind(entity)
        .fetch_one(db)
        .await?;
    Ok((rows.iter().map(revision).collect::<Result<_, _>>()?, total))
}

/// The record as it was deleted, to be added again with the same id
pub async fn deleted_snapshot(
    conn: &mut PgConnection,
    tenant: &str,
    entity: &str,
    id: Uuid,
) -> ApiResult<Option<Value>> {
    let sql = format!("select r.data {DELETED} and r.entity_id = $3");
    let data: Option<sqlx::types::Json<Value>> = sqlx::query_scalar(sqlx::AssertSqlSafe(sql))
        .bind(tenant)
        .bind(entity)
        .bind(id)
        .fetch_optional(conn)
        .await?;
    Ok(data.map(|json| json.0))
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
