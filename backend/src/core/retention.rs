use chrono::{DateTime, Duration, FixedOffset, Utc};
use serde_json::json;
use sqlx::{FromRow, PgPool};

use crate::AppState;
use crate::core::{error::AppResult, mail::Mailer};

pub const CLEANUP_ADVISORY_LOCK: i64 = 1_001;
pub const RETENTION_ADVISORY_LOCK: i64 = 1_002;
pub const QUOTE_EXPIRY_ADVISORY_LOCK: i64 = 1_004;

#[derive(Debug, FromRow)]
struct InactiveCompany {
    id: String,
    trade_name: String,
    last_access_at: DateTime<Utc>,
    inactivity_warnings: i16,
}

#[derive(Debug, FromRow)]
struct OwnerContact {
    name: String,
    email: String,
}

/// Runs one pass of company inactivity retention (warnings at `days - 14` and `days - 7`,
/// deletion at `days` after at least 2 warnings, skipping companies paid within the last 90 days).
pub async fn run_retention_job(state: &AppState, now: DateTime<Utc>) -> AppResult<(usize, usize)> {
    let mut conn = state.db.acquire().await?;
    let locked: bool = sqlx::query_scalar("SELECT pg_try_advisory_lock($1)")
        .bind(RETENTION_ADVISORY_LOCK)
        .fetch_one(&mut *conn)
        .await?;
    if !locked {
        return Ok((0, 0));
    }

    let result = run_retention_locked(state, &mut conn, now).await;

    let _ = sqlx::query("SELECT pg_advisory_unlock($1)")
        .bind(RETENTION_ADVISORY_LOCK)
        .execute(&mut *conn)
        .await;

    result
}

async fn run_retention_locked(
    state: &AppState,
    conn: &mut sqlx::pool::PoolConnection<sqlx::Postgres>,
    now: DateTime<Utc>,
) -> AppResult<(usize, usize)> {
    let days = state.settings.tenant_inactive_days.max(15);
    let warn_cutoff = now - Duration::days(days - 14);
    let step_cutoff = now - Duration::days(7);
    let paid_cutoff = now - Duration::days(90);

    let list: Vec<InactiveCompany> = sqlx::query_as(
        r#"
        SELECT id, trade_name, last_access_at, inactivity_warnings
        FROM public.company c
        WHERE last_access_at IS NOT NULL
          AND last_access_at < $1
          AND (inactivity_warnings = 0 OR inactivity_warned_at <= $2)
          AND NOT EXISTS (
              SELECT 1 FROM public.subscription s
              WHERE s.company_id = c.id AND s.last_paid_at > $3
          )
        ORDER BY last_access_at
        "#,
    )
    .bind(warn_cutoff)
    .bind(step_cutoff)
    .bind(paid_cutoff)
    .fetch_all(&mut **conn)
    .await?;

    let mut warned = 0usize;
    let mut deleted = 0usize;
    for company in list {
        let idle = now - company.last_access_at;
        if company.inactivity_warnings >= 2 && idle >= Duration::days(days) {
            if delete_company(state, &company.id, now).await? {
                deleted += 1;
            }
        } else if company.inactivity_warnings < 2 {
            if warn_company(state, &company, now).await? {
                warned += 1;
            }
        }
    }

    Ok((warned, deleted))
}

