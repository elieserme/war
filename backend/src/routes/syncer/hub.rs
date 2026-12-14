use std::sync::Arc;
use std::time::Duration;

use sqlx::postgres::PgListener;
use tokio::sync::{broadcast, watch};

/// Wildcard entity marker broadcasted when all entities for a tenant should refresh.
pub const ALL_ENTITIES: &str = "*";

#[derive(Debug, Clone)]
pub struct ChangeEvent {
    pub tenant: String,
    pub entity: String,
}

/// In-process pub/sub hub fed by PostgreSQL `LISTEN decisao_changes` (`"{tenant}|{entity}"`).
pub struct ChangeHub {
    tx: broadcast::Sender<ChangeEvent>,
    shutdown_tx: watch::Sender<bool>,
}

impl ChangeHub {
    pub fn new() -> Self {
        let (tx, _) = broadcast::channel(4096);
        let (shutdown_tx, _) = watch::channel(false);
        Self { tx, shutdown_tx }
    }

    pub fn publish(&self, tenant: impl Into<String>, entity: impl Into<String>) {
        let _ = self.tx.send(ChangeEvent {
            tenant: tenant.into(),
            entity: entity.into(),
        });
    }

    pub fn subscribe(&self) -> broadcast::Receiver<ChangeEvent> {
        self.tx.subscribe()
    }

    pub fn shutdown_rx(&self) -> watch::Receiver<bool> {
        self.shutdown_tx.subscribe()
    }

    pub fn close(&self) {
        let _ = self.shutdown_tx.send(true);
    }
}

impl Default for ChangeHub {
    fn default() -> Self {
        Self::new()
    }
}

/// Background task listening to PostgreSQL `decisao_changes` notifications and publishing them
/// into `ChangeHub` for SSE streams and the Expo Push worker.
pub async fn listen_changes(
    database_url: String,
    hub: Arc<ChangeHub>,
    mut shutdown: watch::Receiver<bool>,
) {
    loop {
        if *shutdown.borrow() {
            hub.close();
            return;
        }
        let mut listener = match PgListener::connect(&database_url).await {
            Ok(l) => l,
            Err(err) => {
                tracing::warn!(error = %err, "sync change listener connect failed; retrying");
                tokio::select! {
                    _ = tokio::time::sleep(Duration::from_secs(5)) => continue,
                    _ = shutdown.changed() => { hub.close(); return; }
                }
            }
        };
        if let Err(err) = listener.listen("decisao_changes").await {
            tracing::warn!(error = %err, "LISTEN decisao_changes failed; retrying");
            tokio::select! {
                _ = tokio::time::sleep(Duration::from_secs(5)) => continue,
                _ = shutdown.changed() => { hub.close(); return; }
            }
        }
        loop {
            tokio::select! {
                notif = listener.recv() => {
                    match notif {
                        Ok(n) => {
                            let payload = n.payload();
                            if let Some((tenant, entity)) = payload.split_once('|') {
                                if !tenant.is_empty() && !entity.is_empty() {
                                    hub.publish(tenant, entity);
                                }
                            }
                        }
                        Err(err) => {
                            tracing::warn!(error = %err, "sync change listener disconnected; reconnecting");
                            break;
                        }
                    }
                }
                _ = shutdown.changed() => {
                    hub.close();
                    return;
                }
            }
        }
    }
}
