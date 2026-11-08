//! The history (docs/02-api.md §7.2): one `audit_revision` per transaction, with the user,
//! and one `audit_record` per record changed in it, with the record as it is after the
//! change. Several writes of a record in a transaction stay in one record (a create then
//! an update is still a create).

use std::collections::HashMap;

use entity::{audit_record, audit_revision};
use sea_orm::{ActiveValue::Set, ColumnTrait, ConnectionTrait, DbErr, EntityTrait, NotSet, QueryFilter, sea_query::Expr};
use uuid::Uuid;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(i16)]
pub enum RevType {
    Create = 0,
    Update = 1,
    Delete = 2,
}

/// The history of one write of a company
pub struct Trail {
    tenant: String,
    actor: Option<Uuid>,
    revision: Option<i64>,
    written: HashMap<(String, Uuid), RevType>,
}

impl Trail {
    pub fn new(tenant: &str, actor: Option<Uuid>) -> Self {
        Self { tenant: tenant.to_string(), actor, revision: None, written: HashMap::new() }
    }

    pub async fn record(&mut self, db: &impl ConnectionTrait, entity: &str, id: Uuid, rev: RevType, data: serde_json::Value) -> Result<(), DbErr> {
        let revision = match self.revision {
            Some(r) => r,
            None => {
                let row = audit_revision::Entity::insert(audit_revision::ActiveModel {
                    tenant_id: Set(self.tenant.clone()),
                    id: NotSet,
                    timestamp: Set(crate::clock::now().timestamp_millis()),
                    user_id: Set(self.actor),
                })
                .exec_with_returning(db)
                .await?;
                self.revision = Some(row.id);
                row.id
            }
        };
        let key = (entity.to_string(), id);
        if let Some(&first) = self.written.get(&key) {
            let merged = if first == RevType::Create && rev != RevType::Delete { RevType::Create } else { rev };
            audit_record::Entity::update_many()
                .col_expr(audit_record::Column::Data, Expr::value(data))
                .col_expr(audit_record::Column::RevType, Expr::value(merged as i16))
                .filter(audit_record::Column::RevisionId.eq(revision))
                .filter(audit_record::Column::EntityType.eq(entity))
                .filter(audit_record::Column::EntityId.eq(id))
                .exec(db)
                .await?;
            self.written.insert(key, merged);
            return Ok(());
        }
        audit_record::Entity::insert(audit_record::ActiveModel {
            tenant_id: Set(self.tenant.clone()),
            revision_id: Set(revision),
            entity_type: Set(entity.to_string()),
            entity_id: Set(id),
            rev_type: Set(rev as i16),
            data: Set(data),
        })
        .exec_without_returning(db)
        .await?;
        self.written.insert(key, rev);
        Ok(())
    }
}

/// A revision of a record, as the history and the trash answer it (§7.2)
#[derive(Debug, sea_orm::FromQueryResult)]
pub struct RevisionRow {
    pub revision: i64,
    pub timestamp: i64,
    pub user_id: Option<Uuid>,
    pub rev_type: i16,
    pub data: serde_json::Value,
}

#[derive(Debug, serde::Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct Revision<T> {
    pub revision: i64,
    pub timestamp: String,
    pub user_id: Option<Uuid>,
    #[serde(rename = "type")]
    pub kind: &'static str,
    pub data: T,
}

impl RevisionRow {
    /// The revision with its record as the resource answers it
    pub fn with<T>(self, data: T) -> Revision<T> {
        let at = chrono::DateTime::from_timestamp_millis(self.timestamp).unwrap_or_default();
        Revision {
            revision: self.revision,
            timestamp: crate::json::instant::text(&at),
            user_id: self.user_id,
            kind: match self.rev_type { 0 => "create", 1 => "update", _ => "delete" },
            data,
        }
    }

    pub fn raw(self) -> Revision<serde_json::Value> {
        let data = self.data.clone();
        self.with(data)
    }
}

const COLUMNS: &str = "select r.revision_id as revision, v.timestamp, v.user_id, r.rev_type, r.data from audit_record r \
    join audit_revision v on v.tenant_id = r.tenant_id and v.id = r.revision_id";

/// Records whose last revision is a delete: deleted and not restored since
const DELETED: &str = " where r.tenant_id = $1 and r.entity_type = $2 and r.rev_type = 2 \
    and r.revision_id = (select max(x.revision_id) from audit_record x \
        where x.tenant_id = r.tenant_id and x.entity_type = r.entity_type and x.entity_id = r.entity_id)";

fn statement(sql: String, values: Vec<sea_orm::Value>) -> sea_orm::Statement {
    sea_orm::Statement::from_sql_and_values(sea_orm::DbBackend::Postgres, sql, values)
}

/// The revisions of a record, oldest first; empty when it never existed
pub async fn revisions(db: &impl ConnectionTrait, tenant: &str, entity: &str, id: Uuid) -> Result<Vec<RevisionRow>, DbErr> {
    use sea_orm::FromQueryResult;
    RevisionRow::find_by_statement(statement(
        format!("{COLUMNS} where r.tenant_id = $1 and r.entity_type = $2 and r.entity_id = $3 order by r.revision_id"),
        vec![tenant.into(), entity.into(), id.into()],
    ))
    .all(db)
    .await
}

/// The page of the deleted records, the newest first, and how many there are
pub async fn trash(db: &impl ConnectionTrait, tenant: &str, entity: &str, page: u64, size: u64) -> Result<(Vec<RevisionRow>, u64), DbErr> {
    use sea_orm::FromQueryResult;
    let rows = RevisionRow::find_by_statement(statement(
        format!("{COLUMNS}{DELETED} order by r.revision_id desc offset $3 limit $4"),
        vec![tenant.into(), entity.into(), ((page * size) as i64).into(), (size as i64).into()],
    ))
    .all(db)
    .await?;
    let total = db
        .query_one_raw(statement(format!("select count(*) from audit_record r{DELETED}"), vec![tenant.into(), entity.into()]))
        .await?
        .map(|r| r.try_get_by_index::<i64>(0))
        .transpose()?
        .unwrap_or(0);
    Ok((rows, total as u64))
}

/// The record as it was deleted, to be added again with the same id
pub async fn deleted_snapshot(db: &impl ConnectionTrait, tenant: &str, entity: &str, id: Uuid) -> Result<Option<serde_json::Value>, DbErr> {
    let row = db
        .query_one_raw(statement(
            format!("select r.data from audit_record r{DELETED} and r.entity_id = $3"),
            vec![tenant.into(), entity.into(), id.into()],
        ))
        .await?;
    row.map(|r| r.try_get_by_index::<serde_json::Value>(0)).transpose()
}
