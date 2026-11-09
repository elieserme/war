pub use sea_orm_migration::prelude::*;

mod m20261108_000001_create_schema;
mod m20261108_000002_row_level_security;

pub use m20261108_000002_row_level_security::TENANT_TABLES;

/// What a superuser applies after the migrations (privileged.sql): what the owner may not do
pub const PRIVILEGED: &str = include_str!("privileged.sql");

/// The functions of the searches that privileged.sql marks leakproof
pub const LEAKPROOF_FUNCTIONS: [&str; 2] = ["public.search_text(text)", "pg_catalog.textlike(text, text)"];

pub struct Migrator;

#[async_trait::async_trait]
impl MigratorTrait for Migrator {
    fn migrations() -> Vec<Box<dyn MigrationTrait>> {
        vec![
            Box::new(m20261108_000001_create_schema::Migration),
            Box::new(m20261108_000002_row_level_security::Migration),
        ]
    }
}
