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

// ---- The delivery ----

use std::collections::HashMap;
use std::sync::{Arc, Mutex};

use lettre::message::{Mailbox, MultiPart};
use lettre::transport::smtp::authentication::Credentials;
use lettre::{AsyncSmtpTransport, AsyncTransport, Tokio1Executor};
use sea_orm::{DatabaseConnection, TransactionTrait};

use crate::stock::stmt;

/// Advisory lock keys of the jobs (pg_try_advisory_xact_lock), as the Go API
pub const SEND_LOCK: i64 = 1_001;
pub const CLEANUP_LOCK: i64 = 1_002;
pub const RETENTION_LOCK: i64 = 1_003;
const MAX_ATTEMPTS: i16 = 5;
const SEND_BATCH: i64 = 20;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Message {
    pub to: String,
    pub subject: String,
    pub text: String,
    pub html: String,
}

fn escape(text: &str) -> String {
    text.replace('&', "&amp;").replace('<', "&lt;").replace('>', "&gt;").replace('"', "&#34;").replace('\'', "&#39;")
}

fn compose(to: &str, subject: String, greeting: &str, text: String, action: &str, link: &str) -> Message {
    Message {
        to: to.to_string(), subject,
        text: format!("{greeting}\n\n{text}\n\n{action}: {link}\n"),
        html: format!("<p>{}</p><p>{}</p><p><a href=\"{}\">{}</a></p>", escape(greeting), escape(&text), escape(link), escape(action)),
    }
}

/// The e-mail of email_outbox.template, in Portuguese, as text and HTML
pub fn render(template: &str, to: &str, payload: &HashMap<String, String>) -> Option<Message> {
    let get = |key: &str| payload.get(key).map(String::as_str).unwrap_or("");
    let greeting = match get("name").trim() {
        "" => "Olá,".to_string(),
        _ => format!("Olá, {},", get("name")),
    };
    let link = get("link");
    Some(match template {
        "welcome" => compose(to, format!("Bem-vindo à {}", get("company")), &greeting,
            format!("A empresa {} foi criada e você já pode usar o sistema.", get("company")), "Acessar", link),
        "invite" => compose(to, format!("Convite para {}", get("company")), &greeting,
            format!("Você foi convidado para fazer parte de {}. O convite vale por {} horas.", get("company"), get("hours")),
            "Aceitar o convite", link),
        "reset_password" => compose(to, "Redefinição de senha".into(), &greeting,
            format!("Recebemos um pedido para redefinir a sua senha. O link vale por {} minutos. Se não foi você, ignore este e-mail.",
                get("minutes")), "Redefinir a senha", link),
        "company_inactive" => compose(to, format!("{} será excluída em {} dias", get("company"), get("days")), &greeting,
            format!("Ninguém entra em {} há {} dias. Se ninguém entrar até {}, a empresa e todos os seus dados serão excluídos e não \
                poderão ser recuperados. Para mantê-la, basta entrar no sistema.", get("company"), get("inactiveDays"), get("deleteOn")),
            "Entrar", link),
        _ => return None,
    })
}

/// What the SMTP of the settings is (SMTP_* and MAIL_FROM)
pub struct SmtpSettings {
    pub host: String,
    pub port: u16,
    pub username: String,
    pub password: String,
    pub tls: bool,
    pub from: String,
}

/// Who sends the e-mails: SMTP (with STARTTLS when SMTP_TLS), or kept in memory (MAIL_MOCK:
/// tests and development)
#[derive(Clone)]
pub enum Mailer {
    Mock(Arc<Mutex<Vec<Message>>>),
    Smtp { transport: Box<AsyncSmtpTransport<Tokio1Executor>>, from: Mailbox },
}

impl Mailer {
    pub fn mock() -> Mailer {
        Mailer::Mock(Arc::default())
    }

