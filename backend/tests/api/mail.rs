// The e-mail outbox and the hourly cleanup of expired tokens and invitations (02 §12)

use chrono::{Duration, Utc};
use decisao::core::mail::{self, MockMailer};
use decisao::entities::global::{email_outbox, invitation, refresh_token};
use sea_orm::sea_query::{Expr, Func};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
    TransactionTrait,
};
use serde_json::json;

use crate::support::*;

// Moves the expiry of the invitation to the e-mail back by the time, accepted when said
async fn expire(api: &Api, email: &str, ago: Duration, accepted: bool) {
    let mut update = invitation::Entity::update_many()
        .col_expr(invitation::Column::ExpiresAt, Expr::val(Utc::now() - ago));
    if accepted {
        update = update.col_expr(invitation::Column::Status, Expr::val("accepted"));
    }
    update
        .filter(invitation::Column::Email.eq(email.to_lowercase()))
        .exec(&api.admin)
        .await
        .unwrap();
}

// Runs the cleanup, waiting while another test holds its lock
async fn cleaned(api: &Api) {
    while !mail::cleanup(&api.state.db).await.unwrap() {
        tokio::time::sleep(std::time::Duration::from_millis(50)).await;
    }
}

async fn status(api: &Api, email: &str) -> Option<String> {
    invitation::Entity::find()
        .filter(invitation::Column::Email.eq(email.to_lowercase()))
        .one(&api.admin)
        .await
        .unwrap()
        .map(|row| row.status)
}

#[tokio::test]
async fn the_outbox_is_sent_and_failures_are_retried() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let mailer = MockMailer::default();
    // Other tests share the outbox: send until this one is out
    while mail::send_pending(&api.state.db, &mailer).await.unwrap() > 0 {}
    let sent = email_outbox::Entity::find()
        .filter(email_outbox::Column::ToEmail.eq(&owner.email))
        .filter(email_outbox::Column::Template.eq("welcome"))
        .one(&api.admin)
        .await
        .unwrap()
        .unwrap()
        .status;
    assert_eq!(sent, "sent");
    let message = mailer
        .sent
        .lock()
        .unwrap()
        .iter()
        .find(|m| m.to == owner.email)
        .cloned()
        .expect("the welcome e-mail");
    assert!(message.html.contains("Loja A"), "{}", message.html);
    // An unknown template fails, and waits a minute for the next attempt
    email_outbox::Entity::insert(email_outbox::ActiveModel {
        id: Set(uuid::Uuid::now_v7()),
        to_email: Set(owner.email.clone()),
        template: Set("nope".into()),
        payload: Set(json!({})),
        send_after: Set(Utc::now()),
        created_at: Set(Utc::now()),
        ..Default::default()
    })
    .exec_without_returning(&api.admin)
    .await
    .unwrap();
    while mail::send_pending(&api.state.db, &mailer).await.unwrap() > 0 {}
    let failed = email_outbox::Entity::find()
        .filter(email_outbox::Column::ToEmail.eq(&owner.email))
        .filter(email_outbox::Column::Template.eq("nope"))
        .one(&api.admin)
        .await
        .unwrap()
        .unwrap();
    let (attempts, later) = (failed.attempts, failed.send_after > Utc::now());
    assert_eq!((attempts, later), (1, true));
}

#[tokio::test]
async fn cleanup_expires_and_then_deletes_invitations() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let (fresh, expiring, old, accepted) = (
        email("recente"),
        email("vencendo"),
        email("antigo"),
        email("aceito"),
    );
    for email in [&fresh, &expiring, &old, &accepted] {
        api.invite(&owner, email, "seller").await;
    }
    expire(&api, &expiring, Duration::hours(1), false).await;
    expire(&api, &old, Duration::days(8), false).await;
    expire(&api, &accepted, Duration::days(30), true).await;
    cleaned(&api).await;
    assert_eq!(status(&api, &fresh).await.as_deref(), Some("pending"));
    assert_eq!(status(&api, &expiring).await.as_deref(), Some("expired"));
    // Expired more than 7 days ago: the first run marks it, so it is deleted too
    assert_eq!(status(&api, &old).await, None);
    assert_eq!(status(&api, &accepted).await.as_deref(), Some("accepted"));
}

#[tokio::test]
async fn cleanup_deletes_tokens_expired_for_a_week() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    api.signin(&owner.email, PASSWORD).await;
    let user = &owner.user_id;
    let user = uuid::Uuid::parse_str(user).unwrap();
    // All but the newest token expired 8 days ago
    let tokens = refresh_token::Entity::find()
        .filter(refresh_token::Column::UserId.eq(user))
        .order_by_desc(refresh_token::Column::CreatedAt)
        .all(&api.admin)
        .await
        .unwrap();
    refresh_token::Entity::update_many()
        .col_expr(
            refresh_token::Column::ExpiresAt,
            Expr::val(Utc::now() - Duration::days(8)),
        )
        .filter(refresh_token::Column::Id.is_in(tokens.iter().skip(1).map(|t| t.id)))
        .exec(&api.admin)
        .await
        .unwrap();
    cleaned(&api).await;
    let count = refresh_token::Entity::find()
        .filter(refresh_token::Column::UserId.eq(user))
        .count(&api.admin)
        .await
        .unwrap();
    assert_eq!(count, 1);
}

// With several replicas, a run is skipped while another one holds the job's lock
#[tokio::test]
async fn cleanup_skips_while_another_replica_runs_it() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let expiring = email("vencendo");
    api.invite(&owner, &expiring, "seller").await;
    // Locked before it expires, so the cleanups of the other tests cannot expire it either
    let other = api.admin.begin().await.unwrap();
    decisao::core::db::select_expr(
        &other,
        Func::cust("pg_advisory_xact_lock")
            .arg(mail::CLEANUP_LOCK)
            .into(),
    )
    .await
    .unwrap();
    expire(&api, &expiring, Duration::hours(1), false).await;
    mail::cleanup(&api.state.db).await.unwrap();
    assert_eq!(status(&api, &expiring).await.as_deref(), Some("pending"));
    other.rollback().await.unwrap();
    mail::cleanup(&api.state.db).await.unwrap();
    assert_eq!(status(&api, &expiring).await.as_deref(), Some("expired"));
}
