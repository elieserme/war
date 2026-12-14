use std::collections::HashSet;
use std::sync::Arc;
use std::time::Duration;

use reqwest::Client;
use serde::{Deserialize, Serialize};
use sqlx::PgPool;
use tokio::sync::watch;

use crate::core::config::Settings;

use super::hub::ChangeHub;

const PUSH_BATCH: usize = 100;
const PUSH_GATHER: Duration = Duration::from_secs(2);

#[derive(Serialize)]
struct ExpoMessage<'a> {
    to: &'a str,
    #[serde(rename = "_contentAvailable")]
    content_available: bool,
    priority: &'a str,
    data: ExpoData,
}

#[derive(Serialize)]
struct ExpoData {
    sync: bool,
}

#[derive(Deserialize)]
struct ExpoResponse {
    data: Vec<ExpoTicket>,
}

#[derive(Deserialize)]
struct ExpoTicket {
    status: String,
    details: Option<ExpoTicketDetails>,
}

#[derive(Deserialize)]
struct ExpoTicketDetails {
    error: Option<String>,
}

/// Background worker that listens to `ChangeHub` and dispatches silent Expo Push wakeups
/// to active mobile devices with a 5-minute atomic cooldown per device.
pub async fn run_push_worker(
    db: PgPool,
    hub: Arc<ChangeHub>,
    settings: Settings,
    mut shutdown: watch::Receiver<bool>,
) {
    if settings.expo_push_access_token.is_empty() && settings.expo_push_url.is_empty() {
        return;
    }
    let url = if settings.expo_push_url.is_empty() {
        "https://exp.host/--/api/v2/push/send".to_string()
    } else {
        settings.expo_push_url.clone()
    };
    let client = match Client::builder().timeout(Duration::from_secs(15)).build() {
        Ok(c) => c,
        Err(err) => {
            tracing::warn!(error = %err, "could not build Expo push HTTP client");
            return;
        }
    };

    let mut rx = hub.subscribe();
    let mut pending_tenants: HashSet<String> = HashSet::new();
    let mut flush_timer = tokio::time::interval(PUSH_GATHER);
    flush_timer.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Skip);

    loop {
        tokio::select! {
            ev = rx.recv() => {
                match ev {
                    Ok(change) => {
                        pending_tenants.insert(change.tenant);
                    }
                    Err(tokio::sync::broadcast::error::RecvError::Lagged(_)) => {}
                    Err(tokio::sync::broadcast::error::RecvError::Closed) => break,
                }
            }
            _ = flush_timer.tick() => {
                if pending_tenants.is_empty() {
                    continue;
                }
                let batch: Vec<String> = pending_tenants.drain().collect();
                for tenant in batch {
                    if let Err(err) = push_tenant(&db, &client, &url, &settings.expo_push_access_token, &tenant).await {
                        tracing::warn!(tenant = %tenant, error = %err, "expo push wakeup failed");
                    }
                }
            }
            _ = shutdown.changed() => break,
        }
    }
}

async fn push_tenant(
    db: &PgPool,
    client: &Client,
    url: &str,
    access_token: &str,
    tenant: &str,
) -> anyhow::Result<()> {
    // Atomically claim mobile devices due for a wakeup (5 minute cooldown)
    let tokens: Vec<String> = sqlx::query_scalar(
        r#"
        UPDATE public.sync_device
        SET pushed_at = now()
        WHERE tenant_id = $1
          AND revoked_at IS NULL
          AND push_token IS NOT NULL
          AND push_token <> ''
          AND platform IN ('ios', 'android')
          AND (pushed_at IS NULL OR pushed_at <= now() - interval '5 minutes')
        RETURNING push_token
        "#,
    )
    .bind(tenant)
    .fetch_all(db)
    .await?;

    if tokens.is_empty() {
        return Ok(());
    }

    for chunk in tokens.chunks(PUSH_BATCH) {
        let messages: Vec<ExpoMessage<'_>> = chunk
            .iter()
            .map(|t| ExpoMessage {
                to: t.as_str(),
                content_available: true,
                priority: "high",
                data: ExpoData { sync: true },
            })
            .collect();

        let mut req = client
            .post(url)
            .header("Accept", "application/json")
            .header("Content-Type", "application/json")
            .json(&messages);
        if !access_token.is_empty() {
            req = req.bearer_auth(access_token);
        }
        let resp = req.send().await?;
        if !resp.status().is_success() {
            tracing::warn!(status = %resp.status(), tenant = %tenant, "Expo push non-2xx response");
            continue;
        }
        if let Ok(parsed) = resp.json::<ExpoResponse>().await {
            let mut stale = Vec::new();
            for (token, ticket) in chunk.iter().zip(parsed.data.iter()) {
                if ticket.status == "error"
                    && ticket
                        .details
                        .as_ref()
                        .and_then(|d| d.error.as_deref())
                        == Some("DeviceNotRegistered")
                {
                    stale.push(token.clone());
                }
            }
            if !stale.is_empty() {
                let _ = sqlx::query(
                    "UPDATE public.sync_device SET push_token = NULL WHERE tenant_id = $1 AND push_token = ANY($2)",
                )
                .bind(tenant)
                .bind(&stale)
                .execute(db)
                .await;
            }
        }
    }

    Ok(())
}
