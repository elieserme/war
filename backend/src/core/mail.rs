//! E-mails (03 §11): written to email_outbox in the business transaction, so one is sent only
//! if that commits, and the worker sends them with retries even if SMTP is down.

use sea_orm::sea_query::{Expr, ExprTrait, Func, LockBehavior, LockType};
use sea_orm::{
    ActiveValue::Set, ColumnTrait, DbErr, EntityTrait, QueryFilter, QueryOrder, QuerySelect,
};

use crate::entities::global::{email_outbox, invitation, password_reset_token, refresh_token};

use super::db::{self, Db, DbConn};
use std::collections::BTreeMap;
use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, Ordering};

use async_trait::async_trait;
use lettre::message::{Mailbox, MultiPart};
use lettre::transport::smtp::authentication::Credentials;
use lettre::{AsyncSmtpTransport, AsyncTransport, Message, Tokio1Executor};

use super::audit::Tx;
use super::ids;
use super::problem::ApiResult;
use super::settings::Settings;

/// While set (by seed-demo), the e-mails wait a century, so the worker of another process
/// never sends them before the seed deletes them
pub static HELD: AtomicBool = AtomicBool::new(false);

/// Adds an e-mail to send after the commit of tx
pub async fn enqueue(
    tx: &mut Tx,
    company_id: Option<&str>,
    to: &str,
    template: &str,
    payload: BTreeMap<&str, String>,
) -> ApiResult<()> {
    let now = tx.now;
    let send_after = if HELD.load(Ordering::Relaxed) {
        now + chrono::Duration::days(36500)
    } else {
        now
    };
    email_outbox::Entity::insert(email_outbox::ActiveModel {
        id: Set(ids::new_id()),
        company_id: Set(company_id.map(str::to_string)),
        to_email: Set(to.to_string()),
        template: Set(template.to_string()),
        payload: Set(serde_json::to_value(&payload).unwrap_or_default()),
        status: Set("pending".into()),
        attempts: Set(0),
        send_after: Set(send_after),
        created_at: Set(now),
        ..Default::default()
    })
    .exec_without_returning(tx.db())
    .await?;
    Ok(())
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct MailMessage {
    pub to: String,
    pub subject: String,
    pub text: String,
    pub html: String,
}

fn escape(value: &str) -> String {
    value
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
}

fn mail(
    to: &str,
    subject: String,
    greeting: &str,
    text: String,
    action: &str,
    link: &str,
) -> MailMessage {
    let html = format!(
        "<p>{}</p><p>{}</p><p><a href=\"{}\">{}</a></p>",
        escape(greeting),
        escape(&text),
        escape(link),
        escape(action)
    );
    MailMessage {
        to: to.into(),
        subject,
        text: format!("{greeting}\n\n{text}\n\n{action}: {link}\n"),
        html,
    }
}

/// The e-mails of email_outbox.template, in Portuguese, as text and HTML
pub fn render(
    template: &str,
    to: &str,
    payload: &BTreeMap<String, String>,
) -> Result<MailMessage, String> {
    let get = |key: &str| payload.get(key).cloned().unwrap_or_default();
    let name = get("name");
    let greeting = if name.trim().is_empty() {
        "Olá,".to_string()
    } else {
        format!("Olá, {name},")
    };
    let link = get("link");
    Ok(match template {
        "welcome" => mail(
            to,
            format!("Bem-vindo à {}", get("company")),
            &greeting,
            format!(
                "A empresa {} foi criada e você já pode usar o sistema.",
                get("company")
            ),
            "Acessar",
            &link,
        ),
        "invite" => mail(
            to,
            format!("Convite para {}", get("company")),
            &greeting,
            format!(
                "Você foi convidado para fazer parte de {}. O convite vale por {} horas.",
                get("company"),
                get("hours")
            ),
            "Aceitar o convite",
            &link,
        ),
        "reset_password" => mail(
            to,
            "Redefinição de senha".to_string(),
            &greeting,
            format!(
                "Recebemos um pedido para redefinir a sua senha. O link vale por {} minutos. Se não foi você, ignore este e-mail.",
                get("minutes")
            ),
            "Redefinir a senha",
            &link,
        ),
        other => return Err(format!("Unknown e-mail template {other}")),
    })
}

#[async_trait]
pub trait Mailer: Send + Sync {
    async fn send(&self, message: &MailMessage) -> Result<(), String>;
}

/// MAIL_MOCK=true: e-mails are kept in memory (tests and development)
#[derive(Default)]
pub struct MockMailer {
    pub sent: Mutex<Vec<MailMessage>>,
}

#[async_trait]
impl Mailer for MockMailer {
    async fn send(&self, message: &MailMessage) -> Result<(), String> {
        tracing::info!(to = %message.to, subject = %message.subject, "E-mail (mock)");
        self.sent
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .push(message.clone());
        Ok(())
    }
}

pub struct SmtpMailer {
    transport: AsyncSmtpTransport<Tokio1Executor>,
    from: Mailbox,
}

impl SmtpMailer {
    pub fn new(settings: &Settings) -> Result<Self, String> {
        let mut builder = if settings.smtp_tls {
            AsyncSmtpTransport::<Tokio1Executor>::starttls_relay(&settings.smtp_host)
                .map_err(|e| format!("SMTP: {e}"))?
        } else {
            AsyncSmtpTransport::<Tokio1Executor>::builder_dangerous(&settings.smtp_host)
        }
        .port(settings.smtp_port);
        if let Some(user) = &settings.smtp_username {
            builder = builder.credentials(Credentials::new(
                user.clone(),
                settings.smtp_password.clone().unwrap_or_default(),
            ));
        }
        let from = settings
            .mail_from
            .parse()
            .map_err(|e| format!("MAIL_FROM: {e}"))?;
        Ok(SmtpMailer {
            transport: builder.build(),
            from,
        })
    }
}

#[async_trait]
impl Mailer for SmtpMailer {
    async fn send(&self, message: &MailMessage) -> Result<(), String> {
        let email = Message::builder()
            .from(self.from.clone())
            .to(message.to.parse().map_err(|e| format!("to: {e}"))?)
            .subject(&message.subject)
            .multipart(MultiPart::alternative_plain_html(
                message.text.clone(),
                message.html.clone(),
            ))
            .map_err(|e| e.to_string())?;
        self.transport
            .send(email)
            .await
            .map_err(|e| e.to_string())?;
        Ok(())
    }
}

// Advisory lock keys of the jobs (pg_try_advisory_xact_lock)
pub const SEND_LOCK: i64 = 1_001;
pub const CLEANUP_LOCK: i64 = 1_002;
const MAX_ATTEMPTS: i16 = 5;
const BATCH: i64 = 20;

/// False when another replica runs the job; released at the end of the transaction
pub async fn lock(conn: &DbConn, key: i64) -> Result<bool, DbErr> {
    let row = db::select_expr(
        conn,
        Func::cust("pg_try_advisory_xact_lock").arg(key).into(),
    )
    .await?;
    match row {
        Some(row) => row.try_get_by_index(0),
        None => Ok(false),
    }
}

/// Sends the pending e-mails (02 §12). Rows are claimed with FOR UPDATE SKIP LOCKED; a
/// failure is retried with a growing delay (1 min, 2 min, ...), up to 5 attempts.
pub async fn send_pending(db: &Db, mailer: &dyn Mailer) -> Result<usize, DbErr> {
    let tx = db.global().await?;
    if !lock(&tx, SEND_LOCK).await? {
        return Ok(0);
    }
    let rows = email_outbox::Entity::find()
        .filter(email_outbox::Column::Status.eq("pending"))
        .filter(Expr::col(email_outbox::Column::SendAfter).lte(Expr::current_timestamp()))
        .order_by_asc(email_outbox::Column::SendAfter)
        .limit(BATCH as u64)
        .lock_with_behavior(LockType::Update, LockBehavior::SkipLocked)
        .all(&*tx)
        .await?;
    let count = rows.len();
    for row in rows {
        let (id, to, template, attempts) = (row.id, row.to_email, row.template, row.attempts);
        let payload: BTreeMap<String, String> =
            serde_json::from_value(row.payload).map_err(|e| DbErr::Type(e.to_string()))?;
        let result = match render(&template, &to, &payload) {
            Ok(message) => mailer.send(&message).await,
            Err(e) => Err(e),
        };
        match result {
            Ok(()) => {
                email_outbox::Entity::update_many()
                    .col_expr(email_outbox::Column::Status, Expr::val("sent"))
                    .col_expr(email_outbox::Column::SentAt, Expr::current_timestamp())
                    .col_expr(email_outbox::Column::Attempts, Expr::val(attempts + 1))
                    .filter(email_outbox::Column::Id.eq(id))
                    .exec(&*tx)
                    .await?;
            }
            Err(error) => {
                let attempt = attempts + 1;
                tracing::warn!("E-mail {id} ({template}) failed, attempt {attempt}: {error}");
                let status = if attempt >= MAX_ATTEMPTS {
                    "failed"
                } else {
                    "pending"
                };
                // Waits a minute more per attempt
                email_outbox::Entity::update_many()
                    .col_expr(email_outbox::Column::Status, Expr::val(status))
                    .col_expr(email_outbox::Column::Attempts, Expr::val(attempt))
                    .col_expr(email_outbox::Column::LastError, Expr::val(error))
                    .col_expr(
                        email_outbox::Column::SendAfter,
                        Expr::val(
                            chrono::Utc::now() + chrono::Duration::minutes(i64::from(attempt)),
                        ),
                    )
                    .filter(email_outbox::Column::Id.eq(id))
                    .exec(&*tx)
                    .await?;
            }
        }
    }
    tx.commit().await?;
    Ok(count)
}

/// Tokens and invitations expired for more than 7 days; false when another replica holds
/// the lock and runs it
pub async fn cleanup(db: &Db) -> Result<bool, DbErr> {
    let tx = db.global().await?;
    let locked = lock(&tx, CLEANUP_LOCK).await?;
    if locked {
        let week_ago = || Expr::val(chrono::Utc::now() - chrono::Duration::days(7));
        refresh_token::Entity::delete_many()
            .filter(Expr::col(refresh_token::Column::ExpiresAt).lt(week_ago()))
            .exec(&*tx)
            .await?;
        password_reset_token::Entity::delete_many()
            .filter(Expr::col(password_reset_token::Column::ExpiresAt).lt(week_ago()))
            .exec(&*tx)
            .await?;
        invitation::Entity::update_many()
            .col_expr(invitation::Column::Status, Expr::val("expired"))
            .filter(invitation::Column::Status.eq("pending"))
            .filter(Expr::col(invitation::Column::ExpiresAt).lt(Expr::current_timestamp()))
            .exec(&*tx)
            .await?;
        // Accepted and revoked invitations stay, as the record of who joined or was turned away
        invitation::Entity::delete_many()
            .filter(invitation::Column::Status.eq("expired"))
            .filter(Expr::col(invitation::Column::ExpiresAt).lt(week_ago()))
            .exec(&*tx)
            .await?;
    }
    tx.commit().await?;
    Ok(locked)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn templates() {
        let payload = BTreeMap::from([
            ("name".to_string(), "Ana".to_string()),
            ("company".to_string(), "Loja <A>".to_string()),
            ("link".to_string(), "http://x/?a=1&b=2".to_string()),
        ]);
        let message = render("welcome", "a@b.com", &payload).unwrap();
        assert_eq!(message.subject, "Bem-vindo à Loja <A>");
        assert!(
            message
                .text
                .starts_with("Olá, Ana,\n\nA empresa Loja <A> foi criada")
        );
        assert!(message.html.contains("Loja &lt;A&gt;"));
        assert!(message.html.contains("href=\"http://x/?a=1&amp;b=2\""));
        assert!(render("nope", "a@b.com", &payload).is_err());
    }
}
