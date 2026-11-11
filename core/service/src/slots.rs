//! The write slots of the companies: the queue of the writes of a company is in the API, not
//! in the pool (02 §3.2). The company tables have no row level security anymore (the
//! migration `m20261110_000003`): every query of a company names its `tenant_id`, so the
//! slots are the only thing that keeps a burst of one company from taking the connections of
//! the others.

use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use tokio::sync::{OwnedSemaphorePermit, Semaphore};

use crate::error::{Error, Result};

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
