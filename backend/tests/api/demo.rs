// The demonstration company (seed-demo, 08 §4)

use decisao::demo::{self, Options};
use serde_json::json;

use crate::support::*;

// A count in the schema of the company; $1, when the SQL has it, is the company
async fn scalar(api: &Api, sql: &str, cnpj: &str) -> i64 {
    if !sql.contains("$1") {
        return api.count_in(cnpj, sql).await;
    }
    sqlx::query_scalar(sqlx::AssertSqlSafe(sql.to_string()))
        .bind(cnpj)
        .fetch_one(&mut *api.in_company(cnpj).await)
        .await
        .unwrap()
}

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
    let count = |sql: &'static str| scalar(&api, sql, &cnpj);
    assert_eq!(
        count("select count(*) from warehouse").await,
        3
    );

    // Every user signs in with the password; none of their e-mails waits to be sent
    for user in &outcome.users {
        let body = json!({"email": user.email, "password": "Demo-Teste-2026"});
        api.post("/v1/auth/signin", body, None).await.expect(200);
    }
    assert_eq!(
        count("select count(*) from email_outbox where company_id = $1").await,
        0
    );

    // The operation spreads over the last 90 days, never in the future
    assert!(
        count("select count(distinct issue_date) from sales_order").await > 60
    );
    assert_eq!(
        count(
            "select count(*) from sales_order where (issue_date < (now() at time zone 'America/Sao_Paulo')::date - 91 or completed_at > now())"
        )
        .await,
        0
    );
    assert_eq!(
        count("select count(*) from stock_movement where occurred_at > now()")
            .await,
        0
    );
    assert_eq!(
        count(
            "select count(*) from financial_transaction where transaction_date > (now() at time zone 'America/Sao_Paulo')::date"
        )
        .await,
        0
    );
    assert!(
        count(
            "select count(*) from sales_order where issue_date < (now() at time zone 'America/Sao_Paulo')::date - 60"
        )
        .await
            > 30
    );
    // Each cash session was closed; no stock went below zero; some receivables and payables are open
    assert_eq!(
        count("select count(*) from cash_session where status <> 'closed'")
            .await,
        0
    );
    assert_eq!(
        count("select count(*) from stock_balance where quantity < 0").await,
        0
    );
    assert!(
        count(
            "select count(*) from financial_installment where status = 'open'"
        )
        .await
            > 0
    );
    assert!(
        count("select count(distinct status) from service_order").await >= 4
    );

    // The same company is not made twice
    let again = demo::run(&api.base, api.state.db.clone(), options, false)
        .await
        .expect_err("a second company");
    assert!(again.contains("already registered"), "{again}");
}
