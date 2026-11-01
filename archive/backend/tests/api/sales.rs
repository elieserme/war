// Sales, their stock and money, and the cash sessions (04 §8, §11.1, §11.3, §11.6)

use serde_json::{Value, json};

use crate::support::*;

/// A product with 10 in the default warehouse at cost 4
async fn stocked(api: &Api, owner: &Session, sku: &str, price: &str) -> String {
    let body = json!({"sku": sku, "name": format!("Produto {sku}"), "unitId": api.unit_id(owner, "UN").await, "salePrice": price});
    let id = api.create(owner, "/v1/products", body).await;
    let warehouse = s(
        &api.get("/v1/warehouses?isDefault=true", Some(owner))
            .await
            .expect(200),
        "[0].id",
    );
    let adjustment = json!({"warehouseId": warehouse, "reason": "initial",
        "items": [{"productId": id, "quantity": "10", "unitCost": "4"}]});
    api.post("/v1/stock/adjustments", adjustment, Some(owner))
        .await
        .expect(201);
    id
}

async fn method(api: &Api, session: &Session, kind: &str) -> String {
    s(
        &api.get(&format!("/v1/payment-methods?kind={kind}"), Some(session))
            .await
            .expect(200),
        "[0].id",
    )
}

async fn cash_account(api: &Api, session: &Session) -> String {
    s(
        &api.get("/v1/payment-methods?kind=cash", Some(session))
            .await
            .expect(200),
        "[0].financialAccountId",
    )
}

async fn open_cash(api: &Api, session: &Session, opening: &str) -> String {
    let body = json!({"storeId": api.store(session).await, "financialAccountId": cash_account(api, session).await,
        "openingAmount": opening});
    s(
        &api.post("/v1/cash-sessions/open", body, Some(session))
            .await
            .expect(201),
        "id",
    )
}

/// A sale of the first store with these items, to add fields to
async fn sale(api: &Api, session: &Session, items: Value) -> Value {
    json!({"storeId": api.store(session).await, "items": items})
}

async fn available(api: &Api, owner: &Session, product: &str) -> String {
    s(
        &api.get(
            &format!("/v1/stock/balances?productId={product}"),
            Some(owner),
        )
        .await
        .expect(200),
        "[0].available",
    )
}

async fn balance(api: &Api, owner: &Session, account: &str) -> String {
    s(
        &api.get(&format!("/v1/financial-accounts/{account}"), Some(owner))
            .await
            .expect(200),
        "currentBalance",
    )
}

#[tokio::test]
async fn a_quick_sale_takes_the_stock_and_the_money() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "19.90").await;
    let b = stocked(&api, &owner, "B", "149").await;
    let mut body = sale(&api, &owner, json!([{"productId": a, "quantity": "2"}, {"productId": b, "quantity": "1", "discountPercent": "5"}])).await;
    body["channel"] = json!("mobile");
    body["complete"] = json!(true);
    body["payments"] = json!([
        {"paymentMethodId": method(&api, &owner, "pix").await, "amount": "100.00"},
        {"paymentMethodId": method(&api, &owner, "cash").await, "amount": "81.35", "receivedAmount": "100"},
    ]);
    // Cash needs the operator's open session
    api.post("/v1/sales-orders", body.clone(), o)
        .await
        .problem(409, "cash_session_required");
    let session = open_cash(&api, &owner, "50").await;
    // 2 × 19.90 + 149 − 7.45 = 181.35
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let sale = api
        .get(&format!("/v1/sales-orders/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&sale, "code"), "PV-000001");
    assert_eq!(s(&sale, "status"), "completed");
    assert_eq!(s(&sale, "subtotal"), "188.80");
    assert_eq!(s(&sale, "discountAmount"), "7.45");
    assert_eq!(s(&sale, "total"), "181.35");
    assert_eq!(s(&sale, "changeAmount"), "18.65");
    assert_eq!(s(&sale, "totalCost"), "12.00");
    assert_eq!(s(&sale, "cashSessionId"), session);
    assert_eq!(s(&sale, "items[0].unitCost"), "4.0000");
    assert!(sale.get("complete").is_none());
    assert_eq!(available(&api, &owner, &a).await, "8.0000");
    // Each payment is a receivable already paid in its account
    let installments = api
        .get("/v1/financial-installments?sourceType=sales_order", o)
        .await
        .expect(200);
    assert_eq!(all(&installments, "status"), ["paid", "paid"]);
    let summary = api
        .get(&format!("/v1/cash-sessions/{session}/summary"), o)
        .await
        .expect(200);
    assert_eq!(s(&summary, "cashSales"), "81.35");
    assert_eq!(s(&summary, "expected"), "131.35");
    assert_eq!(all(&summary["methods"], "kind"), ["cash", "pix"]);
}

#[tokio::test]
async fn the_general_discount_is_apportioned_and_limited() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let a = stocked(&api, &owner, "A", "10").await;
    let b = stocked(&api, &owner, "B", "30").await;
    let mut body = sale(
        &api,
        &owner,
        json!([{"productId": a, "quantity": "1"}, {"productId": b, "quantity": "1"}]),
    )
    .await;
    body["generalDiscountAmount"] = json!("3.33");
    let calculated = api
        .post("/v1/sales-orders/calculate", body.clone(), Some(&owner))
        .await
        .expect(200);
    assert_eq!(s(&calculated, "total"), "36.67");
    assert_eq!(
        all(&calculated["items"], "apportionedDiscount"),
        ["0.83", "2.50"]
    );
    assert_eq!(all(&calculated["items"], "unitCode"), ["UN", "UN"]);
    // Above 10% needs sales.discount_override
    body["generalDiscountAmount"] = json!("5");
    api.post("/v1/sales-orders", body.clone(), Some(&seller))
        .await
        .problem(403, "discount_requires_approval");
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let sale = api
        .get(&format!("/v1/sales-orders/{id}"), Some(&owner))
        .await
        .expect(200);
    assert_eq!(s(&sale, "approvedDiscountBy"), owner.user_id);
}

