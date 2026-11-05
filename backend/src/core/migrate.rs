//! The migrations, as the Go API keeps them, so both APIs serve the same database: the
//! global tables (migrations/public, recorded in public.schema_migrations) and the schema of
//! each company (migrations/tenant, made at signup and brought to the newest version at
//! startup; the version of each schema is company.schema_version).
//!
//! Each file is a sea-orm-migration migration that runs its SQL on the SchemaManager of the
//! transaction it is applied in. The SQL is the one of ../api/db/migrations, copied here
//! (the Docker build sees only this directory); a test checks they are the same.

use async_trait::async_trait;
use sea_orm::{ConnectionTrait, DatabaseTransaction, DbErr, TransactionTrait};
use sea_orm_migration::{MigrationName, MigrationTrait, SchemaManager};

use super::db::{self, Db};

/// The advisory lock of the migrations (the one of the Go API), so replicas starting
/// together take turns
const LOCK: i64 = 1_000;

/// A migration of a file: its SQL, run as it is
pub struct Sql {
    pub name: &'static str,
    pub sql: &'static str,
}

impl MigrationName for Sql {
    fn name(&self) -> &str {
        self.name
    }
}

#[async_trait]
impl MigrationTrait for Sql {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        manager
            .get_connection()
            .execute_unprepared(self.sql)
            .await
            .map(|_| ())
    }
}

macro_rules! sql {
    ($dir:literal, $name:literal) => {
        Sql {
            name: $name,
            sql: include_str!(concat!("../../migrations/", $dir, "/", $name)),
        }
    };
}

/// The migrations of the global tables, numbered from 1
pub static PUBLIC: &[Sql] = &[
    sql!("public", "0001_global.sql"),
    sql!("public", "0002_tenancy.sql"),
    sql!("public", "0003_search.sql"),
];

/// The migrations of the schema of a company, numbered from 1
pub static TENANT: &[Sql] = &[
    sql!("tenant", "0001_core.sql"),
    sql!("tenant", "0002_catalog.sql"),
    sql!("tenant", "0003_stock.sql"),
    sql!("tenant", "0004_finance.sql"),
    sql!("tenant", "0005_purchases.sql"),
    sql!("tenant", "0006_sales.sql"),
    sql!("tenant", "0007_service.sql"),
    sql!("tenant", "0008_search.sql"),
];

/// The version of the newest tenant migration: a schema at it is current
pub fn version() -> i32 {
    TENANT.len() as i32
}

fn version_of(name: &str) -> i32 {
    name.split('_')
        .next()
        .and_then(|n| n.parse().ok())
        .unwrap_or(0)
}

/// Brings the global tables, then the schema of every company, to the newest migrations
pub async fn run(db: &Db) -> Result<(), DbErr> {
    // One transaction holds the lock while the migrations run on other connections, each in
    // its own transaction; the lock goes with the rollback at the end. It is the same lock as
    // the session one of the Go API, so the two never migrate at once
    let lock = db.global().await?;
    db::query("select pg_advisory_xact_lock($1)")
        .bind(LOCK)
        .execute(&lock)
        .await?;
    let result = migrate(db).await;
    drop(lock);
    result
}

