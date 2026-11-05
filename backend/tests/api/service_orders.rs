// Service orders: the states, their stock and money (04 §9, §11.4)

use base64::Engine;
use reqwest::Method;
use serde_json::{Value, json};

use crate::support::*;

/// A part with 5 in stock at cost 20, sold for 50
async fn part(api: &Api, owner: &Session) -> String {
    let body = json!({"sku": "TELA", "name": "Tela", "unitId": api.unit_id(owner, "UN").await, "salePrice": "50"});
    let id = api.create(owner, "/v1/products", body).await;
    let warehouses = api
        .get("/v1/warehouses?isDefault=true", Some(owner))
        .await
        .expect(200);
    let adjustment = json!({"warehouseId": s(&warehouses, "[0].id"), "reason": "initial",
        "items": [{"productId": id, "quantity": "5", "unitCost": "20"}]});
    api.post("/v1/stock/adjustments", adjustment, Some(owner))
        .await
        .expect(201);
    id
}

async fn labor(api: &Api, owner: &Session) -> String {
    let body = json!({"sku": "MAO", "name": "Mão de obra", "kind": "service",
        "unitId": api.unit_id(owner, "HR").await, "salePrice": "80"});
    api.create(owner, "/v1/products", body).await
}

async fn customer(api: &Api, owner: &Session) -> String {
    let body = json!({"personType": "individual", "name": "Carlos", "phone": "11999990000"});
    api.create(owner, "/v1/partners", body).await
}

async fn order(api: &Api, session: &Session, customer: &str, items: Value) -> Value {
    json!({
        "customerId": customer,
        "storeId": api.store(session).await,
        "reportedIssue": "Não liga",
        "equipments": [{"equipmentType": "Celular", "model": "X10", "serialNumber": "SN-123", "passwordHint": "1234"}],
        "items": items,
    })
}

async fn status(api: &Api, session: &Session, id: &str, to: &str, expected: u16) {
    let path = format!("/v1/service-orders/{id}/status");
    api.post(&path, json!({"status": to}), Some(session))
        .await
        .expect(expected);
}

async fn act(api: &Api, session: &Session, id: &str, action: &str, body: Value) -> Reply {
    api.post(
        &format!("/v1/service-orders/{id}/{action}"),
        body,
        Some(session),
    )
    .await
}

async fn balance(api: &Api, owner: &Session, product: &str) -> Value {
    api.get(
        &format!("/v1/stock/balances?productId={product}"),
        Some(owner),
    )
    .await
    .expect(200)
}

async fn available(api: &Api, owner: &Session, product: &str) -> String {
    s(&balance(api, owner, product).await, "[0].available")
}

async fn method(api: &Api, session: &Session, kind: &str) -> String {
    let methods = api
        .get(&format!("/v1/payment-methods?kind={kind}"), Some(session))
        .await
        .expect(200);
    s(&methods, "[0].id")
}

async fn summary(api: &Api, owner: &Session, partner: &str) -> Value {
    api.get(&format!("/v1/partners/{partner}/summary"), Some(owner))
        .await
        .expect(200)
}

#[tokio::test]
async fn an_order_goes_from_open_to_delivered() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let part = part(&api, &owner).await;
    let customer = customer(&api, &owner).await;
    let items = json!([{"productId": part, "quantity": "1"}, {"productId": labor(&api, &owner).await, "quantity": "1.5"}]);
    let body = order(&api, &owner, &customer, items).await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    let order = api
        .get(&format!("/v1/service-orders/{id}"), Some(&owner))
        .await
        .expect(200);
    assert_eq!(s(&order, "code"), "OS-000001");
    assert_eq!(s(&order, "status"), "open");
    assert_eq!(s(&order, "contactName"), "Carlos");
    assert_eq!(all(&order["items"], "kind"), ["product", "service"]);
    assert_eq!(s(&order, "subtotalProducts"), "50.00");
    assert_eq!(s(&order, "subtotalServices"), "120.00");
    assert_eq!(s(&order, "total"), "170.00");
    assert_eq!(all(&order["history"], "toStatus"), ["open"]);
    status(&api, &owner, &id, "diagnosing", 200).await;
    status(&api, &owner, &id, "awaiting_approval", 200).await;
    // approved only by the customer's answer
    status(&api, &owner, &id, "in_progress", 409).await;
    let answer = json!({"approved": true, "approvedByName": "Carlos", "channel": "whatsapp"});
    let approved = act(&api, &owner, &id, "approval", answer).await.expect(200);
    assert_eq!(s(&approved, "status"), "approved");
    assert_eq!(s(&approved, "approvalStatus"), "approved");
    // At work, the part is reserved; completed, it leaves the stock
    status(&api, &owner, &id, "in_progress", 200).await;
    assert_eq!(available(&api, &owner, &part).await, "4.0000");
    act(&api, &owner, &id, "complete", json!({}))
        .await
        .invalid("solution");
    let done = json!({"solution": "Troca da tela", "warrantyDays": 30});
    let completed = act(&api, &owner, &id, "complete", done).await.expect(200);
    assert_eq!(s(&completed, "status"), "completed");
    assert_ne!(s(&completed, "warrantyUntil"), "null");
    assert_eq!(s(&completed, "items[0].stockApplied"), "true");
    assert_eq!(s(&completed, "items[0].unitCost"), "20.0000");
    let stock = balance(&api, &owner, &part).await;
    assert_eq!(s(&stock, "[0].quantity"), "4.0000");
    assert_eq!(s(&stock, "[0].reserved"), "0.0000");
    // Delivered with the payments covering the total; services weigh more
    let pix = method(&api, &owner, "pix").await;
    let short = json!({"payments": [{"paymentMethodId": pix, "amount": "100"}]});
    act(&api, &owner, &id, "deliver", short).await.expect(422);
    let paid = json!({"payments": [{"paymentMethodId": pix, "amount": "170"}]});
    let delivered = act(&api, &owner, &id, "deliver", paid).await.expect(200);
    assert_eq!(s(&delivered, "status"), "delivered");
    assert_eq!(s(&delivered, "paidAmount"), "170.00");
    assert_eq!(
        all(&delivered["history"], "toStatus"),
        [
            "open",
            "diagnosing",
            "awaiting_approval",
            "approved",
            "in_progress",
            "completed",
            "delivered"
        ]
    );
    let categories = api
        .get("/v1/financial-categories?code=1.02", Some(&owner))
        .await
        .expect(200);
    let titles = api
        .get(
            "/v1/financial-titles?sourceType=service_order",
            Some(&owner),
        )
        .await
        .expect(200);
    assert_eq!(s(&titles, "[0].categoryId"), s(&categories, "[0].id"));
    assert_eq!(s(&titles, "[0].status"), "paid");
    status(&api, &owner, &id, "in_progress", 409).await;
    let summary = summary(&api, &owner, &customer).await;
    assert_eq!(s(&summary, "openServiceOrders"), "0");
    assert_eq!(s(&summary, "openReceivable"), "0.00");
}

