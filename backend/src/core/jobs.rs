//! The background jobs of every replica: the e-mail outbox every 10 s and the cleanup of
//! expired tokens and quotes every hour. Advisory locks keep a job to one replica at a time.

use std::time::Duration;

use super::mail;
use crate::state::AppState;

pub fn start(state: AppState) {
    let sender = state.clone();
    tokio::spawn(async move {
        let mut tick = tokio::time::interval(Duration::from_secs(10));
        loop {
            tick.tick().await;
            if let Err(e) = mail::send_pending(&sender.db, sender.mailer.as_ref()).await {
                tracing::warn!("E-mail outbox: {e}");
            }
        }
    });
    tokio::spawn(async move {
        let mut tick = tokio::time::interval(Duration::from_secs(3600));
        loop {
            tick.tick().await;
            if let Err(e) = mail::cleanup(&state.db).await {
                tracing::warn!("Cleanup: {e}");
            }
            if let Err(e) = crate::sales::expire_quotes(&state.db).await {
                tracing::warn!("Quote expiry: {e}");
            }
        }
    });
}
