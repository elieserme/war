// Titles, installments, settlements, entries, transfers and statements (04 §10, §11.6)

use chrono::{Days, NaiveDate};
use serde_json::{Value, json};

use crate::support::*;

async fn category(api: &Api, session: &Session, code: &str) -> String {
    s(
        &api.get(
            &format!("/v1/financial-categories?code={code}"),
            Some(session),
        )
        .await
        .expect(200),
        "[0].id",
    )
}

async fn account(api: &Api, session: &Session, name: &str) -> String {
    api.create(
        session,
        "/v1/financial-accounts",
        json!({"name": name, "kind": "checking", "openingBalance": "1000"}),
    )
    .await
}

fn today() -> NaiveDate {
    (chrono::Utc::now() - chrono::Duration::hours(3)).date_naive()
}

async fn balance(api: &Api, session: &Session, account: &str) -> String {
    s(
        &api.get(&format!("/v1/financial-accounts/{account}"), Some(session))
            .await
            .expect(200),
        "currentBalance",
    )
}

#[tokio::test]
async fn a_title_is_split_by_the_term_with_the_cents_in_the_first() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let term = s(
        &api.get("/v1/payment-terms?name=30/60/90", o)
            .await
            .expect(200),
        "[0].id",
    );
    let body = json!({
        "kind": "payable",
        "description": "Aluguel",
        "categoryId": category(&api, &owner, "2.05").await,
        "totalAmount": "100",
        "paymentTermId": term,
        "firstDueDate": "2026-11-01",
    });
    let id = api.create(&owner, "/v1/financial-titles", body).await;
    let title = api
        .get(&format!("/v1/financial-titles/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&title, "code"), "TIT-000001");
    assert_eq!(s(&title, "status"), "open");
    assert_eq!(s(&title, "sourceType"), "manual");
    assert_eq!(s(&title, "competenceDate"), s(&title, "issueDate"));
    assert!(title.get("paymentTermId").is_none());
    assert_eq!(
        all(&title["installments"], "amount"),
        ["33.34", "33.33", "33.33"]
    );
    assert_eq!(
        all(&title["installments"], "dueDate"),
        ["2026-12-01", "2026-12-31", "2027-01-30"]
    );
    assert_eq!(s(&title, "installments[0].installmentsCount"), "3");
    assert_eq!(s(&title, "installments[2].remaining"), "33.33");
    // A PUT with the installments in another order numbers them by due date
    let mut changed = title.clone();
    let installments = changed["installments"].as_array_mut().unwrap();
    installments.reverse();
    installments[0]["dueDate"] = json!("2026-11-15");
    api.put(&format!("/v1/financial-titles/{id}"), changed, o)
        .await
        .expect(204);
    let title = api
        .get(&format!("/v1/financial-titles/{id}"), o)
        .await
        .expect(200);
    assert_eq!(
        all(&title["installments"], "dueDate"),
        ["2026-11-15", "2026-12-01", "2026-12-31"]
    );
    assert_eq!(
        all(&title["installments"], "installmentNumber"),
        ["1", "2", "3"]
    );
    assert_eq!(
        all(&title["installments"], "amount"),
        ["33.33", "33.34", "33.33"]
    );
    // The installments given must add up to the total; the category must be of the kind
    let luz = category(&api, &owner, "2.06").await;
    let body = json!({"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100",
        "installments": [{"dueDate": "2026-11-10", "amount": "90"}]});
    api.post("/v1/financial-titles", body, o)
        .await
        .invalid("installments");
    let body = json!({"kind": "receivable", "description": "Luz", "categoryId": luz, "totalAmount": "100"});
    api.post("/v1/financial-titles", body, o)
        .await
        .invalid("categoryId");
    let body = json!({"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "paymentTermId": uuid_v7()});
    api.post("/v1/financial-titles", body, o)
        .await
        .invalid("paymentTermId");
    let body = json!({"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "paymentTermId": "x"});
    api.post("/v1/financial-titles", body, o)
        .await
        .problem(400, "bad_request");
    let body = json!({"kind": "payable", "description": "Luz", "categoryId": luz, "totalAmount": "100", "partnerId": uuid_v7()});
    api.post("/v1/financial-titles", body, o)
        .await
        .invalid("partnerId");
    assert_eq!(
        all(
            &api.get(
                "/v1/financial-titles?dueFrom=2026-12-31&dueTo=2026-12-31",
                o
            )
            .await
            .expect(200),
            "id"
        ),
        [id.as_str()]
    );
    assert_eq!(
        api.get("/v1/financial-titles?dueFrom=2030-01-01", o)
            .await
            .expect(200),
        json!([])
    );
}

#[tokio::test]
async fn settlements_pay_the_installments_and_move_the_account() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let bank = account(&api, &owner, "Banco").await;
    let past = (today() - Days::new(10)).to_string();
    let future = (today() + Days::new(30)).to_string();
    let body = json!({
        "kind": "receivable",
        "description": "Serviço",
        "categoryId": category(&api, &owner, "1.02").await,
        "totalAmount": "300",
        "installments": [{"dueDate": past, "amount": "100"}, {"dueDate": future, "amount": "200"}],
    });
    let id = api.create(&owner, "/v1/financial-titles", body).await;
    let installments = all(
        &api.get(&format!("/v1/financial-titles/{id}"), o)
            .await
            .expect(200)["installments"],
        "id",
    );
    // A past due installment is overdue; a part of it is settled with interest
    let overdue = api
        .get("/v1/financial-installments?overdue=true", o)
        .await
        .expect(200);
    assert_eq!(all(&overdue, "id"), [installments[0].as_str()]);
    assert_eq!(overdue[0]["overdue"], json!(true));
    assert_eq!(s(&overdue, "[0].titleCode"), "TIT-000001");
    assert_eq!(
        api.get("/v1/financial-titles?overdue=true", o)
            .await
            .expect(200)
            .as_array()
            .map(Vec::len),
        Some(1)
    );
    let path = format!("/v1/financial-installments/{}/settle", installments[0]);
    let partial = api
        .post(
            &path,
            json!({"accountId": bank, "amount": "40", "interest": "2"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&partial, "status"), "partial");
    assert_eq!(s(&partial, "remaining"), "60.00");
    assert_eq!(balance(&api, &owner, &bank).await, "1042.00");
    assert_eq!(
        s(
            &api.get(&format!("/v1/financial-titles/{id}"), o)
                .await
                .expect(200),
            "status"
        ),
        "partial"
    );
    // More than what is left is refused; the rest, with a discount, pays it
    let error = api
        .post(&path, json!({"accountId": bank, "amount": "61"}), o)
        .await
        .expect(422);
    assert_eq!(
        error["errors"]["amount"],
        json!(["O valor deve ser maior que zero e até 60."])
    );
    api.post(&path, json!({"accountId": bank, "paidAt": future}), o)
        .await
        .invalid("paidAt");
    api.post(&path, json!({"amount": "1"}), o)
        .await
        .invalid("accountId");
    let batch = json!({"accountId": bank, "items": [{"installmentId": installments[0], "discount": "5"}, {"installmentId": installments[1]}]});
    let settled = api
        .post("/v1/financial-installments/settle-batch", batch, o)
        .await
        .expect(200);
    assert_eq!(all(&settled, "status"), ["paid", "paid"]);
    assert_eq!(balance(&api, &owner, &bank).await, "1297.00");
    let title = api
        .get(&format!("/v1/financial-titles/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&title, "status"), "paid");
    assert_eq!(s(&title, "paidAmount"), "300.00");
    assert_eq!(s(&title, "installments[0].discountAmount"), "5.00");
    api.post(&path, json!({"accountId": bank}), o)
        .await
        .problem(409, "invalid_status");
    // Reversing a settlement reopens its installment
    let settlements = api
        .get(
            &format!("/v1/financial-transactions?accountId={bank}&kind=settlement"),
            o,
        )
        .await
        .expect(200);
    assert_eq!(settlements.as_array().map(Vec::len), Some(3));
    let settlement = s(&settlements, "[0].id");
    let reversal = api
        .post(
            &format!("/v1/financial-transactions/{settlement}/reverse"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&reversal, "kind"), "reversal");
    assert_eq!(s(&reversal, "reversalOf"), settlement);
    api.post(
        &format!("/v1/financial-transactions/{settlement}/reverse"),
        json!(null),
        o,
    )
    .await
    .problem(409, "already_reversed");
    let again = s(&reversal, "id");
    api.post(
        &format!("/v1/financial-transactions/{again}/reverse"),
        json!(null),
        o,
    )
    .await
    .problem(409, "not_reversible");
    assert_eq!(
        s(
            &api.get(&format!("/v1/financial-titles/{id}"), o)
                .await
                .expect(200),
            "status"
        ),
        "partial"
    );
    // A title with settlements is neither cancelled nor changed
    api.post(
        &format!("/v1/financial-titles/{id}/cancel"),
        json!({"reason": "Erro"}),
        o,
    )
    .await
    .problem(409, "title_has_settlements");
    api.delete(&format!("/v1/financial-titles/{id}"), o)
        .await
        .problem(409, "invalid_status");
    // The history of the title has each settlement and the reversal (the batch is one revision)
    let revisions = api
        .get(&format!("/v1/financial-titles/{id}/revisions"), o)
        .await
        .expect(200);
    assert_eq!(
        all(&revisions, "type"),
        ["create", "update", "update", "update"]
    );
    let missing = json!({"accountId": bank, "items": [{"installmentId": uuid_v7()}]});
    api.post("/v1/financial-installments/settle-batch", missing, o)
        .await
        .invalid("items[0].installmentId");
    api.post(
        &format!("/v1/financial-installments/{}/settle", uuid_v7()),
        json!({"accountId": bank}),
        o,
    )
    .await
    .expect(404);
}

#[tokio::test]
async fn entries_and_transfers_make_the_statement() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let bank = account(&api, &owner, "Banco").await;
    let other = account(&api, &owner, "Poupança").await;
    let today = today().to_string();
    let body = json!({"accountId": bank, "direction": "debit", "amount": "150.5", "description": "Conta de luz",
        "categoryId": category(&api, &owner, "2.06").await});
    let created = api.post("/v1/financial-transactions", body, o).await;
    assert!(
        created
            .header("location")
            .unwrap()
            .contains("/v1/financial-transactions/")
    );
    assert_eq!(s(&created.expect(201), "balanceAfter"), "849.50");
    let body = json!({"accountId": bank, "direction": "credit", "amount": "1", "description": "X",
        "categoryId": category(&api, &owner, "2.06").await});
    api.post("/v1/financial-transactions", body, o)
        .await
        .invalid("categoryId");
    let transfer = api
        .create(
            &owner,
            "/v1/financial-transfers",
            json!({"fromAccountId": bank, "toAccountId": other, "amount": "49.5"}),
        )
        .await;
    assert_eq!(balance(&api, &owner, &bank).await, "800.00");
    assert_eq!(balance(&api, &owner, &other).await, "1049.50");
    let path = format!("/v1/financial-accounts/{bank}/statement?dateFrom={today}&dateTo={today}");
    let statement = api.get(&path, o).await.expect(200);
    assert_eq!(s(&statement, "openingBalance"), "1000.00");
    assert_eq!(s(&statement, "debits"), "200.00");
    assert_eq!(s(&statement, "closingBalance"), "800.00");
    assert_eq!(
        all(&statement["transactions"], "kind"),
        ["manual", "transfer"]
    );
    api.get(
        &format!("/v1/financial-accounts/{bank}/statement?dateFrom=2026-02-01&dateTo=2026-01-01"),
        o,
    )
    .await
    .invalid("dateFrom");
    // A transfer is not changed; deleting it reverses both sides
    let body = json!({"fromAccountId": bank, "toAccountId": other, "amount": "1"});
    api.put(&format!("/v1/financial-transfers/{transfer}"), body, o)
        .await
        .expect(409);
    api.post(
        "/v1/financial-transfers",
        json!({"fromAccountId": bank, "toAccountId": bank, "amount": "1"}),
        o,
    )
    .await
    .invalid("toAccountId");
    api.delete(&format!("/v1/financial-transfers/{transfer}"), o)
        .await
        .expect(204);
    assert_eq!(balance(&api, &owner, &bank).await, "849.50");
    assert_eq!(balance(&api, &owner, &other).await, "1000.00");
    let transfers = api
        .get(
            &format!("/v1/financial-transactions?accountId={bank}&kind=transfer"),
            o,
        )
        .await
        .expect(200);
    api.post(
        &format!(
            "/v1/financial-transactions/{}/reverse",
            s(&transfers, "[0].id")
        ),
        json!(null),
        o,
    )
    .await
    .problem(409, "not_reversible");
    // With entries, the opening balance no longer changes; other fields do
    let body = json!({"name": "Banco", "kind": "checking", "openingBalance": "10"});
    api.put(&format!("/v1/financial-accounts/{bank}"), body, o)
        .await
        .invalid("openingBalance");
    let body = json!({"name": "Banco do Brasil", "kind": "checking", "openingBalance": "1000", "currentBalance": "1"});
    api.put(&format!("/v1/financial-accounts/{bank}"), body, o)
        .await
        .expect(204);
    assert_eq!(balance(&api, &owner, &bank).await, "849.50");
    // A new account changes its opening balance freely
    let fresh = account(&api, &owner, "Nova").await;
    let body = json!({"name": "Nova", "kind": "checking", "openingBalance": "10"});
    api.put(&format!("/v1/financial-accounts/{fresh}"), body, o)
        .await
        .expect(204);
    assert_eq!(balance(&api, &owner, &fresh).await, "10.00");
}

#[tokio::test]
async fn a_title_without_settlements_is_cancelled() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let body = json!({"kind": "payable", "description": "Internet", "categoryId": category(&api, &owner, "2.08").await,
        "totalAmount": "99.9"});
    let id = api.create(&owner, "/v1/financial-titles", body).await;
    api.post(&format!("/v1/financial-titles/{id}/cancel"), json!({}), o)
        .await
        .invalid("reason");
    let cancelled = api
        .post(
            &format!("/v1/financial-titles/{id}/cancel"),
            json!({"reason": "Lançado em dobro"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(s(&cancelled, "installments[0].status"), "cancelled");
    assert_eq!(s(&cancelled, "cancelReason"), "Lançado em dobro");
    let installment = s(&cancelled, "installments[0].id");
    let bank = account(&api, &owner, "Banco").await;
    let path = format!("/v1/financial-installments/{installment}/settle");
    api.post(&path, json!({"accountId": bank}), o)
        .await
        .problem(409, "invalid_status");
    api.post(
        &format!("/v1/financial-titles/{id}/cancel"),
        json!({"reason": "De novo"}),
        o,
    )
    .await
    .problem(409, "invalid_status");
}

#[tokio::test]
async fn the_chart_of_accounts_is_a_tree() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let tree = api
        .get("/v1/financial-categories/tree", o)
        .await
        .expect(200);
    assert_eq!(all(&tree, "data.code"), ["1", "2"]);
    assert_eq!(s(&tree, "[0].children[0].data.code"), "1.01");
    let income = s(&tree, "[0].data.id");
    let expense = s(&tree, "[1].data.id");
    api.delete(&format!("/v1/financial-categories/{income}"), o)
        .await
        .problem(409, "system_record");
    let body = json!({"name": "Aluguel recebido", "kind": "income", "parentId": expense});
    api.post("/v1/financial-categories", body, o)
        .await
        .invalid("parentId");
    let id = api
        .create(
            &owner,
            "/v1/financial-categories",
            json!({"code": "1.99", "name": "Outras", "kind": "income", "parentId": income}),
        )
        .await;
    let category = api
        .get(&format!("/v1/financial-categories/{id}"), o)
        .await
        .expect(200);
    assert_eq!(category["isSystem"], json!(false));
    let mut root = api
        .get(&format!("/v1/financial-categories/{income}"), o)
        .await
        .expect(200);
    root["parentId"] = json!(id);
    api.put(&format!("/v1/financial-categories/{income}"), root, o)
        .await
        .invalid("parentId");
    api.delete(&format!("/v1/financial-categories/{id}"), o)
        .await
        .expect(204);
    let center = api
        .create(
            &owner,
            "/v1/cost-centers",
            json!({"code": "ADM", "name": "Administrativo"}),
        )
        .await;
    assert_eq!(
        all(
            &api.get("/v1/cost-centers?q=adm", o).await.expect(200),
            "id"
        ),
        [center.as_str()]
    );
}

#[tokio::test]
async fn finance_needs_its_permissions() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let finance = api.member(&owner, "finance").await;
    api.get("/v1/financial-titles", Some(&seller))
        .await
        .expect(403);
    api.get("/v1/financial-installments", Some(&seller))
        .await
        .expect(403);
    api.get("/v1/financial-transactions", Some(&seller))
        .await
        .expect(403);
    api.get("/v1/financial-installments", Some(&finance))
        .await
        .expect(200);
    let body = json!({"kind": "payable", "description": "Água", "categoryId": category(&api, &owner, "2.07").await, "totalAmount": "10"});
    let id = api.create(&finance, "/v1/financial-titles", body).await;
    let title: Value = api
        .get(&format!("/v1/financial-titles/{id}"), Some(&finance))
        .await
        .expect(200);
    assert_eq!(s(&title, "totalAmount"), "10.00");
}