#[tokio::test]
async fn a_rejected_quote_is_completed_with_the_diagnosis() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let customer = customer(&api, &owner).await;
    let body = order(&api, &owner, &customer, json!([])).await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    status(&api, &owner, &id, "diagnosing", 200).await;
    status(&api, &owner, &id, "awaiting_approval", 200).await;
    let rejected = act(&api, &owner, &id, "approval", json!({"approved": false}))
        .await
        .expect(200);
    assert_eq!(s(&rejected, "status"), "awaiting_approval");
    assert_eq!(s(&rejected, "approvalStatus"), "rejected");
    let completed = act(
        &api,
        &owner,
        &id,
        "complete",
        json!({"diagnosis": "Placa queimada"}),
    )
    .await
    .expect(200);
    assert_eq!(s(&completed, "status"), "completed");
    // Nothing to charge: delivered without payments
    let delivered = act(&api, &owner, &id, "deliver", json!({}))
        .await
        .expect(200);
    assert_eq!(s(&delivered, "status"), "delivered");
}

#[tokio::test]
async fn reopening_and_cancelling_give_the_parts_back() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let part = part(&api, &owner).await;
    let customer = customer(&api, &owner).await;
    let body = order(
        &api,
        &owner,
        &customer,
        json!([{"productId": part, "quantity": "2"}]),
    )
    .await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    status(&api, &owner, &id, "in_progress", 200).await;
    act(&api, &owner, &id, "complete", json!({"solution": "Feito"}))
        .await
        .expect(200);
    assert_eq!(available(&api, &owner, &part).await, "3.0000");
    // Reopened: the parts come back and are reserved again
    status(&api, &owner, &id, "in_progress", 200).await;
    let stock = balance(&api, &owner, &part).await;
    assert_eq!(s(&stock, "[0].quantity"), "5.0000");
    assert_eq!(s(&stock, "[0].reserved"), "2.0000");
    // Items change while at work; the reservation follows
    let items = json!({"items": [{"productId": part, "quantity": "1"}]});
    let changed = api
        .put(
            &format!("/v1/service-orders/{id}/items"),
            items,
            Some(&owner),
        )
        .await
        .expect(200);
    assert_eq!(s(&changed, "total"), "50.00");
    assert_eq!(available(&api, &owner, &part).await, "4.0000");
    let cancelled = act(
        &api,
        &owner,
        &id,
        "cancel",
        json!({"reason": "Cliente desistiu"}),
    )
    .await
    .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(s(&cancelled, "stockReserved"), "false");
    assert_eq!(available(&api, &owner, &part).await, "5.0000");
    let movements = api
        .get(&format!("/v1/stock/movements?sourceId={id}"), Some(&owner))
        .await
        .expect(200);
    assert_eq!(
        all(&movements, "reason"),
        ["service_order_return", "service_order"]
    );
}

