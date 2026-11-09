//! The database at the start: the pool, the migrations (as the owner of
//! `DATABASE_MIGRATION_URL` when given, then the rows granted to the role of `DATABASE_URL`,
//! then migration::PRIVILEGED as the superuser of `DATABASE_ADMIN_URL` when given), and the
//! checks that the role of the API is subject to the row level security and that the
//! searches can use their indexes under it.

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

#[derive(FromQueryResult)]
struct Role {
    name: String,
    is_super: bool,
    bypass: bool,
}

/// The problem of the role of the API with the row level security, or None when it is subject to it
pub async fn row_security_problem(db: &DatabaseConnection) -> Result<Option<String>, DbErr> {
    let role = Role::find_by_statement(Statement::from_string(
        DbBackend::Postgres,
        "select rolname::text as name, rolsuper as is_super, rolbypassrls as bypass from pg_roles where rolname = current_user",
    ))
    .one(db)
    .await?
    .ok_or_else(|| DbErr::Custom("no current role".into()))?;
    Ok((role.is_super || role.bypass).then(|| {
        let what = if role.is_super { "a superuser" } else { "BYPASSRLS" };
        format!("the database role {} is {what}: the row level security does not apply to it", role.name)
    }))
}

#[derive(FromQueryResult)]
struct Function {
    name: String,
}

/// The functions of the searches that are not leakproof (migration/src/privileged.sql not
/// applied): under the row level security, the searches cannot use their indexes
pub async fn leaky_search_functions(db: &DatabaseConnection) -> Result<Vec<String>, DbErr> {
    let list = migration::LEAKPROOF_FUNCTIONS.iter().map(|f| format!("'{f}'::regprocedure")).collect::<Vec<_>>().join(", ");
    Ok(Function::find_by_statement(Statement::from_string(
        DbBackend::Postgres,
        format!("select p.oid::regprocedure::text as name from pg_proc p where p.oid in ({list}) and not p.proleakproof order by 1"),
    ))
    .all(db)
    .await?
    .into_iter()
    .map(|f| f.name)
    .collect())
}

fn quote(identifier: &str) -> String {
    format!("\"{}\"", identifier.replace('"', "\"\""))
}