async fn migrate(db: &Db) -> Result<(), DbErr> {
    let conn = db.connection();
    let rust_tables: bool = db::query_scalar(
        "select to_regclass('public._sqlx_migrations') is not null and to_regclass('public.schema_migrations') is null",
    )
    .fetch_one(&*db.global().await?)
    .await?;
    if rust_tables {
        return Err(DbErr::Migration(
            "the database has the tables with tenant_id of the Rust API before 2026-11-05 \
             (_sqlx_migrations): start on an empty database, or on one of the Go API"
                .into(),
        ));
    }
    conn.execute_unprepared(
        "create table if not exists public.schema_migrations (
            version int primary key, name varchar(255) not null, applied_at timestamptz not null default now())",
    )
    .await?;
    let applied: Vec<i32> = db::query_scalar("select version from public.schema_migrations")
        .fetch_all(&*db.global().await?)
        .await?;
    for migration in PUBLIC {
        let version = version_of(migration.name);
        if applied.contains(&version) {
            continue;
        }
        let tx = conn.begin().await?;
        tx.execute_unprepared("set local search_path to public")
            .await?;
        migration
            .up(&SchemaManager::new(&tx))
            .await
            .map_err(|e| DbErr::Migration(format!("public/{}: {e}", migration.name)))?;
        db::query("insert into public.schema_migrations (version, name) values ($1, $2)")
            .bind(version)
            .bind(migration.name)
            .execute(&tx)
            .await?;
        tx.commit().await?;
        tracing::info!(migration = %format!("public/{}", migration.name), "Migrated");
    }
    migrate_tenants(db).await
}

/// The schemas behind the newest version, one transaction each
async fn migrate_tenants(db: &Db) -> Result<(), DbErr> {
    let companies: Vec<String> =
        db::query_scalar("select id from public.company where schema_version < $1 order by id")
            .bind(version())
            .fetch_all(&*db.global().await?)
            .await?;
    for company in companies {
        let tx = db.connection().begin().await?;
        let from: i32 =
            db::query_scalar("select schema_version from public.company where id = $1 for update")
                .bind(company.clone())
                .fetch_one(&tx)
                .await?;
        upgrade(&tx, &company, from)
            .await
            .map_err(|e| DbErr::Migration(format!("the schema of {company}: {e}")))?;
        tx.commit().await?;
        tracing::info!(%company, from, to = version(), "Migrated the schema of a company");
    }
    Ok(())
}

/// Applies the tenant migrations after `from` to the schema of the company (made when from
/// is 0), in tx, and leaves tx on the tables of the company
pub async fn upgrade(tx: &DatabaseTransaction, company: &str, from: i32) -> Result<(), DbErr> {
    let schema = db::schema_of(company)?;
    if from == 0 {
        tx.execute_unprepared(&format!("create schema \"{schema}\""))
            .await?;
    }
    let path = db::search_path(company)?;
    tx.execute_unprepared(&format!("set local search_path to {path}"))
        .await?;
    let manager = SchemaManager::new(tx);
    for migration in &TENANT[from.max(0) as usize..] {
        migration
            .up(&manager)
            .await
            .map_err(|e| DbErr::Migration(format!("tenant/{}: {e}", migration.name)))?;
    }
    db::query("update public.company set schema_name = $1, schema_version = $2 where id = $3")
        .bind(schema)
        .bind(version())
        .bind(company)
        .execute(tx)
        .await?;
    // Back to the search_path of the transaction of the company, should a migration change it
    tx.execute_unprepared(&format!("set local search_path to {path}"))
        .await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_migrations_are_numbered_in_order() {
        for list in [PUBLIC, TENANT] {
            for (i, migration) in list.iter().enumerate() {
                assert_eq!(
                    version_of(migration.name),
                    i as i32 + 1,
                    "{}",
                    migration.name
                );
            }
        }
    }

    /// The SQL is the one of the Go API, when its directory is next to this one
    #[test]
    fn the_migrations_are_the_ones_of_the_go_api() {
        let go = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../api/db/migrations");
        if !go.exists() {
            return;
        }
        for (dir, list) in [("public", PUBLIC), ("tenant", TENANT)] {
            let names = std::fs::read_dir(go.join(dir)).unwrap().count();
            assert_eq!(names, list.len(), "the number of {dir} migrations");
            for migration in list {
                let theirs = std::fs::read_to_string(go.join(dir).join(migration.name)).unwrap();
                assert_eq!(
                    theirs.replace("\r\n", "\n"),
                    migration.sql.replace("\r\n", "\n"),
                    "{dir}/{}",
                    migration.name
                );
            }
        }
    }
}
