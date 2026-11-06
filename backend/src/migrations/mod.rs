//! The migrations of the database, on sea-orm-migration: global/ for the tables in public,
//! company/ for the tables of each company, in its schema. They run in core/migrate.rs.
//! A change of a table is a new migration at the end of its list; the entities
//! (src/entities) follow the tables.

use sea_orm_migration::MigrationTrait;

mod company {
    pub mod m20261105_000001_company;
    pub mod m20261106_000001_search;
}

mod global {
    pub mod m20261105_000001_global;
    pub mod m20261106_000001_search;
}

pub fn global() -> Vec<Box<dyn MigrationTrait>> {
    vec![
        Box::new(global::m20261105_000001_global::Migration),
        Box::new(global::m20261106_000001_search::Migration),
    ]
}

pub fn company() -> Vec<Box<dyn MigrationTrait>> {
    vec![
        Box::new(company::m20261105_000001_company::Migration),
        Box::new(company::m20261106_000001_search::Migration),
    ]
}
