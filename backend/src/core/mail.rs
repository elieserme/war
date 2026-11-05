//! E-mails (03 §11): written to email_outbox in the business transaction, so one is sent only
//! if that commits, and the worker sends them with retries even if SMTP is down.

use sea_orm::DbErr;

use super::db::{self, Db, DbConn};
use std::collections::BTreeMap;
use std::sync::Mutex;
use std::sync::atomic::{AtomicBool, Ordering};

use async_trait::async_trait;
use lettre::message::{Mailbox, MultiPart};
use lettre::transport::smtp::authentication::Credentials;
use lettre::{AsyncSmtpTransport, AsyncTransport, Message, Tokio1Executor};
use sqlx::{Row};
use uuid::Uuid;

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
    db::query(
        "insert into email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
         values ($1, $2, $3, $4, $5, 'pending', 0, $7, $6)",
    )
    .bind(ids::new_id())
    .bind(company_id)
    .bind(to)
    .bind(template)
    .bind(db::json(&payload))
    .bind(now)
    .bind(send_after)
    .execute(tx.db())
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
    db::query_scalar("select pg_try_advisory_xact_lock($1)")
        .bind(key)
        .fetch_one(conn)
        .await
}

/// Sends the pending e-mails (02 §12). Rows are claimed with FOR UPDATE SKIP LOCKED; a
/// failure is retried with a growing delay (1 min, 2 min, ...), up to 5 attempts.
pub async fn send_pending(db: &Db, mailer: &dyn Mailer) -> Result<usize, DbErr> {
    let tx = db.global().await?;
    if !lock(&tx, SEND_LOCK).await? {
        return Ok(0);
    }
    let rows = db::query(
        "select id, to_email, template, payload, attempts from email_outbox
         where status = 'pending' and send_after <= now() order by send_after limit $1 for update skip locked",
    )
    .bind(BATCH)
    .fetch_all(&tx)
    .await?;
    let count = rows.len();
    for row in rows {
        let id: Uuid = row.try_get(0).map_err(db::row_err)?;
        let to: String = row.try_get(1).map_err(db::row_err)?;
        let template: String = row.try_get(2).map_err(db::row_err)?;
        let payload: sqlx::types::Json<BTreeMap<String, String>> = row.try_get(3).map_err(db::row_err)?;
        let attempts: i16 = row.try_get(4).map_err(db::row_err)?;
        let result = match render(&template, &to, &payload.0) {
            Ok(message) => mailer.send(&message).await,
            Err(e) => Err(e),
        };
        match result {
            Ok(()) => {
                db::query("update email_outbox set status = 'sent', sent_at = now(), attempts = $1 where id = $2")
                    .bind(attempts + 1)
                    .bind(id)
                    .execute(&tx)
                    .await?;
            }
            Err(error) => {
                let attempt = attempts + 1;
                tracing::warn!("E-mail {id} ({template}) failed, attempt {attempt}: {error}");
                db::query(
                    "update email_outbox set status = $1, attempts = $2, last_error = $3,
                     send_after = now() + make_interval(mins => $2::int) where id = $4",
                )
                .bind(if attempt >= MAX_ATTEMPTS {
                    "failed"
                } else {
                    "pending"
                })
                .bind(attempt)
                .bind(error)
                .bind(id)
                .execute(&tx)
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
        for sql in [
            "delete from refresh_token where expires_at < now() - interval '7 days'",
            "delete from password_reset_token where expires_at < now() - interval '7 days'",
            "update invitation set status = 'expired' where status = 'pending' and expires_at < now()",
            // Accepted and revoked invitations stay, as the record of who joined or was turned away
            "delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'",
        ] {
            db::query(sql).execute(&tx).await?;
        }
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
