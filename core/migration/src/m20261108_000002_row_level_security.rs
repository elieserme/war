//! Row level security on the company tables: a row is seen and written only by a session
//! whose `app.tenant_id` is its `tenant_id`. Forced, so it also holds for the owner of the
//! tables; a superuser, a `BYPASSRLS` role and the cascades of the foreign keys are not
//! subject to it.

use sea_orm_migration::prelude::*;

#[derive(DeriveMigrationName)]
pub struct Migration;

/// The company tables of this migration (a later table adds its own policy)
pub const TENANT_TABLES: [&str; 46] = [
    "audit_revision",
    "audit_record",
    "document_sequence",
    "role",
    "store",
    "membership",
    "membership_role",
    "membership_store",
    "unit",
    "brand",
    "brand_model",
    "color",
    "warehouse",
    "financial_account",
    "payment_method",
    "payment_term",
    "financial_category",
    "product_category",
    "partner",
    "partner_address",
    "partner_contact",
    "product",
    "product_image",
    "stock_balance",
    "stock_movement",
    "stock_transfer",
    "stock_transfer_item",
    "inventory_count",
    "inventory_count_item",
    "cost_center",
    "financial_title",
    "financial_installment",
    "financial_transaction",
    "financial_transfer",
    "purchase_order",
    "purchase_order_item",
    "purchase_receipt",
    "purchase_receipt_item",
    "cash_session",
    "sales_order",
    "sales_order_item",
    "sales_order_payment",
    "service_order",
    "service_order_equipment",
    "service_order_item",
    "service_order_status_history",
];

#[async_trait::async_trait]
impl MigrationTrait for Migration {
    async fn up(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        for table in TENANT_TABLES {
            db.execute_unprepared(&format!(
                "alter table {table} enable row level security;
                 alter table {table} force row level security;
                 create policy tenant_isolation on {table}
                     using (tenant_id = current_setting('app.tenant_id', true))
                     with check (tenant_id = current_setting('app.tenant_id', true));"
            ))
            .await?;
        }
        Ok(())
    }

    async fn down(&self, manager: &SchemaManager) -> Result<(), DbErr> {
        let db = manager.get_connection();
        for table in TENANT_TABLES {
            db.execute_unprepared(&format!(
                "drop policy if exists tenant_isolation on {table};
                 alter table {table} no force row level security;
                 alter table {table} disable row level security;"
            ))
            .await?;
        }
        Ok(())
    }
}