#[tokio::test]
async fn a_confirmed_sale_reserves_the_stock() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "10").await;
    let id = api
        .create(
            &owner,
            "/v1/sales-orders",
            sale(&api, &owner, json!([{"productId": a, "quantity": "4"}])).await,
        )
        .await;
    let quote = api
        .post(&format!("/v1/sales-orders/{id}/quote"), json!(null), o)
        .await
        .expect(200);
    assert_eq!(s(&quote, "status"), "quote");
    assert!(quote["validUntil"].is_string());
    let confirmed = api
        .post(&format!("/v1/sales-orders/{id}/confirm"), json!(null), o)
        .await
        .expect(200);
    assert_eq!(s(&confirmed, "status"), "confirmed");
    assert_eq!(available(&api, &owner, &a).await, "6.0000");
    // Changing the items moves the reservation; more than available is refused
    let more = sale(&api, &owner, json!([{"productId": a, "quantity": "11"}])).await;
    api.put(&format!("/v1/sales-orders/{id}"), more, o)
        .await
        .problem(409, "insufficient_stock");
    let less = sale(&api, &owner, json!([{"productId": a, "quantity": "7"}])).await;
    api.put(&format!("/v1/sales-orders/{id}"), less, o)
        .await
        .expect(204);
    assert_eq!(available(&api, &owner, &a).await, "3.0000");
    let cancelled = api
        .post(
            &format!("/v1/sales-orders/{id}/cancel"),
            json!({"reason": "Desistiu"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(available(&api, &owner, &a).await, "10.0000");
    api.post(&format!("/v1/sales-orders/{id}/confirm"), json!(null), o)
        .await
        .expect(409);
}

#[tokio::test]
async fn store_credit_makes_an_open_receivable() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "100").await;
    let mut body = sale(&api, &owner, json!([{"productId": a, "quantity": "1"}])).await;
    body["complete"] = json!(true);
    body["payments"] = json!([{"paymentMethodId": method(&api, &owner, "store_credit").await, "amount": "100", "installments": 3}]);
    api.post("/v1/sales-orders", body.clone(), o)
        .await
        .invalid("customerId");
    let customer = api
        .create(
            &owner,
            "/v1/partners",
            json!({"personType": "individual", "name": "Maria"}),
        )
        .await;
    body["customerId"] = json!(customer);
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    assert_eq!(
        s(
            &api.get(&format!("/v1/sales-orders/{id}"), o)
                .await
                .expect(200),
            "customerName"
        ),
        "Maria"
    );
    let installments = api
        .get(
            &format!("/v1/financial-installments?partnerId={customer}"),
            o,
        )
        .await
        .expect(200);
    assert_eq!(all(&installments, "amount"), ["33.34", "33.33", "33.33"]);
    assert_eq!(all(&installments, "status"), ["open", "open", "open"]);
    // Once a part is paid, the sale is only cancelled after reversing it
    let path = format!(
        "/v1/financial-installments/{}/settle",
        s(&installments, "[0].id")
    );
    api.post(
        &path,
        json!({"accountId": cash_account(&api, &owner).await}),
        o,
    )
    .await
    .expect(200);
    api.post(
        &format!("/v1/sales-orders/{id}/cancel"),
        json!({"reason": "Devolução"}),
        o,
    )
    .await
    .problem(409, "title_has_settlements");
}

