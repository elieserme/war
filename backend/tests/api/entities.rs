//! The SeaORM entities (src/entities) against the tables the migrations create: every
//! entity reads its table, column by column, and every table has its entity. A migration
//! of the Go API that adds or changes a column fails here until the entities are generated
//! again (backend/README).

use crate::support::*;
use decisao::entities::{company, global};
use sea_orm::sea_query::{Asterisk, Expr, ExprTrait, Func, Query};
use sea_orm::{ConnectionTrait, EntityTrait, QuerySelect};

/// Each entity reads up to 5 rows of its table on conn: a missing column or another type
/// is an error
macro_rules! read_all {
    ($conn:expr, $module:ident : [$($entity:ident),+ $(,)?]) => {{
        let mut count = 0usize;
        $(
            $module::$entity::Entity::find()
                .limit(5)
                .all($conn)
                .await
                .unwrap_or_else(|e| panic!("{}: {e}", stringify!($entity)));
            count += 1;
        )+
        count
    }};
}

async fn tables(conn: &impl ConnectionTrait, schema: &str) -> i64 {
    let count = Query::select()
        .expr(Func::count(Expr::col(Asterisk)))
        .from(("information_schema", "tables"))
        .and_where(Expr::col("table_schema").eq(schema))
        .and_where(Expr::col("table_type").eq("BASE TABLE"))
        .and_where(Expr::col("table_name").is_not_in(["seaql_migrations", "company_migrations"]))
        .to_owned();
    let row = conn.query_one(&count).await.unwrap().unwrap();
    row.try_get_by_index(0).unwrap()
}

#[tokio::test]
async fn the_entities_match_the_tables() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let owner = api.signup("Entidades").await;
    // The seed of the signup gives rows to decode to roles, units, accounts, ...
    let conn = api.state.db.read(&owner.company_id).await.unwrap();
    let company = read_all!(&*conn, company: [audit_record, audit_revision, brand, brand_model, cash_session, color, cost_center, document_sequence, financial_account, financial_category, financial_installment, financial_title, financial_transaction, financial_transfer, inventory_count, inventory_count_item, membership, membership_role, membership_store, partner, partner_address, partner_contact, payment_method, payment_term, product, product_category, product_image, purchase_order, purchase_order_item, purchase_receipt, purchase_receipt_item, role, sales_order, sales_order_item, sales_order_payment, service_order, service_order_equipment, service_order_item, service_order_status_history, stock_balance, stock_movement, stock_transfer, stock_transfer_item, store, unit, warehouse]);
    let global = read_all!(&*conn, global: [company, custom_user, email_outbox, invitation, password_reset_token, permission, refresh_token, user_company]);
    let schema = format!("t_{}", owner.company_id.to_lowercase());
    assert_eq!(
        company as i64,
        tables(&*conn, &schema).await,
        "tables of {schema} without an entity"
    );
    assert_eq!(
        global as i64,
        tables(&*conn, "public").await,
        "tables of public without an entity"
    );
}