async fn warn_company(
    state: &AppState,
    company: &InactiveCompany,
    now: DateTime<Utc>,
) -> AppResult<bool> {
    let mut tx = state.db.begin().await?;
    let current: Option<(Option<DateTime<Utc>>, i16)> = sqlx::query_as(
        "SELECT last_access_at, inactivity_warnings FROM public.company WHERE id = $1 FOR UPDATE",
    )
    .bind(&company.id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((Some(last_access), warnings)) = current else {
        tx.rollback().await?;
        return Ok(false);
    };
    if last_access != company.last_access_at || warnings != company.inactivity_warnings {
        tx.rollback().await?;
        return Ok(false);
    }

    let days = state.settings.tenant_inactive_days.max(15);
    let mut delete_at = last_access + Duration::days(days);
    let min_after = if warnings == 1 {
        now + Duration::days(7)
    } else {
        now + Duration::days(14)
    };
    if min_after > delete_at {
        delete_at = min_after;
    }

    let left_days = (((delete_at - now).num_seconds() as f64) / 86_400.0 + 0.5) as i64;
    let inactive_days = (now - last_access).num_days();
    let brt = FixedOffset::west_opt(3 * 3600).expect("BRT offset");
    let delete_on = delete_at.with_timezone(&brt).format("%d/%m/%Y").to_string();

    let owners: Vec<OwnerContact> = sqlx::query_as(
        r#"
        SELECT u.name, u.email
        FROM public.user_company uc
        JOIN public.custom_user u ON u.id = uc.user_id
        WHERE uc.company_id = $1
          AND uc.status = 'active'
          AND 'owner' = ANY(uc.roles)
        ORDER BY u.email
        "#,
    )
    .bind(&company.id)
    .fetch_all(&mut *tx)
    .await?;

    for owner in &owners {
        Mailer::enqueue(
            &mut *tx,
            Some(&company.id),
            &owner.email,
            "company_inactive",
            &json!({
                "name": owner.name,
                "company": company.trade_name,
                "days": left_days.to_string(),
                "inactiveDays": inactive_days.to_string(),
                "deleteOn": delete_on,
                "link": state.settings.web_url,
            }),
        )
        .await?;
    }

    sqlx::query(
        "UPDATE public.company SET inactivity_warnings = $1, inactivity_warned_at = $2 WHERE id = $3",
    )
    .bind(warnings + 1)
    .bind(now)
    .bind(&company.id)
    .execute(&mut *tx)
    .await?;

    tx.commit().await?;
    tracing::info!(
        company = %company.id,
        warning = warnings + 1,
        owners = owners.len(),
        delete_on = %delete_on,
        "warned owners of inactive company"
    );
    Ok(true)
}

/// Permanently deletes an inactive company after confirming inactivity, warnings, and non-payment.
/// Cascades all tenant-scoped tables via `tenant_id -> company(id) ON DELETE CASCADE`, records
/// `public.company_deletion`, invalidates access cache, and purges `{company_id}/` from storage.
pub async fn delete_company(
    state: &AppState,
    company_id: &str,
    now: DateTime<Utc>,
) -> AppResult<bool> {
    if company_id.len() != 14 || !company_id.chars().all(|c| c.is_ascii_digit()) {
        return Ok(false);
    }

    let mut tx = state.db.begin().await?;
    let row: Option<(String, Option<DateTime<Utc>>, i16)> = sqlx::query_as(
        "SELECT trade_name, last_access_at, inactivity_warnings FROM public.company WHERE id = $1 FOR UPDATE",
    )
    .bind(company_id)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((trade_name, last_access, warnings)) = row else {
        tx.rollback().await?;
        return Ok(false);
    };

    let days = Duration::days(state.settings.tenant_inactive_days.max(15));
    if last_access.is_some_and(|last| now - last < days) || warnings < 2 {
        tx.rollback().await?;
        return Ok(false);
    }

    let spared: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.subscription WHERE company_id = $1 AND last_paid_at > $2)",
    )
    .bind(company_id)
    .bind(now - Duration::days(90))
    .fetch_one(&mut *tx)
    .await?;
    if spared {
        tx.rollback().await?;
        return Ok(false);
    }

    let users_left: i64 = sqlx::query_scalar(
        r#"
        SELECT count(*)
        FROM public.user_company uc
        WHERE uc.company_id = $1
          AND NOT EXISTS (
              SELECT 1 FROM public.user_company o
              WHERE o.user_id = uc.user_id AND o.company_id <> $1
          )
        "#,
    )
    .bind(company_id)
    .fetch_one(&mut *tx)
    .await?;

    for stmt in [
        "DELETE FROM public.refresh_token WHERE company_id = $1",
        "DELETE FROM public.user_company WHERE company_id = $1",
        "DELETE FROM public.invitation WHERE company_id = $1",
        "DELETE FROM public.email_outbox WHERE company_id = $1 AND status = 'pending'",
        "UPDATE public.custom_user SET last_tenant_id = NULL WHERE last_tenant_id = $1",
        "DELETE FROM public.company WHERE id = $1",
    ] {
        sqlx::query(stmt).bind(company_id).execute(&mut *tx).await?;
    }

    sqlx::query(
        r#"
        INSERT INTO public.company_deletion (company_id, trade_name, last_access_at, deleted_at, users_left, files_deleted)
        VALUES ($1, $2, $3, $4, $5, 0)
        "#,
    )
    .bind(company_id)
    .bind(&trade_name)
    .bind(last_access)
    .bind(now)
    .bind(users_left as i32)
    .execute(&mut *tx)
    .await?;

    tx.commit().await?;

    state.access_cache.invalidate_all(&state.db).await;

    let prefix = format!("{company_id}/");
    let files = match state.images.storage.delete_prefix(&prefix).await {
        Ok(n) => n,
        Err(err) => {
            tracing::warn!(company = %company_id, error = %err, "could not delete all files of deleted company");
            0
        }
    };

    let _ = sqlx::query(
        "UPDATE public.company_deletion SET files_deleted = $1 WHERE company_id = $2 AND deleted_at = $3",
    )
    .bind(files as i32)
    .bind(company_id)
    .bind(now)
    .execute(&state.db)
    .await;

    tracing::info!(
        company = %company_id,
        users_left = users_left,
        files_deleted = files,
        "deleted inactive company"
    );
    Ok(true)
}

