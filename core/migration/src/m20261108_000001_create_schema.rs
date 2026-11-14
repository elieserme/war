//! The schema of the API: the global tables (companies, users, tokens, e-mails) and the
//! company tables, with `tenant_id` leading their keys (tenant by discriminator). The same
//! model as the Go and .NET APIs (docs/03-modelo-de-dados.md); the extensions `unaccent` and
//! `pg_trgm` are created beforehand by a superuser (docker/init.sql).

use sea_orm_migration::prelude::*;

#[derive(DeriveMigrationName)]
pub struct Migration;

#[async_trait::async_trait]
impl MigrationTrait for Migration {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        manager
            .get_connection()
            .execute_unprepared(include_str!("m20261108_000001_create_schema.sql"))
            .await?;
        Ok(())
    }

    async fn down(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        manager
            .get_connection()
            .execute_unprepared("drop schema public cascade; create schema public;")
            .await?;
        Ok(())
    }
}
