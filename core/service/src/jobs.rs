//! The background jobs of every replica (02 §12): the e-mail outbox every 10 s; the cleanup
//! of expired tokens, the expiry of the quotes and the retention of inactive companies every
//! hour. Advisory locks keep a job to one replica at a time.
//!
//! The retention: a company nobody got tokens for (signin, refresh, switch-tenant, accepting
//! an invitation) for TENANT_INACTIVE_DAYS (90) is deleted with every record, its sessions,
//! memberships, invitations and files. Its active owners are warned by e-mail 14 and 7 days
//! before (days 76 and 83); any access cancels the countdown. Each step waits 7 days after
//! the previous warning, so a job that was down never deletes a company whose owners were not
//! warned in time. The users stay, also those left without a company.

use std::future::Future;
use std::time::Duration;

use chrono::{DateTime, FixedOffset};
use sea_orm::{ConnectionTrait, DatabaseConnection, TransactionTrait};
use tokio::task::JoinHandle;

use crate::access::Accesses;
use crate::clock::Instant;
use crate::error::Result;
use crate::images::Images;
use crate::mail::{self, CLEANUP_LOCK, Mailer, RETENTION_LOCK};
use crate::sales;
use crate::stock::stmt;

/// What the jobs need
#[derive(Clone)]
pub struct Jobs {
    pub db: DatabaseConnection,
    pub mailer: Mailer,
    pub images: Images,
    pub accesses: Accesses,
    /// TENANT_INACTIVE_DAYS (at least 15)
    pub inactive_days: i64,
    /// TENANT_RETENTION_ENABLED
    pub retention: bool,
    /// Where the warning sends the owners
    pub web_url: String,
}

