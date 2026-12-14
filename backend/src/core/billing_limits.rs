use chrono::{DateTime, Duration, Utc};
use sqlx::{Postgres, Transaction};
use uuid::Uuid;

use crate::core::error::{AppError, AppResult};

fn plan_limit(detail: String) -> AppError {
    AppError::conflict(
        "plan_limit",
        format!("{detail} Troque de plano em Configurações > Assinatura."),
    )
}

fn plural(n: i32, one: &str, many: &str) -> String {
    if n == 1 {
        format!("1 {one}")
    } else {
        format!("{n} {many}")
    }
}

/// Subscribes a newly created company to the default active public plan in trial mode.
pub async fn start_trial_subscription(
    tx: &mut Transaction<'_, Postgres>,
    company_id: &str,
    trial_days: i64,
    now: DateTime<Utc>,
) -> AppResult<()> {
    let plan_id: Option<Uuid> = sqlx::query_scalar(
        r#"
        SELECT id FROM public.plan
        WHERE active AND public
        ORDER BY is_default DESC, sort_order, price
        LIMIT 1
        "#,
    )
    .fetch_optional(&mut **tx)
    .await?;

    let Some(plan_id) = plan_id else {
        return Ok(());
    };
    let trial_ends = now + Duration::days(trial_days);
    sqlx::query(
        r#"
        INSERT INTO public.subscription (company_id, plan_id, status, trial_ends_at, created_at)
        VALUES ($1, $2, 'trialing', $3, $4)
        "#,
    )
    .bind(company_id)
    .bind(plan_id)
    .bind(trial_ends)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

/// Normalizes a partner referral code and links the subscription if active; unknown codes are ignored.
pub async fn refer_company(
    tx: &mut Transaction<'_, Postgres>,
    company_id: &str,
    raw_code: &str,
    now: DateTime<Utc>,
) -> AppResult<()> {
    let code: String = raw_code
        .trim()
        .chars()
        .filter(|c| c.is_ascii_alphanumeric() || *c == '-' || *c == '_')
        .map(|c| c.to_ascii_lowercase())
        .collect();
    if code.is_empty() {
        return Ok(());
    }
    sqlx::query(
        r#"
        UPDATE public.subscription s
        SET partner_id = p.id, partner_since = $3
        FROM public.platform_partner p
        WHERE s.company_id = $1 AND p.referral_code = $2 AND p.status = 'active'
        "#,
    )
    .bind(company_id)
    .bind(&code)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

/// Checks active memberships + pending invitations against the company's plan `max_users` (locking subscription).
pub async fn check_user_limit(tx: &mut Transaction<'_, Postgres>, tenant_id: &str) -> AppResult<()> {
    let plan: Option<(String, Option<i32>)> = sqlx::query_as(
        r#"
        SELECT p.name, p.max_users
        FROM public.subscription s
        JOIN public.plan p ON p.id = s.plan_id
        WHERE s.company_id = $1
        FOR UPDATE OF s
        "#,
    )
    .bind(tenant_id)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((plan_name, Some(max_users))) = plan else {
        return Ok(());
    };
    let used: i64 = sqlx::query_scalar(
        r#"
        SELECT
            (SELECT COUNT(*) FROM public.membership m WHERE m.tenant_id = $1 AND m.status = 'active')
          + (SELECT COUNT(*) FROM public.invitation i WHERE i.company_id = $1 AND i.status = 'pending' AND i.expires_at > now())
        "#,
    )
    .bind(tenant_id)
    .fetch_one(&mut **tx)
    .await?;

    if used > i64::from(max_users) {
        return Err(plan_limit(format!(
            "O plano {plan_name} permite até {}, contando os convites pendentes.",
            plural(max_users, "usuário", "usuários")
        )));
    }
    Ok(())
}

/// Checks store count against the company's plan `max_stores` (locking subscription).
pub async fn check_store_limit(tx: &mut Transaction<'_, Postgres>, tenant_id: &str) -> AppResult<()> {
    let plan: Option<(String, Option<i32>)> = sqlx::query_as(
        r#"
        SELECT p.name, p.max_stores
        FROM public.subscription s
        JOIN public.plan p ON p.id = s.plan_id
        WHERE s.company_id = $1
        FOR UPDATE OF s
        "#,
    )
    .bind(tenant_id)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((plan_name, Some(max_stores))) = plan else {
        return Ok(());
    };
    let used: i64 =
        sqlx::query_scalar("SELECT COUNT(*) FROM public.store WHERE tenant_id = $1")
            .bind(tenant_id)
            .fetch_one(&mut **tx)
            .await?;

    if used > i64::from(max_stores) {
        return Err(plan_limit(format!(
            "O plano {plan_name} permite até {}.",
            plural(max_stores, "loja", "lojas")
        )));
    }
    Ok(())
}
