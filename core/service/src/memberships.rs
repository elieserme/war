//! The memberships of a company (04 §2.2): a user in the company, its roles, the stores it
//! may operate (none means all) and whether it is active. Writes keep the global
//! `user_company` index in step.

use entity::{membership, membership_role, membership_store, user_company};
use rust_decimal::Decimal;
use sea_orm::{ActiveValue::Set, ConnectionTrait, DbErr, EntityTrait};
use serde::Serialize;
use serde_json::json;
use uuid::Uuid;

use crate::audit::{RevType, Trail};
use crate::clock;

pub const ENTITY: &str = "Membership";

#[derive(Debug, Clone, Serialize)]
pub struct RoleRef {
    pub id: Uuid,
    pub code: String,
    pub name: String,
}

/// Adds the membership with its roles, stores, index and history; answers its id
#[allow(clippy::too_many_arguments)]
pub async fn create(db: &impl ConnectionTrait, trail: &mut Trail, company: &str, actor: Option<Uuid>, user: Uuid,
    mut roles: Vec<RoleRef>, mut stores: Vec<Uuid>, owner: bool) -> Result<Uuid, DbErr> {
    let id = Uuid::now_v7();
    let now = clock::now();
    roles.sort_by(|a, b| a.code.cmp(&b.code));
    stores.sort();
    stores.dedup();
    membership::Entity::insert(membership::ActiveModel {
        tenant_id: Set(company.to_string()),
        id: Set(id),
        user_id: Set(user),
        status: Set("active".into()),
        is_owner: Set(owner),
        job_title: Set(None),
        commission_percent: Set(Decimal::new(0, 4)),
        default_store_id: Set(None),
        joined_at: Set(now),
        created_at: Set(Some(now)),
        created_by: Set(actor),
        updated_at: Set(Some(now)),
        updated_by: Set(actor),
    })
    .exec_without_returning(db)
    .await?;
    if !roles.is_empty() {
        membership_role::Entity::insert_many(roles.iter().map(|r| membership_role::ActiveModel {
            tenant_id: Set(company.to_string()),
            membership_id: Set(id),
            role_id: Set(r.id),
        }))
        .exec_without_returning(db)
        .await?;
    }
    if !stores.is_empty() {
        membership_store::Entity::insert_many(stores.iter().map(|s| membership_store::ActiveModel {
            tenant_id: Set(company.to_string()),
            membership_id: Set(id),
            store_id: Set(*s),
        }))
        .exec_without_returning(db)
        .await?;
    }
    user_company::Entity::insert(user_company::ActiveModel {
        membership_id: Set(id),
        user_id: Set(user),
        company_id: Set(company.to_string()),
        status: Set("active".into()),
        roles: Set(roles.iter().map(|r| r.code.clone()).collect()),
    })
    .exec_without_returning(db)
    .await?;
    let snapshot = json!({
        "id": id, "userId": user, "status": "active", "isOwner": owner, "jobTitle": null,
        "commissionPercent": "0.0000", "defaultStoreId": null, "joinedAt": crate::json::instant::text(&now),
        "roles": roles, "stores": stores.iter().map(|s| json!({ "id": s })).collect::<Vec<_>>(),
    });
    trail.record(db, ENTITY, id, RevType::Create, snapshot).await?;
    Ok(id)
}