#[tokio::test]
async fn cancelling_a_completed_sale_undoes_it() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "50").await;
    open_cash(&api, &owner, "0").await;
    let mut body = sale(&api, &owner, json!([{"productId": a, "quantity": "2"}])).await;
    body["complete"] = json!(true);
    body["payments"] =
        json!([{"paymentMethodId": method(&api, &owner, "cash").await, "amount": "100"}]);
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let account = cash_account(&api, &owner).await;
    assert_eq!(balance(&api, &owner, &account).await, "100.00");
    let cancelled = api
        .post(
            &format!("/v1/sales-orders/{id}/cancel"),
            json!({"reason": "Devolução"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(s(&cancelled, "cancelReason"), "Devolução");
    assert_eq!(available(&api, &owner, &a).await, "10.0000");
    assert_eq!(balance(&api, &owner, &account).await, "0.00");
    let titles = api
        .get("/v1/financial-titles?sourceType=sales_order", o)
        .await
        .expect(200);
    assert_eq!(all(&titles, "status"), ["cancelled"]);
    let movements = api
        .get(&format!("/v1/stock/movements?sourceId={id}"), o)
        .await
        .expect(200);
    assert_eq!(all(&movements, "reason"), ["sale_return", "sale"]);
}

#[tokio::test]
async fn a_sale_is_completed_by_its_action() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "25").await;
    let id = api
        .create(
            &owner,
            "/v1/sales-orders",
            sale(&api, &owner, json!([{"productId": a, "quantity": "2"}])).await,
        )
        .await;
    api.post(&format!("/v1/sales-orders/{id}/confirm"), json!(null), o)
        .await
        .expect(200);
    let pix = method(&api, &owner, "pix").await;
    let path = format!("/v1/sales-orders/{id}/complete");
    api.post(
        &path,
        json!({"payments": [{"paymentMethodId": pix, "amount": "49"}]}),
        o,
    )
    .await
    .invalid("payments");
    api.post(&path, json!({}), o).await.invalid("payments");
    let completed = api
        .post(
            &path,
            json!({"payments": [{"paymentMethodId": pix, "amount": "50"}]}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&completed, "status"), "completed");
    assert_eq!(s(&completed, "paidAmount"), "50.00");
    assert_eq!(completed["payments"].as_array().map(Vec::len), Some(1));
    // The reservation became the exit
    let balances = api
        .get(&format!("/v1/stock/balances?productId={a}"), o)
        .await
        .expect(200);
    assert_eq!(s(&balances, "[0].quantity"), "8.0000");
    assert_eq!(s(&balances, "[0].available"), "8.0000");
    api.post(&path, json!(null), o)
        .await
        .problem(409, "invalid_status");
    api.delete(&format!("/v1/sales-orders/{id}"), o)
        .await
        .problem(409, "invalid_status");
}

