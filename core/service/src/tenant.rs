//! The company of a unit of work. The company tables have row level security on the setting
//! `app.tenant_id` (migration `m20261108_000002`): a transaction of a company sets it for
//! itself (`set_config(..., true)`, gone at the commit), so the connection goes back to the
//! pool without it and a statement that misses its `tenant_id` filter still sees nothing of
//! another company.

use sea_orm::{ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbBackend, DbErr, Statement, TransactionTrait};

/// A transaction of the company (or of none, with an empty id: the company tables are empty)
pub async fn begin(db: &DatabaseConnection, tenant: &str) -> Result<DatabaseTransaction, DbErr> {
    let txn = db.begin().await?;
    enter(&txn, tenant).await?;
    Ok(txn)
}

/// Moves the transaction to another company (signup and switch-tenant start without one)
pub async fn enter(txn: &DatabaseTransaction, tenant: &str) -> Result<(), DbErr> {
    txn.execute_raw(Statement::from_sql_and_values(
        DbBackend::Postgres,
        "select set_config('app.tenant_id', $1, true)",
        [tenant.into()],
    ))
    .await?;
    Ok(())
}
