//! Trigram indexes of the searched columns of the large tables, on public.search_text
//! (global/m20261106_000001_search): the search like '%x%' of a list (core/filters.rs
//! `search`) uses them.

use sea_orm_migration::prelude::*;

/// (table, column) of each index, named ix_<table>_search_<column>
const SEARCHED: &[(&str, &str)] = &[
    ("product", "name"),
    ("product", "sku"),
    ("product", "barcode"),
    ("partner", "name"),
    ("partner", "trade_name"),
    ("partner", "document"),
    ("partner", "email"),
    ("partner", "phone"),
    ("partner", "mobile"),
    ("sales_order", "code"),
    ("sales_order", "customer_name"),
    ("sales_order", "customer_document"),
    ("financial_title", "code"),
    ("financial_title", "description"),
    ("financial_title", "document_number"),
    ("service_order", "code"),
    ("service_order", "contact_name"),
    ("service_order", "reported_issue"),
    ("service_order_equipment", "serial_number"),
    ("service_order_equipment", "imei"),
    ("service_order_equipment", "model"),
];

fn name(table: &str, column: &str) -> String {
    format!("ix_{table}_search_{column}")
}

#[derive(DeriveMigrationName)]
pub struct Migration;

#[async_trait::async_trait]
impl MigrationTrait for Migration {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        for (table, column) in SEARCHED {
            // using gin (public.search_text(column) public.gin_trgm_ops)
            let text = IndexColumn::from(
                Func::cust("public.search_text").arg(Expr::col(Alias::new(*column))),
            )
            .with_operator_class("public.gin_trgm_ops");
            manager
                .create_index(
                    Index::create()
                        .name(name(table, column))
                        .table(Alias::new(*table))
                        .col(text)
                        .index_type(IndexType::Custom("gin".into_iden()))
                        .to_owned(),
                )
                .await?;
        }
        Ok(())
    }

    async fn down(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        for (table, column) in SEARCHED {
            manager
                .drop_index(Index::drop().name(name(table, column)).to_owned())
                .await?;
        }
        Ok(())
    }
}