    pub fn smtp(s: &SmtpSettings) -> std::result::Result<Mailer, String> {
        let from: Mailbox = s.from.parse().map_err(|e| format!("MAIL_FROM: {e}"))?;
        let builder = if s.tls {
            AsyncSmtpTransport::<Tokio1Executor>::starttls_relay(&s.host).map_err(|e| format!("SMTP_HOST: {e}"))?
        } else {
            AsyncSmtpTransport::<Tokio1Executor>::builder_dangerous(&s.host)
        };
        let mut builder = builder.port(s.port).timeout(Some(std::time::Duration::from_secs(30)));
        if !s.username.is_empty() {
            builder = builder.credentials(Credentials::new(s.username.clone(), s.password.clone()));
        }
        Ok(Mailer::Smtp { transport: Box::new(builder.build()), from })
    }

    /// The e-mails sent by the mock
    pub fn sent(&self) -> Vec<Message> {
        match self {
            Mailer::Mock(sent) => sent.lock().expect("mail").clone(),
            Mailer::Smtp { .. } => Vec::new(),
        }
    }

    pub async fn send(&self, m: &Message) -> std::result::Result<(), String> {
        match self {
            Mailer::Mock(sent) => {
                tracing::info!(to = m.to, subject = m.subject, "E-mail (mock)");
                sent.lock().expect("mail").push(m.clone());
                Ok(())
            }
            Mailer::Smtp { transport, from } => {
                let to: Mailbox = m.to.parse().map_err(|e| format!("to: {e}"))?;
                let email = lettre::Message::builder().from(from.clone()).to(to).subject(&m.subject)
                    .multipart(MultiPart::alternative_plain_html(m.text.clone(), m.html.clone()))
                    .map_err(|e| e.to_string())?;
                transport.send(email).await.map(|_| ()).map_err(|e| e.to_string())
            }
        }
    }
}

/// Whether this transaction holds the lock of the job (another replica may run it)
pub(crate) async fn try_lock(txn: &impl ConnectionTrait, key: i64) -> Result<bool, DbErr> {
    let row = txn.query_one_raw(stmt("select pg_try_advisory_xact_lock($1)", vec![key.into()])).await?;
    Ok(row.map(|r| r.try_get_by_index::<bool>(0)).transpose()?.unwrap_or(false))
}

/// Sends the pending e-mails (02 §12): rows claimed with FOR UPDATE SKIP LOCKED; a failure is
/// retried with a growing delay (1 min, 2 min, ...), up to 5 attempts. Answers how many were
/// tried
pub async fn send_pending(db: &DatabaseConnection, mailer: &Mailer) -> Result<usize, DbErr> {
    let txn = db.begin().await?;
    if !try_lock(&txn, SEND_LOCK).await? {
        return Ok(0);
    }
    let rows = txn.query_all_raw(stmt("select id, to_email, template, payload, attempts from email_outbox \
        where status = 'pending' and send_after <= now() order by send_after limit $1 for update skip locked", vec![SEND_BATCH.into()])).await?;
    let count = rows.len();
    for row in rows {
        let id: Uuid = row.try_get_by_index(0)?;
        let to: String = row.try_get_by_index(1)?;
        let template: String = row.try_get_by_index(2)?;
        let payload: HashMap<String, String> = serde_json::from_value(row.try_get_by_index(3)?).unwrap_or_default();
        let attempt = row.try_get_by_index::<i16>(4)? + 1;
        let sent = match render(&template, &to, &payload) {
            Some(message) => mailer.send(&message).await,
            None => Err(format!("unknown e-mail template {template}")),
        };
        match sent {
            Ok(()) => {
                txn.execute_raw(stmt("update email_outbox set status = 'sent', sent_at = now(), attempts = $1 where id = $2",
                    vec![attempt.into(), id.into()])).await?;
            }
            Err(e) => {
                tracing::warn!(%id, template, attempt, error = e, "E-mail failed");
                let status = if attempt >= MAX_ATTEMPTS { "failed" } else { "pending" };
                txn.execute_raw(stmt("update email_outbox set status = $1, attempts = $2, last_error = $3, \
                    send_after = now() + make_interval(mins => $5) where id = $4",
                    vec![status.into(), attempt.into(), e.into(), id.into(), (attempt as i32).into()])).await?;
            }
        }
    }
    txn.commit().await?;
    Ok(count)
}