/// Hourly housekeeping: expires old invitations and removes stale tokens/sessions/outbox entries.
pub async fn run_cleanup_job(pool: &PgPool) -> AppResult<u64> {
    let mut conn = pool.acquire().await?;
    let locked: bool = sqlx::query_scalar("SELECT pg_try_advisory_lock($1)")
        .bind(CLEANUP_ADVISORY_LOCK)
        .fetch_one(&mut *conn)
        .await?;
    if !locked {
        return Ok(0);
    }

    let mut affected = 0u64;
    let res: AppResult<()> = async {
        let r = sqlx::query(
            "DELETE FROM public.refresh_token WHERE expires_at < now() - interval '7 days' OR revoked_at < now() - interval '7 days'",
        )
        .execute(&mut *conn)
        .await?;
        affected += r.rows_affected();

        let r = sqlx::query(
            "DELETE FROM public.platform_session WHERE expires_at < now() - interval '7 days' OR revoked_at < now() - interval '7 days'",
        )
        .execute(&mut *conn)
        .await?;
        affected += r.rows_affected();

        let r = sqlx::query(
            "DELETE FROM public.password_reset_token WHERE expires_at < now() - interval '7 days' OR used_at < now() - interval '7 days'",
        )
        .execute(&mut *conn)
        .await?;
        affected += r.rows_affected();

        let r = sqlx::query(
            "UPDATE public.invitation SET status = 'expired' WHERE status = 'pending' AND expires_at < now()",
        )
        .execute(&mut *conn)
        .await?;
        affected += r.rows_affected();

        let r = sqlx::query(
            "DELETE FROM public.email_outbox WHERE status IN ('sent', 'failed') AND created_at < now() - interval '30 days'",
        )
        .execute(&mut *conn)
        .await?;
        affected += r.rows_affected();

        Ok(())
    }
    .await;

    let _ = sqlx::query("SELECT pg_advisory_unlock($1)")
        .bind(CLEANUP_ADVISORY_LOCK)
        .execute(&mut *conn)
        .await;

    res?;
    Ok(affected)
}

/// Hourly job: expires `sales_order` quotes whose `valid_until` has passed in BRT (America/Sao_Paulo).
pub async fn expire_quotes_job(pool: &PgPool) -> AppResult<u64> {
    let mut conn = pool.acquire().await?;
    let locked: bool = sqlx::query_scalar("SELECT pg_try_advisory_lock($1)")
        .bind(QUOTE_EXPIRY_ADVISORY_LOCK)
        .fetch_one(&mut *conn)
        .await?;
    if !locked {
        return Ok(0);
    }

    let res = sqlx::query(
        r#"
        UPDATE public.sales_order
        SET status = 'expired', updated_at = now()
        WHERE status = 'quote'
          AND valid_until IS NOT NULL
          AND valid_until < (now() AT TIME ZONE 'America/Sao_Paulo')::date
        "#,
    )
    .execute(&mut *conn)
    .await;

    let _ = sqlx::query("SELECT pg_advisory_unlock($1)")
        .bind(QUOTE_EXPIRY_ADVISORY_LOCK)
        .execute(&mut *conn)
        .await;

    Ok(res?.rows_affected())
}
