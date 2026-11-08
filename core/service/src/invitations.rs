//! The invitations to join a company (04 §2.3): an e-mail, the roles and stores it will have,
//! a link that works for INVITE_TTL_HOURS. A pending one past its expiry reads as expired.
//! The table is global (the link is opened without a company), filtered by the company here.

use chrono::Duration;
use entity::{company, custom_user, invitation, user_company};
use sea_orm::sea_query::Expr;
use sea_orm::{ActiveValue::Set, ColumnTrait, ConnectionTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder, QuerySelect};
use serde::Serialize;
use serde_json::json;
use uuid::Uuid;

use crate::auth::Auth;
use crate::clock::{self, Instant};
use crate::crud::Actor;
use crate::error::{Error, Result};
use crate::memberships;
use crate::security::{self, normalize_email};
use crate::{catalog, mail, tenant};

#[derive(Debug, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct InvitationView {
    pub id: Uuid,
    pub email: String,
    pub name: Option<String>,
    pub role_ids: Vec<Uuid>,
    pub store_ids: Vec<Uuid>,
    pub status: String,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub expires_at: Instant,
    #[serde(with = "crate::json::instant")]
    #[schema(value_type = String, format = DateTime)]
    pub created_at: Instant,
    #[serde(with = "crate::json::instant::option")]
    #[schema(value_type = Option<String>, format = DateTime)]
    pub accepted_at: Option<Instant>,
}

pub struct Invite {
    pub email: String,
    pub name: Option<String>,
    pub role_ids: Vec<Uuid>,
    pub store_ids: Vec<Uuid>,
}

fn view(i: invitation::Model) -> InvitationView {
    let status = if i.status == "pending" && i.expires_at <= clock::now() { "expired".to_string() } else { i.status };
    InvitationView {
        id: i.id, email: i.email, name: i.name, role_ids: i.role_ids, store_ids: i.store_ids, status,
        expires_at: i.expires_at, created_at: i.created_at, accepted_at: i.accepted_at,
    }
}

async fn find(db: &impl ConnectionTrait, tenant: &str, id: Uuid) -> Result<invitation::Model> {
    invitation::Entity::find()
        .filter(invitation::Column::CompanyId.eq(tenant))
        .filter(invitation::Column::Id.eq(id))
        .lock_exclusive()
        .one(db)
        .await?
        .ok_or(Error::NotFound)
}

impl Auth {
    /// A new token and expiry, and the link by e-mail; the old link stops working
    async fn send(&self, db: &impl ConnectionTrait, tenant: &str, id: Uuid, email: &str, name: Option<&str>) -> Result<()> {
        let token = security::new_token();
        invitation::Entity::update_many()
            .col_expr(invitation::Column::TokenHash, Expr::value(security::token_hash(&token)))
            .col_expr(invitation::Column::ExpiresAt, Expr::value(clock::now() + Duration::hours(self.invite_ttl_hours)))
            .col_expr(invitation::Column::Status, Expr::value("pending"))
            .filter(invitation::Column::Id.eq(id))
            .exec(db)
            .await?;
        let trade_name = company::Entity::find_by_id(tenant.to_string()).one(db).await?.map(|c| c.trade_name).unwrap_or_default();
        mail::enqueue(db, Some(tenant), email, "invite", json!({
            "name": name.unwrap_or(""),
            "company": trade_name,
            "link": format!("{}/auth/accept-invite?token={token}", self.web_url),
            "hours": self.invite_ttl_hours.to_string(),
        }))
        .await?;
        Ok(())
    }

    /// The invitations of the company, the newest first
    pub async fn invitations(&self, actor: &Actor) -> Result<Vec<InvitationView>> {
        actor.require("users.read")?;
        Ok(invitation::Entity::find()
            .filter(invitation::Column::CompanyId.eq(&actor.tenant))
            .order_by_desc(invitation::Column::CreatedAt)
            .order_by_desc(invitation::Column::Id)
            .all(&self.db)
            .await?
            .into_iter()
            .map(view)
            .collect())
    }

