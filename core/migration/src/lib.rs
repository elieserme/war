pub use sea_orm_migration::prelude::*;

mod m20261108_000001_create_schema;
mod m20261108_000002_row_level_security;
mod m20261110_000003_drop_row_level_security;

/// What a superuser applies after the migrations (privileged.sql): what the owner may not do
pub const PRIVILEGED: &str = include_str!("privileged.sql");

pub struct Migrator;

#[async_trait::async_trait]
impl MigratorTrait for Migrator {
    fn migrations() -> Vec<Box<dyn MigrationTrait>> {
        vec![
            Box::new(m20261108_000001_create_schema::Migration),
            Box::new(m20261108_000002_row_level_security::Migration),
            Box::new(m20261110_000003_drop_row_level_security::Migration),
        ]
    }
}
