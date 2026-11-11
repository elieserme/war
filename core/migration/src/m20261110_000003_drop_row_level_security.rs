//! The row level security is gone (04 §2): the API filters by `tenant_id` in every query of
//! the company and names it in every insert, so the policies, the forced rows and the
//! default of `tenant_id` (`current_setting('app.tenant_id')`) go away. The tables keep
//! their `tenant_id` column: it is what the filters and the inserts name.

use sea_orm_migration::prelude::*;

use super::m20261108_000002_row_level_security::TENANT_TABLES;

#[derive(DeriveMigrationName)]
pub struct Migration;

#[async_trait::async_trait]
impl MigrationTrait for Migration {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        for table in TENANT_TABLES {
            db.execute_unprepared(&format!(
                "drop policy if exists tenant_isolation on {table};
                 alter table {table} no force row level security;
                 alter table {table} disable row level security;
                 alter table {table} alter column tenant_id drop default;"
            ))
            .await?;
        }
        Ok(())
    }

    async fn down(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        for table in TENANT_TABLES {
            db.execute_unprepared(&format!(
                "alter table {table} enable row level security;
                 alter table {table} force row level security;
                 create policy tenant_isolation on {table}
                     using (tenant_id = current_setting('app.tenant_id', true))
                     with check (tenant_id = current_setting('app.tenant_id', true));
                 alter table {table} alter column tenant_id set default current_setting('app.tenant_id');"
            ))
            .await?;
        }
        Ok(())
    }
}
