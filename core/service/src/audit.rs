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