    /// Invites the e-mail with the roles and stores; only an owner invites an owner
    pub async fn invite(&self, actor: &Actor, request: Invite) -> Result<InvitationView> {
        actor.require("users.invite")?;
        let email = normalize_email(&request.email);
        let tenant = actor.tenant.as_str();
        let _slot = actor.writes.take(tenant).await?;
        let txn = tenant::begin(&self.db, tenant).await?;
        let roles = memberships::roles(&txn, tenant, &request.role_ids, "roleIds").await?;
        if roles.iter().any(|r| r.code == catalog::OWNER) && !actor.access.owner {
            return Err(Error::Forbidden("forbidden", "Só um proprietário pode convidar outro proprietário.".into()));
        }
        let stores = memberships::stores(&txn, tenant, &request.store_ids, "storeIds").await?;
        let member = user_company::Entity::find()
            .filter(user_company::Column::CompanyId.eq(tenant))
            .filter(user_company::Column::UserId.in_subquery(
                sea_orm::sea_query::Query::select()
                    .column(custom_user::Column::Id)
                    .from(custom_user::Entity)
                    .and_where(custom_user::Column::Email.eq(&email))
                    .to_owned(),
            ))
            .count(&txn)
            .await?;
        if member > 0 {
            return Err(Error::Conflict("duplicate", "Este e-mail já faz parte da empresa.".into()));
        }
        let pending = invitation::Entity::find()
            .filter(invitation::Column::CompanyId.eq(tenant))
            .filter(invitation::Column::Email.eq(&email))
            .filter(invitation::Column::Status.eq("pending"));
        if pending.clone().filter(invitation::Column::ExpiresAt.gt(clock::now())).count(&txn).await? > 0 {
            return Err(Error::Conflict("duplicate", "Já existe um convite pendente para este e-mail.".into()));
        }
        // A pending one that expired gives way to the new one (one pending per e-mail)
        invitation::Entity::update_many()
            .col_expr(invitation::Column::Status, Expr::value("expired"))
            .filter(invitation::Column::CompanyId.eq(tenant))
            .filter(invitation::Column::Email.eq(&email))
            .filter(invitation::Column::Status.eq("pending"))
            .exec(&txn)
            .await?;
        let id = Uuid::now_v7();
        let now = clock::now();
        invitation::Entity::insert(invitation::ActiveModel {
            id: Set(id),
            company_id: Set(tenant.to_string()),
            email: Set(email.clone()),
            name: Set(request.name.clone()),
            role_ids: Set(roles.iter().map(|r| r.id).collect()),
            store_ids: Set(stores),
            token_hash: Set(security::token_hash(&security::new_token())),
            status: Set("pending".into()),
            expires_at: Set(now),
            accepted_at: Set(None),
            accepted_user_id: Set(None),
            created_at: Set(now),
            created_by: Set(Some(actor.user)),
        })
        .exec_without_returning(&txn)
        .await?;
        self.send(&txn, tenant, id, &email, request.name.as_deref()).await?;
        let invitation = find(&txn, tenant, id).await?;
        txn.commit().await?;
        Ok(view(invitation))
    }

    /// A new link (and expiry) for a pending or expired invitation
    pub async fn resend(&self, actor: &Actor, id: Uuid) -> Result<InvitationView> {
        actor.require("users.invite")?;
        let tenant = actor.tenant.as_str();
        let _slot = actor.writes.take(tenant).await?;
        let txn = tenant::begin(&self.db, tenant).await?;
        let invitation = view(find(&txn, tenant, id).await?);
        match invitation.status.as_str() {
            "pending" | "expired" => {}
            "accepted" => return Err(Error::Conflict("conflict", "Este convite já foi aceito.".into())),
            _ => return Err(Error::Conflict("conflict", "Este convite já foi revogado.".into())),
        }
        self.send(&txn, tenant, id, &invitation.email, invitation.name.as_deref()).await?;
        let invitation = find(&txn, tenant, id).await?;
        txn.commit().await?;
        Ok(view(invitation))
    }

    pub async fn revoke(&self, actor: &Actor, id: Uuid) -> Result<()> {
        actor.require("users.invite")?;
        let tenant = actor.tenant.as_str();
        let _slot = actor.writes.take(tenant).await?;
        let txn = tenant::begin(&self.db, tenant).await?;
        if find(&txn, tenant, id).await?.status == "accepted" {
            return Err(Error::Conflict("conflict", "Este convite já foi aceito.".into()));
        }
        invitation::Entity::update_many()
            .col_expr(invitation::Column::Status, Expr::value("revoked"))
            .filter(invitation::Column::Id.eq(id))
            .exec(&txn)
            .await?;
        txn.commit().await?;
        Ok(())
    }
}
