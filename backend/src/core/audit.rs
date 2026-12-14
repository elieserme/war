use chrono::{DateTime, Utc};
use serde_json::Value;
use sqlx::{Postgres, Transaction};
use uuid::Uuid;

use crate::core::error::{AppError, AppResult};

pub const REV_ADD: i16 = 0;
pub const REV_MOD: i16 = 1;
pub const REV_DEL: i16 = 2;

/// Writes an `audit_revision` (once per transaction) and an `audit_record` snapshot
/// scoped explicitly by `tenant_id` discriminator (no RLS).
pub async fn record_audit(
    tx: &mut Transaction<'_, Postgres>,
    revision_id: &mut Option<i64>,
    tenant_id: &str,
    actor: Option<Uuid>,
    now: DateTime<Utc>,
    entity_type: &str,
    entity_id: Uuid,
    rev_type: i16,
    snapshot: &Value,
) -> AppResult<()> {
    let rev = match *revision_id {
        Some(id) => id,
        None => {
            let id: i64 = sqlx::query_scalar(
                r#"
                INSERT INTO public.audit_revision (tenant_id, "timestamp", user_id)
                VALUES ($1, $2, $3)
                RETURNING id
                "#,
            )
            .bind(tenant_id)
            .bind(now.timestamp_millis())
            .bind(actor)
            .fetch_one(&mut **tx)
            .await?;
            *revision_id = Some(id);
            id
        }
    };

    sqlx::query(
        r#"
        INSERT INTO public.audit_record (tenant_id, revision_id, entity_type, entity_id, rev_type, data)
        VALUES ($1, $2, $3, $4, $5, $6)
        ON CONFLICT (tenant_id, revision_id, entity_type, entity_id) DO UPDATE
        SET data = EXCLUDED.data,
            rev_type = CASE
                WHEN public.audit_record.rev_type = 0 AND EXCLUDED.rev_type <> 2 THEN 0
                ELSE EXCLUDED.rev_type
            END
        "#,
    )
    .bind(tenant_id)
    .bind(rev)
    .bind(entity_type)
    .bind(entity_id)
    .bind(rev_type)
    .bind(snapshot)
    .execute(&mut **tx)
    .await?;

    Ok(())
}

#[derive(Debug, Clone, serde::Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RevisionView {
    pub revision: i64,
    pub timestamp: DateTime<Utc>,
    pub user_id: Option<Uuid>,
    #[serde(rename = "type")]
    pub rev_type: &'static str,
    pub data: Value,
}

pub fn rev_type_name(t: i16) -> &'static str {
    match t {
        0 => "create",
        1 => "update",
        _ => "delete",
    }
}

pub async fn list_revisions(
    pool: &sqlx::PgPool,
    tenant_id: &str,
    entity_type: &str,
    entity_id: Uuid,
) -> AppResult<Vec<RevisionView>> {
    let rows: Vec<(i64, i64, Option<Uuid>, i16, Value)> = sqlx::query_as(
        r#"
        SELECT r.revision_id, v."timestamp", v.user_id, r.rev_type, r.data
        FROM public.audit_record r
        JOIN public.audit_revision v ON v.tenant_id = r.tenant_id AND v.id = r.revision_id
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.entity_id = $3
        ORDER BY r.revision_id
        "#,
    )
    .bind(tenant_id)
    .bind(entity_type)
    .bind(entity_id)
    .fetch_all(pool)
    .await?;

    Ok(rows
        .into_iter()
        .map(|(revision, ts_ms, user_id, rev_type, data)| RevisionView {
            revision,
            timestamp: DateTime::<Utc>::from_timestamp_millis(ts_ms).unwrap_or_else(Utc::now),
            user_id,
            rev_type: rev_type_name(rev_type),
            data,
        })
        .collect())
}

