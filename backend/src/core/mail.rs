use anyhow::{Context, Result};
use lettre::{
    AsyncSmtpTransport, AsyncTransport, Message, Tokio1Executor,
    message::{Mailbox, MultiPart, SinglePart},
    transport::smtp::authentication::Credentials,
};
use serde_json::Value;
use sqlx::{PgExecutor, PgPool};
use uuid::Uuid;

use crate::core::{config::Settings, ids::{new_id, now_utc}};

/// Transactional e-mail outbox + SMTP/Mock mailer.
#[derive(Clone)]
pub struct Mailer {
    mock: bool,
    from: String,
    smtp_host: String,
    smtp_port: u16,
    smtp_username: String,
    smtp_password: String,
    smtp_tls: bool,
}

impl Mailer {
    pub fn from_settings(s: &Settings) -> Self {
        Self {
            mock: s.mail_mock,
            from: s.mail_from.clone(),
            smtp_host: s.smtp_host.clone(),
            smtp_port: s.smtp_port,
            smtp_username: s.smtp_username.clone(),
            smtp_password: s.smtp_password.clone(),
            smtp_tls: s.smtp_tls,
        }
    }

    /// Inserts an outbox row inside the caller's DB transaction (`email_outbox`).
    pub async fn enqueue<'e, E>(
        executor: E,
        tenant_id: Option<&str>,
        to_email: &str,
        template: &str,
        payload: &Value,
    ) -> Result<Uuid, sqlx::Error>
    where
        E: PgExecutor<'e>,
    {
        let id = new_id();
        let now = now_utc();
        sqlx::query(
            r#"
            INSERT INTO public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
            VALUES ($1, $2, $3, $4, $5, 'pending', 0, $6, $6)
            "#,
        )
        .bind(id)
        .bind(tenant_id)
        .bind(to_email)
        .bind(template)
        .bind(payload)
        .bind(now)
        .execute(executor)
        .await?;
        Ok(id)
    }

    pub async fn send_raw(&self, to: &str, subject: &str, text: &str, html: &str) -> Result<()> {
        if self.mock {
            tracing::info!(to = %to, subject = %subject, "mock email sent");
            return Ok(());
        }
        let from_mb: Mailbox = self.from.parse().context("parse MAIL_FROM")?;
        let to_mb: Mailbox = to.parse().context("parse recipient email")?;
        let email = Message::builder()
            .from(from_mb)
            .to(to_mb)
            .subject(subject)
            .multipart(
                MultiPart::alternative()
                    .singlepart(SinglePart::plain(text.to_string()))
                    .singlepart(SinglePart::html(html.to_string())),
            )
            .context("build email message")?;

        let mut builder = if self.smtp_tls {
            AsyncSmtpTransport::<Tokio1Executor>::starttls_relay(&self.smtp_host)?
        } else {
            AsyncSmtpTransport::<Tokio1Executor>::builder_dangerous(&self.smtp_host)
        };
        builder = builder.port(self.smtp_port);
        if !self.smtp_username.is_empty() {
            builder = builder.credentials(Credentials::new(
                self.smtp_username.clone(),
                self.smtp_password.clone(),
            ));
        }
        builder.build().send(email).await.context("SMTP send failed")?;
        Ok(())
    }

    /// Claims pending outbox rows in a short transaction (5 min lease), sends outside DB tx, updates status.
    pub async fn flush_pending(&self, pool: &PgPool) -> Result<usize> {
        let mut tx = pool.begin().await?;
        let rows: Vec<(Uuid, String, String, Value, i16)> = sqlx::query_as(
            r#"
            SELECT id, to_email, template, payload, attempts
            FROM public.email_outbox
            WHERE status = 'pending' AND send_after <= now()
            ORDER BY send_after, created_at
            LIMIT 25
            FOR UPDATE SKIP LOCKED
            "#,
        )
        .fetch_all(&mut *tx)
        .await?;

        if rows.is_empty() {
            tx.rollback().await?;
            return Ok(0);
        }

        let ids: Vec<Uuid> = rows.iter().map(|r| r.0).collect();
        sqlx::query(
            "UPDATE public.email_outbox SET send_after = now() + interval '5 minutes' WHERE id = ANY($1)",
        )
        .bind(&ids)
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;

        let mut sent = 0usize;
        for (id, to_email, template, payload, attempts) in rows {
            let subject = payload
                .get("subject")
                .and_then(|v| v.as_str())
                .unwrap_or(&template)
                .to_string();
            let text = payload
                .get("text")
                .and_then(|v| v.as_str())
                .map(ToOwned::to_owned)
                .unwrap_or_else(|| payload.to_string());
            let html = format!("<pre>{}</pre>", text);

            match self.send_raw(&to_email, &subject, &text, &html).await {
                Ok(()) => {
                    sent += 1;
                    let _ = sqlx::query(
                        "UPDATE public.email_outbox SET status = 'sent', sent_at = now(), last_error = NULL WHERE id = $1",
                    )
                    .bind(id)
                    .execute(pool)
                    .await;
                }
                Err(err) => {
                    let next_attempts = attempts + 1;
                    let status = if next_attempts >= 5 { "failed" } else { "pending" };
                    let backoff_secs = (30i64 * (1i64 << next_attempts.min(6))).min(3600);
                    let _ = sqlx::query(
                        "UPDATE public.email_outbox SET status = $2, attempts = $3, last_error = $4, send_after = now() + make_interval(secs => $5) WHERE id = $1",
                    )
                    .bind(id)
                    .bind(status)
                    .bind(next_attempts)
                    .bind(err.to_string())
                    .bind(backoff_secs as f64)
                    .execute(pool)
                    .await;
                }
            }
        }
        Ok(sent)
    }
}
