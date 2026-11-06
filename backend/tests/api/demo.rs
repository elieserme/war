// The demonstration company (seed-demo, 08 §4)

use chrono::{Days, NaiveDate, Utc};
use decisao::core::ids;
use decisao::demo::{self, Options};
use decisao::entities::company::{
    cash_session, financial_installment, financial_transaction, sales_order, service_order,
    stock_balance, stock_movement, warehouse,
};
use decisao::entities::global::email_outbox;
use rust_decimal::Decimal;
use sea_orm::sea_query::Condition;
use sea_orm::{ColumnTrait, EntityTrait, QueryFilter, QuerySelect};
use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn the_demo_company_has_90_days_of_operation() {
    // Reaches into the Rust API
    if external() {
        return;
    }
    let api = Api::start().await;
    let digits = 100 + rand::random_range(0..900);
    let cnpj = demo::cnpj(&format!("DEMOT{digits}0001"));
    let options = Options {
        cnpj: Some(cnpj.clone()),
        password: Some("Demo-Teste-2026".into()),
        ..Options::default()
    };
    let outcome = demo::run(&api.base, api.state.db.clone(), options.clone(), false)
        .await
        .expect("the demo company");

    assert_eq!(outcome.company_id, cnpj);
    let mut roles: Vec<&str> = outcome.users.iter().map(|u| u.role.as_str()).collect();
    roles.sort();
    assert_eq!(
        roles,
        [
            "admin",
            "finance",
            "manager",
            "owner",
            "seller",
            "stock_keeper",
            "technician"
        ]
    );
    assert_eq!(outcome.counts["salesOrders"], 200);
    assert_eq!(outcome.counts["products"], 150);
    assert_eq!(outcome.counts["services"], 20);
    assert_eq!(outcome.counts["purchaseOrders"], 15);
    assert_eq!(outcome.counts["serviceOrders"], 40);
    assert_eq!(outcome.counts["customers"], 30);
    assert_eq!(outcome.counts["suppliers"], 8);
    let count = |select| api.count_in(&cnpj, select);
    assert_eq!(api.count_in(&cnpj, warehouse::Entity::find()).await, 3);

    // Every user signs in with the password; none of their e-mails waits to be sent
    for user in &outcome.users {
        let body = json!({"email": user.email, "password": "Demo-Teste-2026"});
        api.post("/v1/auth/signin", body, None).await.expect(200);
    }
    assert_eq!(
        api.count_in(
            &cnpj,
            email_outbox::Entity::find().filter(email_outbox::Column::CompanyId.eq(&cnpj))
        )
        .await,
        0
    );

    // The operation spreads over the last 90 days, never in the future
    let (today, now) = (ids::today(), Utc::now());
    let tx = api.in_company(&cnpj).await;
    let days: Vec<NaiveDate> = sales_order::Entity::find()
        .select_only()
        .column(sales_order::Column::IssueDate)
        .distinct()
        .into_tuple()
        .all(&tx)
        .await
        .unwrap();
    assert!(days.len() > 60);
    let statuses: Vec<String> = service_order::Entity::find()
        .select_only()
        .column(service_order::Column::Status)
        .distinct()
        .into_tuple()
        .all(&tx)
        .await
        .unwrap();
    assert!(statuses.len() >= 4);
    drop(tx);
    let before = |days: u64| today.checked_sub_days(Days::new(days)).unwrap();
    assert_eq!(
        count(
            sales_order::Entity::find().filter(
                Condition::any()
                    .add(sales_order::Column::IssueDate.lt(before(91)))
                    .add(sales_order::Column::CompletedAt.gt(now))
            )
        )
        .await,
        0
    );
    assert_eq!(
        api.count_in(
            &cnpj,
            stock_movement::Entity::find().filter(stock_movement::Column::OccurredAt.gt(now))
        )
        .await,
        0
    );
    assert_eq!(
        api.count_in(
            &cnpj,
            financial_transaction::Entity::find()
                .filter(financial_transaction::Column::TransactionDate.gt(today))
        )
        .await,
        0
    );
    assert!(
        count(sales_order::Entity::find().filter(sales_order::Column::IssueDate.lt(before(60))))
            .await
            > 30
    );
    // Each cash session was closed; no stock went below zero; some receivables and payables are open
    assert_eq!(
        api.count_in(
            &cnpj,
            cash_session::Entity::find().filter(cash_session::Column::Status.ne("closed"))
        )
        .await,
        0
    );
    assert_eq!(
        api.count_in(
            &cnpj,
            stock_balance::Entity::find().filter(stock_balance::Column::Quantity.lt(Decimal::ZERO))
        )
        .await,
        0
    );
    assert!(
        api.count_in(
            &cnpj,
            financial_installment::Entity::find()
                .filter(financial_installment::Column::Status.eq("open"))
        )
        .await
            > 0
    );

    // The same company is not made twice
    let again = demo::run(&api.base, api.state.db.clone(), options, false)
        .await
        .expect_err("a second company");
    assert!(again.contains("already registered"), "{again}");
}
