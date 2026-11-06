//! The migrations, in Rust on sea-orm-migration (src/migrations): the global tables, in
//! public, and the tables of each company, in its schema (made at signup, and brought to the
//! newest migration at startup).
//!
//! Each list has its own migrator and its own record of what ran: public.seaql_migrations
//! for the global tables, and company_migrations in the schema of each company. A migrator
//! runs in a transaction whose search_path is the schema it migrates, so its tables and its
//! record land there; each migration is a savepoint of that transaction.
//! company.schema_version keeps how many company migrations the schema of the company has,
//! so the startup only opens the schemas behind.

use sea_orm::sea_query::Func;
use sea_orm::{
    ActiveValue::Set, ColumnTrait, DatabaseTransaction, DbErr, EntityTrait, QueryFilter,
    QueryOrder, QuerySelect, TransactionTrait,
};
use sea_orm_migration::{MigrationTrait, MigratorTrait};

use super::db::{self, Db};
use crate::entities::global::company;
use crate::migrations;

/// The advisory lock of the migrations, so replicas starting together take turns
const LOCK: i64 = 1_000;

/// The global tables
pub struct Global;

impl MigratorTrait for Global {
    fn migrations() -> Vec<Box<dyn MigrationTrait>> {
        migrations::global()
    }
}

/// The tables of a company, in its schema
pub struct Company;

impl MigratorTrait for Company {
    fn migrations() -> Vec<Box<dyn MigrationTrait>> {
        migrations::company()
    }

    fn migration_table_name() -> sea_orm::DynIden {
        "company_migrations".into()
    }
}

/// The number of company migrations: a schema with them all is current
pub fn version() -> i32 {
    Company::migrations().len() as i32
}

/// Brings the global tables, then the schema of every company, to the newest migrations
pub async fn run(db: &Db) -> Result<(), DbErr> {
    // One transaction holds the lock while the migrations run in transactions of their own;
    // the lock goes with the rollback at the end
    let lock = db.global().await?;
    db::select_expr(&*lock, Func::cust("pg_advisory_xact_lock").arg(LOCK).into()).await?;
    let result = migrate(db).await;
    drop(lock);
    result
}

async fn migrate(db: &Db) -> Result<(), DbErr> {
    let tx = db.global().await?;
    Global::up(&*tx, None)
        .await
        .map_err(|e| DbErr::Migration(format!("global: {e}")))?;
    tx.commit().await?;
    let companies: Vec<String> = company::Entity::find()
        .select_only()
        .column(company::Column::Id)
        .filter(company::Column::SchemaVersion.lt(version()))
        .order_by_asc(company::Column::Id)
        .into_tuple()
        .all(db.connection())
        .await?;
    for id in companies {
        let tx = db.connection().begin().await?;
        let from: i32 = company::Entity::find_by_id(id.clone())
            .select_only()
            .column(company::Column::SchemaVersion)
            .lock_exclusive()
            .into_tuple()
            .one(&tx)
            .await?
            .unwrap_or_default();
        upgrade(&tx, &id, from)
            .await
            .map_err(|e| DbErr::Migration(format!("the schema of {id}: {e}")))?;
        tx.commit().await?;
        tracing::info!(company = %id, from, to = version(), "Migrated the schema of a company");
    }
    Ok(())
}

/// Brings the schema of the company to the newest migration in tx (making it when from is
/// 0), and leaves tx on the tables of the company
pub async fn upgrade(tx: &DatabaseTransaction, company_id: &str, from: i32) -> Result<(), DbErr> {
    if from == 0 {
        db::create_schema(tx, company_id).await?;
    }
    db::use_company(tx, company_id).await?;
    Company::up(tx, None).await?;
    company::Entity::update(company::ActiveModel {
        id: Set(company_id.to_string()),
        schema_version: Set(version()),
        ..Default::default()
    })
    .exec(tx)
    .await?;
    // Back on the tables of the company, should a migration have changed the search_path
    db::use_company(tx, company_id).await
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn the_migrations_have_names_in_order() {
        for list in [Global::migrations(), Company::migrations()] {
            let names: Vec<String> = list.iter().map(|m| m.name().to_string()).collect();
            let mut sorted = names.clone();
            sorted.sort();
            assert_eq!(names, sorted);
        }
    }
}