fn every<F, Fut>(period: Duration, name: &'static str, job: F) -> JoinHandle<()>
where
    F: Fn() -> Fut + Send + 'static,
    Fut: Future<Output = Result<()>> + Send,
{
    tokio::spawn(async move {
        let mut tick = tokio::time::interval(period);
        tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
        loop {
            tick.tick().await;
            if let Err(e) = job().await {
                tracing::warn!(error = %e, "{name}");
            }
        }
    })
}

impl Jobs {
    /// Starts the jobs; abort the handles to stop them
    pub fn start(self) -> Vec<JoinHandle<()>> {
        let mut handles = Vec::new();
        let j = self.clone();
        handles.push(every(Duration::from_secs(10), "E-mail outbox", move || {
            let j = j.clone();
            async move { mail::send_pending(&j.db, &j.mailer).await.map(|_| ()).map_err(Into::into) }
        }));
        let j = self.clone();
        handles.push(every(Duration::from_secs(3600), "Cleanup", move || {
            let j = j.clone();
            async move { cleanup(&j.db).await.map(|_| ()) }
        }));
        let j = self.clone();
        handles.push(every(Duration::from_secs(3600), "Quote expiry", move || {
            let j = j.clone();
            async move { sales::expire_quotes(&j.db).await.map(|_| ()) }
        }));
        if self.retention {
            let j = self.clone();
            handles.push(every(Duration::from_secs(3600), "Company retention", move || {
                let j = j.clone();
                async move { j.retain(crate::clock::now()).await.map(|_| ()) }
            }));
        }
        handles
    }

    /// One pass of the retention at now: the companies warned and deleted; none when another
    /// replica runs it
    pub async fn retain(&self, now: Instant) -> Result<Option<(usize, usize)>> {
        let lock = self.db.begin().await?;
        if !mail::try_lock(&lock, RETENTION_LOCK).await? {
            return Ok(None);
        }
        let day = chrono::Duration::days(1);
        // The first warning at days - 14; the second 7 days later; the deletion 7 days after
        // that, and never before days
        let rows = lock.query_all_raw(stmt("select id, trade_name, last_access_at, inactivity_warnings from company \
            where last_access_at < $1 and (inactivity_warnings = 0 or inactivity_warned_at <= $2) order by last_access_at",
            vec![(now - day * (self.inactive_days as i32 - 14)).into(), (now - day * 7).into()])).await?;
        let (mut warned, mut deleted) = (0, 0);
        for row in rows {
            let id: String = row.try_get_by_index(0)?;
            let last: Instant = row.try_get_by_index(2)?;
            let warnings: i16 = row.try_get_by_index(3)?;
            if warnings >= 2 && now - last >= day * self.inactive_days as i32 {
                if self.delete_company(&id, now).await? {
                    deleted += 1;
                }
            } else if warnings < 2 && self.warn(&id, last, warnings, now).await? {
                warned += 1;
            }
        }
        lock.commit().await?;
        Ok(Some((warned, deleted)))
    }

    /// E-mails the active owners of the company, unless it was used meanwhile
    async fn warn(&self, company: &str, seen: Instant, seen_warnings: i16, now: Instant) -> Result<bool> {
        let txn = self.db.begin().await?;
        let Some(row) = txn.query_one_raw(stmt("select trade_name, last_access_at, inactivity_warnings from company where id = $1 for update",
            vec![company.into()])).await? else { return Ok(false) };
        let (trade_name, last, warnings): (String, Instant, i16) = (row.try_get_by_index(0)?, row.try_get_by_index(1)?, row.try_get_by_index(2)?);
        if last != seen || warnings != seen_warnings {
            return Ok(false);
        }
        // The deletion: days after the last access, and at least 7 (or 14) days after this
        // warning
        let at_least = now + chrono::Duration::days(if warnings == 1 { 7 } else { 14 });
        let delete_at = (last + chrono::Duration::days(self.inactive_days)).max(at_least);
        let left = ((delete_at - now).num_seconds() as f64 / 86_400.0 + 0.5) as i64;
        let owners = txn.query_all_raw(stmt("select u.name, u.email from user_company uc join custom_user u on u.id = uc.user_id \
            where uc.company_id = $1 and uc.status = 'active' and 'owner' = any(uc.roles) order by u.email", vec![company.into()])).await?;
        let offset = FixedOffset::west_opt(3 * 3600).expect("offset");
        for owner in &owners {
            let (name, email): (String, String) = (owner.try_get_by_index(0)?, owner.try_get_by_index(1)?);
            mail::enqueue(&txn, Some(company), &email, "company_inactive", serde_json::json!({
                "name": name, "company": trade_name, "days": left.to_string(),
                "inactiveDays": (now - last).num_days().to_string(),
                "deleteOn": delete_at.with_timezone(&offset).format("%d/%m/%Y").to_string(), "link": self.web_url,
            })).await?;
        }
        txn.execute_raw(stmt("update company set inactivity_warnings = $1, inactivity_warned_at = $2 where id = $3",
            vec![(warnings + 1).into(), now.into(), company.into()])).await?;
        txn.commit().await?;
        tracing::info!(company, warning = warnings + 1, owners = owners.len(), delete_on = %delete_at.date_naive(),
            "Warned the owners of an inactive company");
        Ok(true)
    }

    /// Removes the company, unless it was used meanwhile: every record (the foreign keys of
    /// tenant_id cascade), its sessions, memberships, invitations and pending e-mails, then its
    /// files. Its users stay. It cannot be undone
    pub async fn delete_company(&self, company: &str, now: Instant) -> Result<bool> {
        let txn = self.db.begin().await?;
        let Some(row) = txn.query_one_raw(stmt("select trade_name, last_access_at, inactivity_warnings from company where id = $1 for update",
            vec![company.into()])).await? else { return Ok(false) };
        let (trade_name, last, warnings): (String, Option<DateTime<FixedOffset>>, i16) =
            (row.try_get_by_index(0)?, row.try_get_by_index(1)?, row.try_get_by_index(2)?);
        if last.is_some_and(|l| now - l < chrono::Duration::days(self.inactive_days)) || warnings < 2 {
            return Ok(false);
        }
        let users_left: i64 = txn.query_one_raw(stmt("select count(*) from user_company uc where uc.company_id = $1 \
            and not exists (select 1 from user_company o where o.user_id = uc.user_id and o.company_id <> $1)", vec![company.into()]))
            .await?.map(|r| r.try_get_by_index(0)).transpose()?.unwrap_or(0);
        for sql in ["delete from refresh_token where company_id = $1", "delete from user_company where company_id = $1",
            "delete from invitation where company_id = $1", "delete from email_outbox where company_id = $1 and status = 'pending'",
            "update custom_user set last_tenant_id = null where last_tenant_id = $1", "delete from company where id = $1"] {
            txn.execute_raw(stmt(sql, vec![company.into()])).await?;
        }
        txn.execute_raw(stmt("insert into company_deletion (company_id, trade_name, last_access_at, deleted_at, users_left, files_deleted) \
            values ($1, $2, $3, $4, $5, 0)", vec![company.into(), trade_name.into(), last.into(), now.into(), (users_left as i32).into()])).await?;
        txn.commit().await?;
        self.accesses.invalidate();
        // The files go after the commit: a failure leaves orphans behind, never the company
        let files = match self.images.delete_prefix(&format!("{company}/")).await {
            Ok(n) => n,
            Err(e) => {
                tracing::warn!(company, error = %e, "Could not delete all the files of a deleted company");
                0
            }
        };
        self.db.execute_raw(stmt("update company_deletion set files_deleted = $1 where company_id = $2 and deleted_at = $3",
            vec![(files as i32).into(), company.into(), now.into()])).await?;
        tracing::info!(company, users_left, files, "Deleted an inactive company");
        Ok(true)
    }
}

/// Deletes tokens and invitations expired for more than 7 days; false when another replica
/// holds the lock
pub async fn cleanup(db: &DatabaseConnection) -> Result<bool> {
    let txn = db.begin().await?;
    if !mail::try_lock(&txn, CLEANUP_LOCK).await? {
        return Ok(false);
    }
    for sql in ["delete from refresh_token where expires_at < now() - interval '7 days'",
        "delete from password_reset_token where expires_at < now() - interval '7 days'",
        "update invitation set status = 'expired' where status = 'pending' and expires_at < now()",
        // Accepted and revoked invitations stay, as the record of who joined or was turned away
        "delete from invitation where status = 'expired' and expires_at < now() - interval '7 days'"] {
        txn.execute_raw(stmt(sql, vec![])).await?;
    }
    txn.commit().await?;
    Ok(true)
}