pub async fn list_trash(
    pool: &sqlx::PgPool,
    tenant_id: &str,
    entity_type: &str,
    page: i64,
    size: i64,
) -> AppResult<(Vec<RevisionView>, i64)> {
    let total: i64 = sqlx::query_scalar(
        r#"
        SELECT COUNT(*)
        FROM public.audit_record r
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.rev_type = 2
          AND r.revision_id = (
              SELECT MAX(x.revision_id) FROM public.audit_record x
              WHERE x.tenant_id = r.tenant_id AND x.entity_type = r.entity_type AND x.entity_id = r.entity_id
          )
        "#,
    )
    .bind(tenant_id)
    .bind(entity_type)
    .fetch_one(pool)
    .await?;

    let rows: Vec<(i64, i64, Option<Uuid>, i16, Value)> = sqlx::query_as(
        r#"
        SELECT r.revision_id, v."timestamp", v.user_id, r.rev_type, r.data
        FROM public.audit_record r
        JOIN public.audit_revision v ON v.tenant_id = r.tenant_id AND v.id = r.revision_id
        WHERE r.tenant_id = $1 AND r.entity_type = $2 AND r.rev_type = 2
          AND r.revision_id = (
              SELECT MAX(x.revision_id) FROM public.audit_record x
              WHERE x.tenant_id = r.tenant_id AND x.entity_type = r.entity_type AND x.entity_id = r.entity_id
          )
        ORDER BY r.revision_id DESC
        LIMIT $3 OFFSET $4
        "#,
    )
    .bind(tenant_id)
    .bind(entity_type)
    .bind(size)
    .bind(page * size)
    .fetch_all(pool)
    .await?;

    let items = rows
        .into_iter()
        .map(|(revision, ts_ms, user_id, rev_type, data)| RevisionView {
            revision,
            timestamp: DateTime::<Utc>::from_timestamp_millis(ts_ms).unwrap_or_else(Utc::now),
            user_id,
            rev_type: rev_type_name(rev_type),
            data,
        })
        .collect();
    Ok((items, total))
}

/// Atomically increments a tenant's `document_sequence` and returns `(number, formatted_code)`.
pub async fn next_document_number(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    key: &str,
) -> AppResult<(i64, String)> {
    let row: Option<(i64, String, i16)> = sqlx::query_as(
        r#"
        UPDATE public.document_sequence
        SET next_value = next_value + 1
        WHERE tenant_id = $1 AND key = $2
        RETURNING next_value - 1, prefix, padding
        "#,
    )
    .bind(tenant_id)
    .bind(key)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((number, prefix, padding)) = row else {
        return Err(AppError::Internal(anyhow::anyhow!(
            "missing document sequence {key} for tenant {tenant_id}"
        )));
    };
    let width = padding.max(0) as usize;
    let code = format!("{prefix}{number:0width$}");
    Ok((number, code))
}

/// Records an action performed by a platform operator/partner inside the caller's DB transaction.
pub async fn record_platform_audit(
    tx: &mut Transaction<'_, Postgres>,
    account_id: Option<Uuid>,
    ip: Option<&str>,
    now: DateTime<Utc>,
    action: &str,
    target_type: &str,
    target_id: &str,
    data: &Value,
) -> AppResult<()> {
    sqlx::query(
        r#"
        INSERT INTO public.platform_audit (id, account_id, action, target_type, target_id, data, ip, created_at)
        VALUES ($1, $2, $3, NULLIF($4, ''), NULLIF($5, ''), $6, $7, $8)
        "#,
    )
    .bind(crate::core::ids::new_id())
    .bind(account_id)
    .bind(action)
    .bind(target_type)
    .bind(target_id)
    .bind(data)
    .bind(ip)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

/// Emits a PostgreSQL NOTIFY on `decisao_changes` inside the current transaction
/// so SSE subscribers and Expo push workers wake up once the transaction commits.
pub async fn notify_changes(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    entity: &str,
) -> AppResult<()> {
    let payload = format!("{tenant_id}|{entity}");
    sqlx::query("SELECT pg_notify('decisao_changes', $1)")
        .bind(payload)
        .execute(&mut **tx)
        .await?;
    Ok(())
}
