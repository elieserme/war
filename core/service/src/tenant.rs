//! The company of a unit of work. The company tables have row level security on the setting
//! `app.tenant_id` (migration `m20261108_000002`): a transaction of a company sets it for
//! itself (`set_config(..., true)`, gone at the commit), so the connection goes back to the
//! pool without it and a statement that misses its `tenant_id` filter still sees nothing of
//! another company.

use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use sea_orm::{ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbBackend, DbErr, Statement, TransactionTrait};
use tokio::sync::{OwnedSemaphorePermit, Semaphore};

use crate::error::{Error, Result};

/// A transaction of the company (or of none, with an empty id: the company tables are empty)
pub async fn begin(db: &DatabaseConnection, tenant: &str) -> std::result::Result<DatabaseTransaction, DbErr> {
    let txn = db.begin().await?;
    enter(&txn, tenant).await?;
    Ok(txn)
}

/// Moves the transaction to another company (signup and switch-tenant start without one)
pub async fn enter(txn: &DatabaseTransaction, tenant: &str) -> std::result::Result<(), DbErr> {
    txn.execute_raw(Statement::from_sql_and_values(
        DbBackend::Postgres,
        "select set_config('app.tenant_id', $1, true)",
        [tenant.into()],
    ))
    .await?;
    Ok(())
}

/// A transaction of the company to read in. Drop it instead of committing: the ROLLBACK is
/// queued and goes with the ping of the pool when the connection returns, instead of costing
/// an exchange of its own while the request waits; the setting of the company ends with it
pub async fn read(db: &DatabaseConnection, tenant: &str) -> std::result::Result<DatabaseTransaction, DbErr> {
    begin(db, tenant).await
}

/// At most `limit` write transactions of a company at once (TENANT_WRITE_MAX_CONCURRENT,
/// 02 §3.2). The writes of a company already queue on the rows they lock until the commit
/// (the sequences of the documents, the balances of the accounts); with the slots the queue
/// is in the API and not in the pool, so a burst of one company takes neither the
/// connections of the others nor those of the reads. Waits at most `wait`, then 503
#[derive(Clone)]
pub struct WriteSlots(Arc<Slots>);

struct Slots {
    limit: usize,
    wait: Duration,
    companies: Mutex<HashMap<String, (Arc<Semaphore>, usize)>>,
}

/// A slot of a company, given back when dropped
pub struct Slot {
    _permit: OwnedSemaphorePermit,
    _user: User,
}

/// A request of the company waiting for a slot or holding one: the last one forgets the
/// company
struct User {
    slots: WriteSlots,
    company: String,
}

impl Drop for User {
    fn drop(&mut self) {
        let mut companies = self.slots.0.companies.lock().expect("write slots");
        if let Some(entry) = companies.get_mut(&self.company) {
            entry.1 -= 1;
            if entry.1 == 0 {
                companies.remove(&self.company);
            }
        }
    }
}

impl WriteSlots {
    pub fn new(limit: usize, wait: Duration) -> WriteSlots {
        WriteSlots(Arc::new(Slots { limit: limit.max(1), wait, companies: Mutex::default() }))
    }

    /// Waits for a slot of the company; 503 service_unavailable after the wait
    pub async fn take(&self, company: &str) -> Result<Slot> {
        let semaphore = {
            let mut companies = self.0.companies.lock().expect("write slots");
            let entry = companies.entry(company.to_string()).or_insert_with(|| (Arc::new(Semaphore::new(self.0.limit)), 0));
            entry.1 += 1;
            entry.0.clone()
        };
        let user = User { slots: self.clone(), company: company.to_string() };
        match tokio::time::timeout(self.0.wait, semaphore.acquire_owned()).await {
            Ok(Ok(permit)) => Ok(Slot { _permit: permit, _user: user }),
            _ => Err(Error::Status(503, "service_unavailable", "Serviço indisponível",
                "A API está ocupada; tente de novo em instantes.".into())),
        }
    }

    /// The companies with a request waiting for a slot or holding one
    pub fn companies(&self) -> usize {
        self.0.companies.lock().expect("write slots").len()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn slots_of_a_company() {
        let slots = WriteSlots::new(2, Duration::from_millis(50));
        let a = slots.take("A").await.unwrap();
        let _b = slots.take("A").await.unwrap();
        // The third of A waits, then 503; another company does not
        assert!(matches!(slots.take("A").await, Err(Error::Status(503, ..))));
        let _c = slots.take("B").await.unwrap();
        assert_eq!(slots.companies(), 2);
        drop(a);
        let _d = slots.take("A").await.unwrap();
        drop((_b, _c, _d));
        assert_eq!(slots.companies(), 0);
    }
}