#[tokio::test]
async fn a_payment_term_makes_an_open_receivable() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let customer = customer(&api, &owner).await;
    let items = json!([{"productId": labor(&api, &owner).await, "quantity": "1"}]);
    let body = order(&api, &owner, &customer, items).await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    status(&api, &owner, &id, "in_progress", 200).await;
    act(&api, &owner, &id, "complete", json!({"solution": "Feito"}))
        .await
        .expect(200);
    act(&api, &owner, &id, "deliver", json!({}))
        .await
        .invalid("payments");
    let terms = api
        .get("/v1/payment-terms?name=30/60", Some(&owner))
        .await
        .expect(200);
    act(
        &api,
        &owner,
        &id,
        "deliver",
        json!({"paymentTermId": s(&terms, "[0].id")}),
    )
    .await
    .expect(200);
    let installments = api
        .get(
            &format!("/v1/financial-installments?partnerId={customer}"),
            Some(&owner),
        )
        .await
        .expect(200);
    assert_eq!(all(&installments, "amount"), ["40.00", "40.00"]);
    assert_eq!(all(&installments, "status"), ["open", "open"]);
    assert_eq!(
        s(&summary(&api, &owner, &customer).await, "openReceivable"),
        "80.00"
    );
}

#[tokio::test]
async fn each_one_sees_their_orders() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let technician = api.member(&owner, "technician").await;
    let other = api.member(&owner, "technician").await;
    let seller = api.member(&owner, "seller").await;
    let customer = customer(&api, &owner).await;
    let body = order(&api, &seller, &customer, json!([])).await;
    let id = api.create(&seller, "/v1/service-orders", body).await;
    let assign = json!({"technicianId": technician.user_id});
    act(&api, &owner, &id, "assign", assign.clone())
        .await
        .expect(200);
    act(&api, &seller, &id, "assign", assign).await.expect(403);
    // The technician sees the password; the seller who opened it does not; another technician not at all
    let path = format!("/v1/service-orders/{id}");
    let seen = api.get(&path, Some(&technician)).await.expect(200);
    assert_eq!(s(&seen, "equipments[0].passwordHint"), "1234");
    let seen = api.get(&path, Some(&seller)).await.expect(200);
    assert!(seen["equipments"][0]["passwordHint"].is_null());
    api.get(&path, Some(&other)).await.expect(404);
    let list = api
        .get("/v1/service-orders", Some(&other))
        .await
        .expect(200);
    assert_eq!(list.as_array().map(Vec::len), Some(0));
    let board = api
        .get("/v1/service-orders/board", Some(&technician))
        .await
        .expect(200);
    assert_eq!(s(find(&board, "status", "open"), "count"), "1");
    let board = api
        .get("/v1/service-orders/board", Some(&other))
        .await
        .expect(200);
    assert_eq!(s(find(&board, "status", "open"), "count"), "0");
}

#[tokio::test]
async fn orders_are_searched_by_the_equipment() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let customer = customer(&api, &owner).await;
    let body = order(&api, &owner, &customer, json!([])).await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    for (q, expected) in [
        ("sn-12", vec![id.clone()]),
        ("carl", vec![id.clone()]),
        ("nada", vec![]),
    ] {
        let found = api
            .get(&format!("/v1/service-orders?q={q}"), Some(&owner))
            .await
            .expect(200);
        assert_eq!(all(&found, "id"), expected, "q={q}");
    }
    let equipments = json!({"equipments": [{"equipmentType": "Notebook", "serialNumber": "ABC"}]});
    let changed = api
        .put(
            &format!("/v1/service-orders/{id}/equipments"),
            equipments,
            Some(&owner),
        )
        .await
        .expect(200);
    assert_eq!(all(&changed["equipments"], "equipmentType"), ["Notebook"]);
    let print = api
        .get(&format!("/v1/service-orders/{id}/print"), Some(&owner))
        .await
        .expect(200);
    assert_eq!(s(&print, "customer.name"), "Carlos");
    assert_eq!(s(&print, "order.code"), "OS-000001");
}

#[tokio::test]
async fn the_customer_signs_on_delivery() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let customer = customer(&api, &owner).await;
    let body = order(&api, &owner, &customer, json!([])).await;
    let id = api.create(&owner, "/v1/service-orders", body).await;
    let form = file_form(png(), "tecnico.png", "image/png").text("kind", "technician");
    let signed = api
        .send(
            Method::PUT,
            &format!("/v1/service-orders/{id}/signature"),
            Body::Form(form),
            Some(&owner.access),
            &[],
        )
        .await
        .expect(200);
    assert_ne!(s(&signed, "technicianSignatureUrl"), "null");
    status(&api, &owner, &id, "in_progress", 200).await;
    act(&api, &owner, &id, "complete", json!({"solution": "Feito"}))
        .await
        .expect(200);
    let signature = format!(
        "data:image/png;base64,{}",
        base64::engine::general_purpose::STANDARD.encode(png())
    );
    let delivered = act(
        &api,
        &owner,
        &id,
        "deliver",
        json!({"signature": signature}),
    )
    .await
    .expect(200);
    assert_eq!(s(&delivered, "status"), "delivered");
    assert_ne!(s(&delivered, "customerSignatureUrl"), "null");
    let revisions = api
        .get(&format!("/v1/service-orders/{id}/revisions"), Some(&owner))
        .await
        .expect(200);
    assert!(all(&revisions, "type").contains(&"update".to_string()));
}