#[tokio::test]
async fn the_cash_is_closed_with_the_difference() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let sl = Some(&seller);
    let a = stocked(&api, &owner, "A", "30").await;
    let session = open_cash(&api, &seller, "100").await;
    let store = api.store(&seller).await;
    let again = json!({"storeId": store, "financialAccountId": cash_account(&api, &seller).await});
    api.post("/v1/cash-sessions/open", again, sl)
        .await
        .problem(409, "cash_session_open");
    let current = api
        .get(&format!("/v1/cash-sessions/current?storeId={store}"), sl)
        .await
        .expect(200);
    assert_eq!(s(&current, "id"), session);
    let mut body = sale(&api, &seller, json!([{"productId": a, "quantity": "1"}])).await;
    body["complete"] = json!(true);
    body["payments"] = json!([{"paymentMethodId": method(&api, &seller, "cash").await, "amount": "30", "receivedAmount": "50"}]);
    api.create(&seller, "/v1/sales-orders", body).await;
    let supply = json!({"amount": "20", "description": "Troco"});
    let supply = api
        .post(&format!("/v1/cash-sessions/{session}/supply"), supply, sl)
        .await
        .expect(200);
    assert_eq!(s(&supply, "kind"), "cash_supply");
    assert_eq!(s(&supply, "description"), "Suprimento: Troco");
    let withdrawal = api
        .post(
            &format!("/v1/cash-sessions/{session}/withdrawal"),
            json!({"amount": "40"}),
            sl,
        )
        .await
        .expect(200);
    assert_eq!(s(&withdrawal, "kind"), "cash_withdrawal");
    assert_eq!(s(&withdrawal, "description"), "Sangria");
    // 100 + 30 + 20 − 40 = 110; counted 108
    let closed = api
        .post(
            &format!("/v1/cash-sessions/{session}/close"),
            json!({"closingAmountDeclared": "108"}),
            sl,
        )
        .await
        .expect(200);
    assert_eq!(s(&closed, "status"), "closed");
    assert_eq!(s(&closed, "closingAmountExpected"), "110.00");
    assert_eq!(s(&closed, "difference"), "-2.00");
    assert_eq!(s(&closed, "closingSummary[0].amount"), "30.00");
    let path =
        format!("/v1/financial-transactions?cashSessionId={session}&kind=cash_closing_adjustment");
    let adjustments = api.get(&path, Some(&owner)).await.expect(200);
    assert_eq!(all(&adjustments, "direction"), ["debit"]);
    api.get(&format!("/v1/cash-sessions/current?storeId={store}"), sl)
        .await
        .expect(404);
    api.post(
        &format!("/v1/cash-sessions/{session}/close"),
        json!({"closingAmountDeclared": "1"}),
        sl,
    )
    .await
    .problem(409, "invalid_status");
    // The owner sees every session; another operator only theirs
    assert_eq!(
        all(
            &api.get("/v1/cash-sessions", Some(&owner)).await.expect(200),
            "id"
        ),
        [session.as_str()]
    );
    let other = api.member(&owner, "seller").await;
    assert_eq!(
        api.get("/v1/cash-sessions", Some(&other)).await.expect(200),
        json!([])
    );
    api.get(&format!("/v1/cash-sessions/{session}"), Some(&other))
        .await
        .expect(404);
}

#[tokio::test]
async fn a_seller_sees_only_their_sales() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let a = stocked(&api, &owner, "A", "10").await;
    let mine = api
        .create(
            &seller,
            "/v1/sales-orders",
            sale(&api, &seller, json!([{"productId": a, "quantity": "1"}])).await,
        )
        .await;
    let others = api
        .create(
            &owner,
            "/v1/sales-orders",
            sale(&api, &owner, json!([{"productId": a, "quantity": "1"}])).await,
        )
        .await;
    assert_eq!(
        all(
            &api.get("/v1/sales-orders", Some(&seller)).await.expect(200),
            "id"
        ),
        [mine.as_str()]
    );
    api.get(&format!("/v1/sales-orders/{others}"), Some(&seller))
        .await
        .expect(404);
    api.post(
        &format!("/v1/sales-orders/{others}/quote"),
        json!(null),
        Some(&seller),
    )
    .await
    .expect(404);
    assert!(
        api.get(&format!("/v1/sales-orders/{mine}"), Some(&seller))
            .await
            .expect(200)["totalCost"]
            .is_null()
    );
    assert_eq!(
        api.get("/v1/sales-orders", Some(&owner))
            .await
            .expect(200)
            .as_array()
            .map(Vec::len),
        Some(2)
    );
}

#[tokio::test]
async fn a_sale_is_duplicated_and_printed() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "90.25").await;
    let body = sale(
        &api,
        &owner,
        json!([{"productId": a, "quantity": "2", "unitPrice": "90"}]),
    )
    .await;
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let duplicate = api
        .post(&format!("/v1/sales-orders/{id}/duplicate"), json!(null), o)
        .await;
    assert!(
        duplicate
            .header("location")
            .unwrap()
            .contains("/v1/sales-orders/")
    );
    let copy = duplicate.expect(201);
    assert_eq!(s(&copy, "status"), "draft");
    assert_eq!(s(&copy, "code"), "PV-000002");
    let copy_id = s(&copy, "id");
    assert_eq!(
        s(
            &api.get(&format!("/v1/sales-orders/{copy_id}"), o)
                .await
                .expect(200),
            "items[0].unitPrice"
        ),
        "90.25"
    );
    let print = api
        .get(&format!("/v1/sales-orders/{copy_id}/print"), o)
        .await
        .expect(200);
    assert_eq!(s(&print, "company.document"), owner.company_id);
    assert_eq!(s(&print, "customer.name"), "Consumidor final");
    assert_eq!(
        s(&print, "totalInWords"),
        "cento e oitenta reais e cinquenta centavos"
    );
    assert_eq!(s(&print, "order.code"), "PV-000002");
}

