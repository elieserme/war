//! What the documents of the company add to a resource (DocumentResource): a number of
//! their sequence (TRF-000001), a status that says whether they may still be changed or
//! deleted, and the actions that move them along (complete, cancel), each in a transaction
//! holding the document locked.

use axum::response::Response;

use super::access::Caller;
use super::audit::Tx;
use super::http;
use super::model::{Record, Val};
use super::problem::{ApiError, ApiResult, Problem};
use super::resource::{self, Spec};
use crate::state::AppState;

/// The next number of the sequence and its code: (1, "TRF-000001")
pub async fn next_number(tx: &mut Tx, key: &str) -> ApiResult<(i64, String)> {
    let tenant = tx.tenant.clone();
    let row: Option<(i64, String, i16)> = sqlx::query_as(
        "update document_sequence set next_value = next_value + 1 where tenant_id = $1 and key = $2
         returning next_value - 1, prefix, padding",
    )
    .bind(&tenant)
    .bind(key)
    .fetch_optional(tx.db())
    .await?;
    let (number, prefix, padding) =
        row.ok_or_else(|| ApiError::Internal(format!("No document sequence {key}")))?;
    Ok((
        number,
        format!("{prefix}{number:0>width$}", width = padding.max(0) as usize),
    ))
}

/// Sets number and code from the sequence on a new document; a restored one keeps them
pub async fn number(tx: &mut Tx, record: &mut Record, key: &str) -> ApiResult<bool> {
    if !record.get("number").is_null() {
        return Ok(false);
    }
    let (number, code) = next_number(tx, key).await?;
    record.set("number", Val::Int(number));
    record.set("code", Val::Text(code));
    Ok(true)
}

pub fn invalid_status(status: &str, action: &str) -> Problem {
    Problem::conflict(
        "invalid_status",
        format!("Não é possível {action} um documento em {status}."),
    )
}

/// 409 unless the stored document is in one of the statuses that may be changed
pub fn require_editable(existing: &Record, editable: &[&str]) -> ApiResult<()> {
    let status = existing.text("status").unwrap_or("");
    if !editable.contains(&status) {
        return Err(Problem::conflict(
            "invalid_status",
            format!("Um documento em {status} não pode ser alterado nem excluído."),
        )
        .into());
    }
    Ok(())
}

/// An action on the document: (the transaction, the stored document locked, a copy to change)
pub async fn begin(
    state: &AppState,
    caller: &Caller,
    spec: &'static Spec,
    id: &str,
    permission: &str,
) -> ApiResult<(Tx, Record, Record)> {
    let id = http::path_id(id)?;
    caller.require(state, permission).await?;
    let mut tx = Tx::begin(state, caller.company()?, caller.user_id).await?;
    let tenant = tx.tenant.clone();
    let existing = resource::find(tx.db(), spec, &tenant, id, true)
        .await?
        .ok_or_else(Problem::not_found)?;
    let record = existing.clone();
    Ok((tx, existing, record))
}

/// Stores the changed document, commits, and answers it as it ends
pub async fn finish(
    state: &AppState,
    caller: &Caller,
    mut tx: Tx,
    existing: Record,
    mut record: Record,
) -> ApiResult<Response> {
    let spec = existing.spec;
    resource::write(&mut tx, &existing, &mut record).await?;
    tx.commit().await?;
    spec.hooks.after_write(state);
    Ok(http::ok(
        resource::answer(state, caller, spec, existing.id()).await?,
    ))
}
