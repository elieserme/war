//! The database at the start: the pool, the migrations (as the owner of
//! `DATABASE_MIGRATION_URL` when given, then the rows granted to the role of `DATABASE_URL`,
//! then migration::PRIVILEGED as the superuser of `DATABASE_ADMIN_URL` when given). There is
//! no row level security anymore (the migration `m20261110_000003`): the API filters by
//! `tenant_id` in every query of the company.

use migration::{Migrator, MigratorTrait};
use sea_orm::{ConnectOptions, ConnectionTrait, Database, DatabaseConnection, DbBackend, DbErr, FromQueryResult, Statement};

use crate::settings::Settings;

pub async fn connect(settings: &Settings) -> Result<DatabaseConnection, DbErr> {
    let mut options = ConnectOptions::new(&settings.database_url);
    options
        .max_connections(settings.database_max_connections.max(1))
        .min_connections(0)
        .acquire_timeout(settings.database_acquisition_timeout)
        .sqlx_logging(false);
    Database::connect(options).await
}

/// Applies the migrations, and grants the rows to the role of the API when it is another one
pub async fn migrate(settings: &Settings) -> Result<(), DbErr> {
    let owner = Database::connect(ConnectOptions::new(settings.migration_url()).max_connections(1).sqlx_logging(false).to_owned()).await?;
    Migrator::up(&owner, None).await?;
    if !settings.database_admin_url.trim().is_empty() {
        let admin = Database::connect(ConnectOptions::new(&settings.database_admin_url).max_connections(1).sqlx_logging(false).to_owned()).await?;
        admin.execute_unprepared(&format!("begin; {} commit;", migration::PRIVILEGED)).await?;
        admin.close().await?;
    }
    if settings.database_migration_url.trim().is_empty() {
        return owner.close().await;
    }
    let app = url::Url::parse(&settings.database_url).map(|u| u.username().to_string()).unwrap_or_default();
    let names = Names::find_by_statement(Statement::from_string(
        DbBackend::Postgres,
        "select current_user::text as owner, current_schema()::text as schema",
    ))
    .one(&owner)
    .await?
    .ok_or_else(|| DbErr::Custom("no current user".into()))?;
    if !app.is_empty() && app != names.owner {
        let (schema, role) = (quote(&names.schema), quote(&app));
        // Rows only: no DDL, so not the owner, and never the row level security off
        owner
            .execute_unprepared(&format!(
                "grant usage on schema {schema} to {role};
                 grant select, insert, update, delete on all tables in schema {schema} to {role};
                 grant usage, select, update on all sequences in schema {schema} to {role};
                 grant execute on all functions in schema {schema} to {role};"
            ))
            .await?;
    }
    owner.close().await
}

#[derive(FromQueryResult)]
struct Names {
    owner: String,
    schema: String,
}

fn quote(identifier: &str) -> String {
    format!("\"{}\"", identifier.replace('"', "\"\""))
}
