//! The e-mails go through the outbox (docs/02-api.md §12): a row of `email_outbox` written in
//! the transaction of the change that sends it, delivered later by the worker of the jobs

use entity::email_outbox;
use sea_orm::{ActiveValue::Set, ConnectionTrait, DbErr, EntityTrait};
use uuid::Uuid;

pub async fn enqueue(db: &impl ConnectionTrait, company: Option<&str>, to: &str, template: &str, payload: serde_json::Value) -> Result<(), DbErr> {
    let now = crate::clock::now();
    email_outbox::Entity::insert(email_outbox::ActiveModel {
        id: Set(Uuid::now_v7()),
        company_id: Set(company.filter(|c| !c.is_empty()).map(str::to_string)),
        to_email: Set(to.to_string()),
        template: Set(template.to_string()),
        payload: Set(payload),
        status: Set("pending".into()),
        attempts: Set(0),
        last_error: Set(None),
        send_after: Set(now),
        sent_at: Set(None),
        created_at: Set(now),
    })
    .exec_without_returning(db)
    .await?;
    Ok(())
}
