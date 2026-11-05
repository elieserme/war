// Purchase orders and receipts (04 §7, §11.1, §11.5)

use serde_json::{Value, json};

use crate::support::*;

async fn supplier(api: &Api, session: &Session) -> String {
    let body = json!({"personType": "company", "document": numeric_cnpj(), "name": "Fornecedor", "isSupplier": true});
    api.create(session, "/v1/partners", body).await
}

async fn product(api: &Api, session: &Session, sku: &str) -> String {
    let body = json!({"sku": sku, "name": format!("Produto {sku}"), "unitId": api.unit_id(session, "UN").await,
        "salePrice": "20", "costPrice": "5"});
    api.create(session, "/v1/products", body).await
}

fn order(supplier: &str, store: &str, items: Value) -> Value {
    json!({"supplierId": supplier, "storeId": store, "items": items, "freightAmount": "10"})
}

async fn warehouse(api: &Api, session: &Session) -> String {
    s(
        &api.get("/v1/warehouses", Some(session)).await.expect(200),
        "[0].id",
    )
}

const KEY: &str = "35261011444777000161550010000000011000000019";

#[tokio::test]
async fn the_order_totals_are_computed_by_the_server() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let (a, b) = (
        product(&api, &owner, "A").await,
        product(&api, &owner, "B").await,
    );
    let store = api.store(&owner).await;
    let mut body = order(
        &supplier(&api, &owner).await,
        &store,
        json!([
            {"productId": a, "quantity": "3", "unitCost": "3.3333", "discountAmount": "1"},
            {"productId": b, "quantity": "2", "unitCost": "5"},
        ]),
    );
    body["total"] = json!("1");
    body["status"] = json!("received");
    let id = api.create(&owner, "/v1/purchase-orders", body).await;
    // 3 × 3.3333 = 10.00 (round2); 10 + 10 − 1 + 10 freight = 29
    let order_ = api
        .get(&format!("/v1/purchase-orders/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&order_, "code"), "PC-000001");
    assert_eq!(s(&order_, "status"), "draft");
    assert_eq!(s(&order_, "warehouseId"), warehouse(&api, &owner).await);
    assert_eq!(s(&order_, "subtotal"), "20.00");
    assert_eq!(s(&order_, "discountAmount"), "1.00");
    assert_eq!(s(&order_, "total"), "29.00");
    assert_eq!(all(&order_["items"], "line"), ["1", "2"]);
    assert_eq!(s(&order_, "items[0].total"), "9.00");
    assert_eq!(s(&order_, "items[0].description"), "Produto A");
    // A discount over the value of the item is refused
    let body = order(
        &supplier(&api, &owner).await,
        &store,
        json!([{"productId": a, "quantity": "1", "unitCost": "2", "discountAmount": "3"}]),
    );
    api.post("/v1/purchase-orders", body, o)
        .await
        .invalid("items[0].discountAmount");
    api.post(
        "/v1/purchase-orders",
        order(&supplier(&api, &owner).await, &store, json!([])),
        o,
    )
    .await
    .invalid("items");
}

#[tokio::test]
async fn a_receipt_of_an_order_moves_the_stock_and_the_costs() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let supplier = supplier(&api, &owner).await;
    let (a, b) = (
        product(&api, &owner, "A").await,
        product(&api, &owner, "B").await,
    );
    let store = api.store(&owner).await;
    let items = json!([{"productId": a, "quantity": "10", "unitCost": "3"}, {"productId": b, "quantity": "5", "unitCost": "2"}]);
    let id = api
        .create(
            &owner,
            "/v1/purchase-orders",
            order(&supplier, &store, items),
        )
        .await;
    // Only a sent order is received
    api.post(&format!("/v1/purchase-orders/{id}/receive"), json!(null), o)
        .await
        .expect(409);
    assert_eq!(
        s(
            &api.post(&format!("/v1/purchase-orders/{id}/send"), json!(null), o)
                .await
                .expect(200),
            "status"
        ),
        "sent"
    );
    let changed = order(
        &supplier,
        &store,
        json!([{"productId": a, "quantity": "1", "unitCost": "1"}]),
    );
    api.put(&format!("/v1/purchase-orders/{id}"), changed, o)
        .await
        .expect(409);
    let receive = api
        .post(&format!("/v1/purchase-orders/{id}/receive"), json!(null), o)
        .await;
    assert!(
        receive
            .header("location")
            .unwrap()
            .contains("/v1/purchase-receipts/")
    );
    let receipt = receive.expect(201);
    assert_eq!(s(&receipt, "code"), "REC-000001");
    assert_eq!(s(&receipt, "status"), "draft");
    assert_eq!(receipt["items"].as_array().map(Vec::len), Some(2));
    let receipt_id = s(&receipt, "id");
    // Receives 4 of A only; freight 10 split by value: A 12.00 → 10.00 freight in full
    let body = json!({
        "purchaseOrderId": id,
        "supplierId": supplier,
        "warehouseId": s(&receipt, "warehouseId"),
        "freightAmount": "10",
        "invoiceKey": KEY,
        "items": [{"purchaseOrderItemId": s(&receipt, "items[0].purchaseOrderItemId"), "productId": a, "quantity": "4",
            "unitCost": "3", "updateSalePrice": true, "newSalePrice": "25"}],
    });
    api.put(&format!("/v1/purchase-receipts/{receipt_id}"), body, o)
        .await
        .expect(204);
    let saved = api
        .get(&format!("/v1/purchase-receipts/{receipt_id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&saved, "total"), "22.00");
    assert_eq!(s(&saved, "items[0].apportionedCosts"), "10.00");
    let confirmed = api
        .post(
            &format!("/v1/purchase-receipts/{receipt_id}/confirm"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&confirmed, "status"), "confirmed");
    assert!(confirmed["receivedAt"].is_string());
    // (12 + 10) / 4 = 5.5
    let balance = api
        .get(&format!("/v1/stock/balances?productId={a}"), o)
        .await
        .expect(200);
    assert_eq!(s(&balance, "[0].quantity"), "4.0000");
    assert_eq!(s(&balance, "[0].averageCost"), "5.5000");
    let product_ = api.get(&format!("/v1/products/{a}"), o).await.expect(200);
    assert_eq!(s(&product_, "costPrice"), "5.5000");
    assert_eq!(s(&product_, "salePrice"), "25.00");
    let order_ = api
        .get(&format!("/v1/purchase-orders/{id}"), o)
        .await
        .expect(200);
    assert_eq!(s(&order_, "status"), "partially_received");
    assert_eq!(s(&order_, "items[0].receivedQuantity"), "4.0000");
    // A second receipt gets what is left, without the freight; receiving more is refused
    let second = api
        .post(&format!("/v1/purchase-orders/{id}/receive"), json!(null), o)
        .await
        .expect(201);
    assert_eq!(s(&second, "freightAmount"), "0.00");
    assert_eq!(all(&second["items"], "quantity"), ["6.0000", "5.0000"]);
    let second_id = s(&second, "id");
    let mut more = second.clone();
    more["items"][0]["quantity"] = json!("7");
    api.put(&format!("/v1/purchase-receipts/{second_id}"), more, o)
        .await
        .expect(204);
    api.post(
        &format!("/v1/purchase-receipts/{second_id}/confirm"),
        json!(null),
        o,
    )
    .await
    .invalid("items[0].quantity");
    api.put(
        &format!("/v1/purchase-receipts/{second_id}"),
        second.clone(),
        o,
    )
    .await
    .expect(204);
    api.post(
        &format!("/v1/purchase-receipts/{second_id}/confirm"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    assert_eq!(
        s(
            &api.get(&format!("/v1/purchase-orders/{id}"), o)
                .await
                .expect(200),
            "status"
        ),
        "received"
    );
    // Cancelling takes the goods back out and reopens the order
    let cancelled = api
        .post(
            &format!("/v1/purchase-receipts/{second_id}/cancel"),
            json!(null),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(
        s(
            &api.get(&format!("/v1/purchase-orders/{id}"), o)
                .await
                .expect(200),
            "status"
        ),
        "partially_received"
    );
    assert_eq!(
        s(
            &api.get(&format!("/v1/stock/balances?productId={b}"), o)
                .await
                .expect(200),
            "[0].quantity"
        ),
        "0.0000"
    );
    // With a confirmed receipt the order is no longer cancelled
    api.post(
        &format!("/v1/purchase-orders/{id}/cancel"),
        json!({"reason": "Desistência"}),
        o,
    )
    .await
    .expect(409);
}

#[tokio::test]
async fn an_invoice_is_received_once() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let body = json!({
        "supplierId": supplier(&api, &owner).await,
        "warehouseId": warehouse(&api, &owner).await,
        "invoiceKey": KEY,
        "items": [{"productId": product(&api, &owner, "A").await, "quantity": "1", "unitCost": "2"}],
    });
    let id = api
        .create(&owner, "/v1/purchase-receipts", body.clone())
        .await;
    api.post("/v1/purchase-receipts", body.clone(), o)
        .await
        .expect(409);
    let mut short = body.clone();
    short["invoiceKey"] = json!("123");
    api.post("/v1/purchase-receipts", short, o)
        .await
        .invalid("invoiceKey");
    // Once cancelled, the invoice may be received again
    api.post(
        &format!("/v1/purchase-receipts/{id}/cancel"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    api.create(&owner, "/v1/purchase-receipts", body).await;
}

#[tokio::test]
async fn a_confirmed_receipt_makes_the_payable() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let supplier = supplier(&api, &owner).await;
    let term = s(
        &api.get("/v1/payment-terms?name=30/60", o).await.expect(200),
        "[0].id",
    );
    let body = json!({
        "supplierId": supplier,
        "warehouseId": warehouse(&api, &owner).await,
        "invoiceNumber": "123",
        "invoiceDate": "2026-10-01",
        "paymentTermId": term,
        "freightAmount": "0.01",
        "items": [{"productId": product(&api, &owner, "A").await, "quantity": "10", "unitCost": "10"}],
    });
    let id = api.create(&owner, "/v1/purchase-receipts", body).await;
    api.post(
        &format!("/v1/purchase-receipts/{id}/confirm"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    let titles = api
        .get("/v1/financial-titles?sourceType=purchase_receipt", o)
        .await
        .expect(200);
    let title = &titles[0];
    assert_eq!(s(title, "kind"), "payable");
    assert_eq!(s(title, "partnerId"), supplier);
    assert_eq!(s(title, "totalAmount"), "100.01");
    assert_eq!(s(title, "documentNumber"), "123");
    assert_eq!(s(title, "description"), "Compra REC-000001 (NF 123)");
    assert_eq!(all(&title["installments"], "amount"), ["50.01", "50.00"]);
    assert_eq!(
        all(&title["installments"], "dueDate"),
        ["2026-10-31", "2026-11-30"]
    );
    // A title of a document is changed through it
    let title_id = s(title, "id");
    api.delete(&format!("/v1/financial-titles/{title_id}"), o)
        .await
        .problem(409, "source_document");
    // Paid in part, the receipt is only cancelled after reversing the settlement
    let installments = api
        .get("/v1/financial-installments?sourceType=purchase_receipt", o)
        .await
        .expect(200);
    let installment = s(&installments, "[0].id");
    let bank = api
        .create(
            &owner,
            "/v1/financial-accounts",
            json!({"name": "Banco", "kind": "checking"}),
        )
        .await;
    let path = format!("/v1/financial-installments/{installment}/settle");
    let settled = api
        .post(&path, json!({"accountId": bank, "amount": "10"}), o)
        .await
        .expect(200);
    assert_eq!(s(&settled, "status"), "partial");
    api.post(
        &format!("/v1/purchase-receipts/{id}/cancel"),
        json!(null),
        o,
    )
    .await
    .problem(409, "title_has_settlements");
    let transaction = s(
        &api.get(&format!("/v1/financial-transactions?accountId={bank}"), o)
            .await
            .expect(200),
        "[0].id",
    );
    api.post(
        &format!("/v1/financial-transactions/{transaction}/reverse"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    api.post(
        &format!("/v1/purchase-receipts/{id}/cancel"),
        json!(null),
        o,
    )
    .await
    .expect(200);
    let titles = api
        .get("/v1/financial-titles?sourceType=purchase_receipt", o)
        .await
        .expect(200);
    assert_eq!(s(&titles, "[0].status"), "cancelled");
}

#[tokio::test]
async fn an_order_is_cancelled_with_a_reason() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let items =
        json!([{"productId": product(&api, &owner, "A").await, "quantity": "1", "unitCost": "1"}]);
    let id = api
        .create(
            &owner,
            "/v1/purchase-orders",
            order(
                &supplier(&api, &owner).await,
                &api.store(&owner).await,
                items,
            ),
        )
        .await;
    api.post(&format!("/v1/purchase-orders/{id}/cancel"), json!({}), o)
        .await
        .invalid("reason");
    let cancelled = api
        .post(
            &format!("/v1/purchase-orders/{id}/cancel"),
            json!({"reason": "Fornecedor sem estoque"}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(s(&cancelled, "status"), "cancelled");
    assert_eq!(s(&cancelled, "cancelReason"), "Fornecedor sem estoque");
    api.post(&format!("/v1/purchase-orders/{id}/send"), json!(null), o)
        .await
        .expect(409);
    api.delete(&format!("/v1/purchase-orders/{id}"), o)
        .await
        .expect(409);
}

#[tokio::test]
async fn the_supplier_must_be_one() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let customer = api
        .create(
            &owner,
            "/v1/partners",
            json!({"personType": "individual", "name": "Maria", "isCustomer": true}),
        )
        .await;
    let items =
        json!([{"productId": product(&api, &owner, "A").await, "quantity": "1", "unitCost": "1"}]);
    api.post(
        "/v1/purchase-orders",
        order(&customer, &api.store(&owner).await, items),
        Some(&owner),
    )
    .await
    .invalid("supplierId");
}

#[tokio::test]
async fn purchases_need_their_permissions() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let keeper = api.member(&owner, "stock_keeper").await;
    let seller = api.member(&owner, "seller").await;
    let items =
        json!([{"productId": product(&api, &owner, "A").await, "quantity": "1", "unitCost": "1"}]);
    let id = api
        .create(
            &keeper,
            "/v1/purchase-orders",
            order(
                &supplier(&api, &owner).await,
                &api.store(&owner).await,
                items,
            ),
        )
        .await;
    // The stock keeper orders but does not approve
    api.post(
        &format!("/v1/purchase-orders/{id}/send"),
        json!(null),
        Some(&keeper),
    )
    .await
    .expect(403);
    api.get("/v1/purchase-orders", Some(&seller))
        .await
        .expect(403);
}