#[tokio::test]
async fn a_card_fee_is_an_expense() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "200").await;
    let card = method(&api, &owner, "credit_card").await;
    let mut card_method = api
        .get(&format!("/v1/payment-methods/{card}"), o)
        .await
        .expect(200);
    card_method["feePercent"] = json!("3.5");
    api.put(
        &format!("/v1/payment-methods/{card}"),
        card_method.clone(),
        o,
    )
    .await
    .expect(204);
    let mut body = sale(&api, &owner, json!([{"productId": a, "quantity": "1"}])).await;
    body["complete"] = json!(true);
    body["payments"] = json!([{"paymentMethodId": card, "amount": "200", "installments": 3}]);
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let account = s(&card_method, "financialAccountId");
    let transactions = api
        .get(
            &format!("/v1/financial-transactions?accountId={account}"),
            o,
        )
        .await
        .expect(200);
    assert_eq!(all(&transactions, "kind"), ["fee", "settlement"]);
    assert_eq!(s(&transactions, "[0].amount"), "7.00");
    assert_eq!(balance(&api, &owner, &account).await, "193.00");
    let titles = api
        .get(
            &format!("/v1/financial-titles?sourceType=sales_order&sourceId={id}"),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&titles, "[0].installments[0].feeAmount"), "7.00");
    // Cancelling reverses the settlement and the fee
    api.post(
        &format!("/v1/sales-orders/{id}/cancel"),
        json!({"reason": "Erro"}),
        o,
    )
    .await
    .expect(200);
    assert_eq!(balance(&api, &owner, &account).await, "0.00");
}

#[tokio::test]
async fn a_quote_past_its_validity_expires() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = stocked(&api, &owner, "A", "10").await;
    let mut body = sale(&api, &owner, json!([{"productId": a, "quantity": "1"}])).await;
    body["status"] = json!("quote");
    body["issueDate"] = json!("2026-01-01");
    let id = api.create(&owner, "/v1/sales-orders", body).await;
    let quote = api
        .get(&format!("/v1/sales-orders/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&quote, "status"), "quote");
    assert_eq!(s(&quote, "validUntil"), "2026-01-16");
    api.post(&format!("/v1/sales-orders/{id}/confirm"), json!(null), o)
        .await
        .problem(409, "quote_expired");
    // The job of the Rust API; the Go one has its own test
    if external() {
        return;
    }
    assert!(
        decisao::sales::expire_quotes(&api.state.db)
            .await
            .expect("the job")
            >= 1
    );
    assert_eq!(
        s(
            &api.get(&format!("/v1/sales-orders/{id}"), o)
                .await
                .expect(200),
            "status"
        ),
        "expired"
    );
    let cancelled = api
        .post(
            &format!("/v1/sales-orders/{id}/cancel"),
            json!({"reason": "Venceu"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
}

#[tokio::test]
async fn parallel_sales_get_gapless_numbers() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let products = [
        stocked(&api, &owner, "A", "10").await,
        stocked(&api, &owner, "B", "10").await,
    ];
    let pix = method(&api, &owner, "pix").await;
    let store = api.store(&owner).await;
    // 20 at once, above the write slots of the company (TENANT_WRITE_MAX_CONCURRENT): the
    // others wait for a slot, and every one is sold
    let mut tasks = tokio::task::JoinSet::new();
    for n in 0..20 {
        let body = json!({"storeId": store, "complete": true,
            "items": [{"productId": products[n % 2], "quantity": "1"}],
            "payments": [{"paymentMethodId": pix, "amount": "10.00"}]});
        let (http, url, token) = (
            api.http.clone(),
            format!("{}/v1/sales-orders", api.base),
            owner.access.clone(),
        );
        tasks.spawn(async move {
            http.post(url)
                .bearer_auth(token)
                .json(&body)
                .send()
                .await
                .expect("an answer")
                .status()
                .as_u16()
        });
    }
    let statuses = tasks.join_all().await;
    assert!(statuses.iter().all(|s| *s == 201), "{statuses:?}");
    let sales = api
        .get("/v1/sales-orders?size=50&sort=number", o)
        .await
        .expect(200);
    let numbers: Vec<String> = all(&sales, "number");
    let expected: Vec<String> = (1..=20).map(|n| n.to_string()).collect();
    assert_eq!(numbers, expected);
    for product in &products {
        assert_eq!(available(&api, &owner, product).await, "0.0000");
    }
}
