//! The text search of the lists (?q=) without accents and case (02 §8.1): the extensions
//! unaccent and pg_trgm, and public.search_text(v), what both sides of the comparison go
//! through ("João" and "JOAO" are both "joao"). The accents go first, so lower() works under
//! any ctype (under C it lowers ASCII only).
//!
//! unaccent() is only STABLE, and an index takes IMMUTABLE expressions alone: search_text is
//! the IMMUTABLE wrapper that lets the companies index it (company/m20261106_000001_search).
//! Neither sea-query nor SeaORM builds a CREATE FUNCTION, so that statement is text, as the
//! CREATE SCHEMA of core/db.rs; the extensions are sea-query's.

use sea_orm_migration::prelude::*;
use sea_orm_migration::sea_query::extension::postgres::Extension;

/// The two extensions, in public
const EXTENSIONS: [&str; 2] = ["unaccent", "pg_trgm"];

/// search_text(v) = lower(unaccent(v)), with the dictionary named so it does not depend on
/// the search_path
const SEARCH_TEXT: &str = "create or replace function public.search_text(value text) \
     returns text language sql immutable strict parallel safe \
     as $$ select lower(public.unaccent('public.unaccent'::regdictionary, value)) $$";

#[derive(DeriveMigrationName)]
pub struct Migration;

#[async_trait::async_trait]
impl MigrationTrait for Migration {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        for name in EXTENSIONS {
            let create = Extension::create()
                .name(name)
                .schema("public")
                .if_not_exists()
                .to_owned();
            db.execute_unprepared(&create.to_string(PostgresQueryBuilder))
                .await?;
        }
        db.execute_unprepared(SEARCH_TEXT).await?;
        Ok(())
    }

    async fn down(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        db.execute_unprepared("drop function if exists public.search_text(text)")
            .await?;
        for name in EXTENSIONS.iter().rev() {
            let drop = Extension::drop().name(*name).if_exists().to_owned();
            db.execute_unprepared(&drop.to_string(PostgresQueryBuilder))
                .await?;
        }
        Ok(())
    }
}
