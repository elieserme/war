//! The purchases (04 §7, §11.1, §11.5): orders with their totals, sent and received in parts;
//! receipts confirmed (the stock in at the cost with freight, the product costs, the order,
//! the payable) and cancelled (the stock out, the payable cancelled)

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

fn id(v: &Value) -> String {
    v["id"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn orders_receipts_stock_and_payables() {
    let api = TestApi::start().await;
    let maria = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(maria.as_str());
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let warehouse = id(&warehouses[0]);
    let store = warehouses[0]["storeId"].clone();
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    let p1 = id(&api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit }), t).await.expect(201));
    let p2 = id(&api.post("/v1/products", json!({ "sku": "p2", "name": "Arruela", "unitId": unit }), t).await.expect(201));
    let supplier = id(&api.post("/v1/partners", json!({ "personType": "company", "name": "Fornecedor", "isSupplier": true,
        "isCustomer": false }), t).await.expect(201));
    let customer = id(&api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana" }), t).await.expect(201));
    let terms = api.get("/v1/payment-terms?size=10", t).await.expect(200);
    let two = terms.as_array().unwrap().iter().find(|t| t["name"] == "30/60").unwrap()["id"].clone();

    // The order and its totals
    let empty = api.post("/v1/purchase-orders", json!({ "supplierId": supplier, "storeId": store }), t).await.expect(422);
    assert_eq!(empty["errors"]["items"], json!(["não deve estar vazio"]));
    let not_supplier = api.post("/v1/purchase-orders", json!({ "supplierId": customer, "storeId": store,
        "items": [{ "productId": p1, "quantity": 1, "unitCost": 1 }] }), t).await.expect(422);
    assert_eq!(not_supplier["errors"]["supplierId"], json!(["O parceiro não é um fornecedor ativo."]));
    let discount = api.post("/v1/purchase-orders", json!({ "supplierId": supplier, "storeId": store,
        "items": [{ "productId": p1, "quantity": 1, "unitCost": 1, "discountAmount": 2 }] }), t).await.expect(422);
    assert_eq!(discount["errors"]["items[0].discountAmount"], json!(["O desconto não pode ser maior que o valor do item."]));
    let order = api.post("/v1/purchase-orders", json!({ "supplierId": supplier, "storeId": store, "freightAmount": 6, "otherCosts": "1.5",
        "items": [{ "productId": p1, "quantity": 10, "unitCost": "2.5", "discountAmount": 1 }, { "productId": p2, "quantity": 4, "unitCost": 3 }]
    }), t).await.expect(201);
    assert_eq!(order["code"], "PC-000001");
    assert_eq!(order["status"], "draft");
    assert_eq!(order["warehouseId"], warehouse);
    assert_eq!(order["subtotal"], "37.00");
    assert_eq!(order["discountAmount"], "1.00");
    assert_eq!(order["total"], "43.50");
    assert_eq!(order["items"][0]["line"], 1);
    assert_eq!(order["items"][0]["description"], "Parafuso");
    assert_eq!(order["items"][0]["total"], "24.00");
    let o = id(&order);

    // Sent, then received
    assert_eq!(api.post(&format!("/v1/purchase-orders/{o}/receive"), json!({}), t).await.expect(409)["code"], "invalid_status");
    assert_eq!(api.post(&format!("/v1/purchase-orders/{o}/send"), json!({}), t).await.expect(200)["status"], "sent");
    let received = api.post(&format!("/v1/purchase-orders/{o}/receive"), json!({}), t).await;
    assert_eq!(received.status, 201);
    let receipt = received.body;
    let r = id(&receipt);
    assert!(received.headers["location"].to_str().unwrap().ends_with(&format!("/v1/purchase-receipts/{r}")));
    assert_eq!(receipt["code"], "REC-000001");
    assert_eq!(receipt["total"], "43.50");
    assert_eq!(receipt["items"][0]["apportionedCosts"], "5.00");
    assert_eq!(receipt["items"][1]["apportionedCosts"], "2.50");

    // Only 4 of the first, with the invoice and a term
    let items = receipt["items"].as_array().unwrap();
    let key = "3526 0111 2223 3300 0181 5500 1000 0001 2310 0000 1234";
    let bad_key = api.put(&format!("/v1/purchase-receipts/{r}"), json!({ "supplierId": supplier, "warehouseId": warehouse, "invoiceKey": "123",
        "items": [{ "productId": p1, "quantity": 1, "unitCost": 1 }] }), t).await.expect(422);
    assert_eq!(bad_key["errors"]["invoiceKey"], json!(["A chave de acesso tem 44 dígitos."]));
    let price = api.put(&format!("/v1/purchase-receipts/{r}"), json!({ "supplierId": supplier, "warehouseId": warehouse,
        "items": [{ "productId": p1, "quantity": 1, "unitCost": 1, "updateSalePrice": true }] }), t).await.expect(422);
    assert_eq!(price["errors"]["items[0].newSalePrice"], json!(["Informe o novo preço de venda."]));
    api.put(&format!("/v1/purchase-receipts/{r}"), json!({ "purchaseOrderId": o, "supplierId": supplier, "warehouseId": warehouse,
        "invoiceNumber": "123", "invoiceKey": key, "invoiceDate": "2026-01-10", "paymentTermId": two, "freightAmount": 6, "otherCosts": "1.5",
        "items": [
            { "id": items[0]["id"], "purchaseOrderItemId": items[0]["purchaseOrderItemId"], "productId": p1, "quantity": 4, "unitCost": "2.5",
              "updateSalePrice": true, "newSalePrice": "9.90" },
            { "id": items[1]["id"], "purchaseOrderItemId": items[1]["purchaseOrderItemId"], "productId": p2, "quantity": 4, "unitCost": 3 }
        ] }), t).await.expect(204);
    let draft = api.get(&format!("/v1/purchase-receipts/{r}"), t).await.expect(200);
    assert_eq!(draft["invoiceKey"], key.replace(' ', ""));
    assert_eq!(draft["total"], "29.50");
    assert_eq!(draft["items"][0]["apportionedCosts"], "3.41");

    let confirmed = api.post(&format!("/v1/purchase-receipts/{r}/confirm"), json!({}), t).await.expect(200);
    assert_eq!(confirmed["status"], "confirmed");
    assert!(confirmed["receivedAt"].is_string());
    let now = api.get(&format!("/v1/purchase-orders/{o}"), t).await.expect(200);
    assert_eq!(now["status"], "partially_received");
    assert_eq!(now["items"][0]["receivedQuantity"], "4.0000");
    let product = api.get(&format!("/v1/products/{p1}"), t).await.expect(200);
    assert_eq!(product["costPrice"], "3.3525");
    assert_eq!(product["averageCost"], "3.3525");
    assert_eq!(product["salePrice"], "9.90");
    let balance = api.get(&format!("/v1/stock/balances?productId={p1}"), t).await.expect(200);
    assert_eq!(balance[0]["quantity"], "4.0000");
    let titles = api.get(&format!("/v1/financial-titles?sourceId={r}"), t).await.expect(200);
    assert_eq!(titles[0]["description"], "Compra REC-000001 (NF 123)");
    assert_eq!(titles[0]["kind"], "payable");
    assert_eq!(titles[0]["totalAmount"], "29.50");
    assert_eq!(titles[0]["documentNumber"], "123");
    assert_eq!(titles[0]["installments"][0]["dueDate"], "2026-02-09");
    assert_eq!(titles[0]["installments"][1]["amount"], "14.75");
    // A title of a document changes only through it
    let title = id(&titles[0]);
    assert_eq!(api.delete(&format!("/v1/financial-titles/{title}"), t).await.expect(409)["code"], "source_document");
    assert_eq!(api.post(&format!("/v1/purchase-receipts/{r}/confirm"), json!({}), t).await.expect(409)["code"], "invalid_status");
    assert_eq!(api.post(&format!("/v1/purchase-orders/{o}/cancel"), json!({ "reason": "x" }), t).await.expect(409)["code"], "invalid_status");

    // The rest: without the freight, which came with the first
    let rest = api.post(&format!("/v1/purchase-orders/{o}/receive"), json!({}), t).await.expect(201);
    assert_eq!(rest["items"].as_array().unwrap().len(), 1);
    assert_eq!(rest["items"][0]["quantity"], "6.0000");
    assert_eq!(rest["items"][0]["discountAmount"], "0.60");
    assert_eq!(rest["freightAmount"], "0.00");
    api.post(&format!("/v1/purchase-receipts/{}/confirm", id(&rest)), json!({}), t).await.expect(200);
    assert_eq!(api.get(&format!("/v1/purchase-orders/{o}"), t).await.expect(200)["status"], "received");

    // Cancelling the first takes its goods out, reopens the order and cancels its payable
    let cancelled = api.post(&format!("/v1/purchase-receipts/{r}/cancel"), json!({}), t).await.expect(200);
    assert_eq!(cancelled["status"], "cancelled");
    let now = api.get(&format!("/v1/purchase-orders/{o}"), t).await.expect(200);
    assert_eq!(now["status"], "partially_received");
    assert_eq!(now["items"][0]["receivedQuantity"], "6.0000");
    assert_eq!(now["items"][1]["receivedQuantity"], "0.0000");
    assert_eq!(api.get(&format!("/v1/stock/balances?productId={p1}"), t).await.expect(200)[0]["quantity"], "6.0000");
    let title = api.get(&format!("/v1/financial-titles/{title}"), t).await.expect(200);
    assert_eq!(title["status"], "cancelled");
    assert_eq!(title["cancelReason"], "Cancelamento de REC-000001");

    // More than the order has left
    let over = api.post("/v1/purchase-receipts", json!({ "purchaseOrderId": o, "supplierId": supplier, "warehouseId": warehouse,
        "generatePayable": false, "items": [{ "purchaseOrderItemId": now["items"][0]["id"], "productId": p1, "quantity": 5, "unitCost": 1 }] }), t)
        .await.expect(201);
    assert_eq!(over["code"], "REC-000003");
    let refused = api.post(&format!("/v1/purchase-receipts/{}/confirm", id(&over)), json!({}), t).await.expect(422);
    assert_eq!(refused["errors"]["items[0].quantity"], json!(["Recebimento maior que o saldo do pedido (4)."]));
    let wrong = api.post("/v1/purchase-receipts", json!({ "purchaseOrderId": o, "supplierId": supplier, "warehouseId": warehouse,
        "items": [{ "purchaseOrderItemId": now["items"][0]["id"], "productId": p2, "quantity": 1, "unitCost": 1 }] }), t).await.expect(422);
    assert_eq!(wrong["errors"]["items[0].purchaseOrderItemId"], json!(["Item do pedido não encontrado para este produto."]));

    // A draft order is cancelled with a reason
    let draft = api.post("/v1/purchase-orders", json!({ "supplierId": supplier, "storeId": store,
        "items": [{ "productId": p2, "quantity": 1, "unitCost": 1 }] }), t).await.expect(201);
    let d = id(&draft);
    assert_eq!(api.post(&format!("/v1/purchase-orders/{d}/cancel"), json!({}), t).await.expect(422)["errors"]["reason"],
        json!(["não deve estar em branco"]));
    let gone = api.post(&format!("/v1/purchase-orders/{d}/cancel"), json!({ "reason": " sem estoque " }), t).await.expect(200);
    assert_eq!(gone["status"], "cancelled");
    assert_eq!(gone["cancelReason"], "sem estoque");
    assert_eq!(api.delete(&format!("/v1/purchase-orders/{d}"), t).await.expect(409)["code"], "invalid_status");
}
