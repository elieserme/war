// The e-mail outbox and the hourly cleanup of expired tokens and invitations (02 §12)

use decisao::core::mail::{self, MockMailer};

use crate::support::*;

// Runs the cleanup, waiting while another test holds its lock
async fn cleaned(api: &Api) {
    while !mail::cleanup(&api.state.db).await.unwrap() {
        tokio::time::sleep(std::time::Duration::from_millis(50)).await;
    }
}

async fn status(api: &Api, email: &str) -> Option<String> {
    sqlx::query_scalar("select status from invitation where email = $1")
        .bind(email.to_lowercase())
        .fetch_optional(&api.admin)
        .await
        .unwrap()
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
    let sent: String = sqlx::query_scalar(
        "select status from email_outbox where to_email = $1 and template = 'welcome'",
    )
    .bind(&owner.email)
    .fetch_one(&api.admin)
    .await
    .unwrap();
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
    sqlx::query(
        "insert into email_outbox (id, to_email, template, payload, send_after, created_at) values ($1, $2, 'nope', '{}', now(), now())",
    )
    .bind(uuid::Uuid::now_v7())
    .bind(&owner.email)
    .execute(&api.admin)
    .await
    .unwrap();
    while mail::send_pending(&api.state.db, &mailer).await.unwrap() > 0 {}
    let (attempts, later): (i16, bool) = sqlx::query_as(
        "select attempts, send_after > now() from email_outbox where to_email = $1 and template = 'nope'",
    )
    .bind(&owner.email)
    .fetch_one(&api.admin)
    .await
    .unwrap();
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
    api.execute(&format!(
        "update invitation set expires_at = now() - interval '1 hour' where email = '{expiring}'"
    ))
    .await;
    api.execute(&format!(
        "update invitation set expires_at = now() - interval '8 days' where email = '{old}'"
    ))
    .await;
    api.execute(&format!("update invitation set status = 'accepted', expires_at = now() - interval '30 days' where email = '{accepted}'")).await;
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
    api.execute(&format!(
        "update refresh_token set expires_at = now() - interval '8 days' where user_id = '{user}'
         and created_at < (select max(created_at) from refresh_token where user_id = '{user}')"
    ))
    .await;
    cleaned(&api).await;
    let count: i64 = sqlx::query_scalar(sqlx::AssertSqlSafe(format!(
        "select count(*) from refresh_token where user_id = '{user}'"
    )))
    .fetch_one(&api.admin)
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
    let mut other = api.admin.begin().await.unwrap();
    sqlx::query("select pg_advisory_xact_lock($1)")
        .bind(mail::CLEANUP_LOCK)
        .execute(&mut *other)
        .await
        .unwrap();
    api.execute(&format!(
        "update invitation set expires_at = now() - interval '1 hour' where email = '{expiring}'"
    ))
    .await;
    mail::cleanup(&api.state.db).await.unwrap();
    assert_eq!(status(&api, &expiring).await.as_deref(), Some("pending"));
    other.rollback().await.unwrap();
    mail::cleanup(&api.state.db).await.unwrap();
    assert_eq!(status(&api, &expiring).await.as_deref(), Some("expired"));
}
