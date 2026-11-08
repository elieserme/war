//! The stock (04 §6): adjustments with the weighted average cost, the shortage, the
//! reversal, the balances and the kardex; transfers and inventory counts

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

struct Setup {
    api: TestApi,
    token: String,
    warehouse: String,
    other: String,
    product: String,
    second: String,
}

async fn setup() -> Setup {
    let api = TestApi::start().await;
    let token = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(token.as_str());
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let warehouse = warehouses[0]["id"].as_str().unwrap().to_string();
    let store = warehouses[0]["storeId"].clone();
    let other = api.post("/v1/warehouses", json!({ "storeId": store, "code": "d02", "name": "Fundos" }), t).await.expect(201)["id"]
        .as_str().unwrap().to_string();
    let unit = api.get("/v1/units?code=UN", t).await.expect(200)[0]["id"].as_str().unwrap().to_string();
    let product = api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "costPrice": 4, "minStock": 5 }), t)
        .await.expect(201)["id"].as_str().unwrap().to_string();
    let second = api.post("/v1/products", json!({ "sku": "p2", "name": "Arruela", "unitId": unit }), t)
        .await.expect(201)["id"].as_str().unwrap().to_string();
    api.post("/v1/products", json!({ "kind": "service", "sku": "s1", "name": "Montagem", "unitId": unit }), t).await.expect(201);
    Setup { api, token, warehouse, other, product, second }
}

#[tokio::test]
async fn adjustments_costs_and_reversal() {
    let Setup { api, token, warehouse, product, .. } = setup().await;
    let t = Some(token.as_str());

    let bad = api.post("/v1/stock/adjustments", json!({ "items": [] }), t).await.expect(422);
    assert_eq!(bad["errors"]["warehouseId"], json!(["não deve ser nulo"]));
    assert_eq!(bad["errors"]["reason"], json!(["não deve ser nulo"]));
    assert_eq!(bad["errors"]["items"], json!(["não deve estar vazio"]));
    let zero = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "adjustment",
        "items": [{ "productId": product, "direction": "in", "quantity": 0 }] }), t).await.expect(422);
    assert_eq!(zero["errors"]["items[0].quantity"], json!(["deve ser maior que 0"]));
    let only = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "loss",
        "items": [{ "productId": product, "direction": "in", "quantity": 1 }] }), t).await.expect(422);
    assert_eq!(only["errors"]["items[0].direction"], json!(["Este motivo só permite out."]));

    // Entries recompute the weighted average cost
    let first = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "initial",
        "items": [{ "productId": product, "quantity": 10, "unitCost": 5 }] }), t).await.expect(201);
    let movement = &first["movements"][0];
    assert_eq!(movement["direction"], "in");
    assert_eq!(movement["sourceType"], "manual");
    assert_eq!(movement["sourceId"], first["id"]);
    assert_eq!(movement["totalCost"], "50.00");
    api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "adjustment",
        "items": [{ "productId": product, "direction": "in", "quantity": "10", "unitCost": "8" }] }), t).await.expect(201);
    let p = api.get(&format!("/v1/products/{product}"), t).await.expect(200);
    assert_eq!(p["averageCost"], "6.5000");

    // An exit takes the average and keeps it; more than there is is a 409
    let loss = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "loss",
        "items": [{ "productId": product, "quantity": 3, "notes": " quebrou " }] }), t).await.expect(201);
    assert_eq!(loss["movements"][0]["unitCost"], "6.5000");
    assert_eq!(loss["movements"][0]["balanceAfter"], "17.0000");
    assert_eq!(loss["movements"][0]["notes"], "quebrou");
    let short = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "loss",
        "items": [{ "productId": product, "quantity": 100 }] }), t).await.expect(409);
    assert_eq!(short["code"], "insufficient_stock");
    assert_eq!(short["errors"]["items[0]"], json!(["P1: disponível 17, necessário 100."]));

    // newQuantity moves the difference
    let set = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "adjustment",
        "items": [{ "productId": product, "newQuantity": 20 }] }), t).await.expect(201);
    assert_eq!(set["movements"][0]["quantity"], "3.0000");
    let same = api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "adjustment",
        "items": [{ "productId": product, "newQuantity": 20 }] }), t).await.expect(201);
    assert_eq!(same["movements"], json!([]));

    // The reversal, once
    let id = loss["movements"][0]["id"].as_str().unwrap();
    let reversed = api.post(&format!("/v1/stock/movements/{id}/reverse"), json!({}), t).await.expect(200);
    assert_eq!(reversed["direction"], "in");
    assert_eq!(reversed["reason"], "reversal");
    assert_eq!(reversed["reversalOf"], id);
    assert_eq!(reversed["balanceAfter"], "23.0000");
    assert_eq!(api.post(&format!("/v1/stock/movements/{id}/reverse"), json!({}), t).await.expect(409)["code"], "already_reversed");
    let again = reversed["id"].as_str().unwrap();
    assert_eq!(api.post(&format!("/v1/stock/movements/{again}/reverse"), json!({}), t).await.expect(409)["code"], "not_reversible");

    // Balances, the stock of the product and the kardex
    let balances = api.get("/v1/stock/balances?q=parafuso", t).await;
    assert_eq!(balances.header("x-total-count"), "1");
    assert_eq!(balances.body[0]["quantity"], "23.0000");
    assert_eq!(balances.body[0]["available"], "23.0000");
    assert_eq!(api.get("/v1/stock/balances?belowMin=true", t).await.expect(200), json!([]));
    assert_eq!(api.get(&format!("/v1/products/{product}/stock"), t).await.expect(200).as_array().unwrap().len(), 1);
    let kardex = api.get(&format!("/v1/products/{product}/movements?size=2"), t).await;
    assert_eq!(kardex.header("x-total-count"), "5");
    assert_eq!(kardex.body[0]["reason"], "reversal");
    assert_eq!(api.get("/v1/stock/movements?reason=loss", t).await.expect(200).as_array().unwrap().len(), 1);
    api.get("/v1/stock/movements?dateFrom=ontem", t).await.expect(400);
    let today = api.get("/v1/stock/movements?direction=in", t).await.expect(200);
    assert_eq!(today.as_array().unwrap().len(), 4);
    api.get(&format!("/v1/products/{}/stock", uuid::Uuid::now_v7()), t).await.expect(404);
}

#[tokio::test]
async fn transfers_and_counts() {
    let Setup { api, token, warehouse, other, product, second } = setup().await;
    let t = Some(token.as_str());
    api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "initial",
        "items": [{ "productId": product, "quantity": 10, "unitCost": 3 }] }), t).await.expect(201);

    // Transfers
    let same = api.post("/v1/stock/transfers", json!({ "fromWarehouseId": warehouse, "toWarehouseId": warehouse,
        "items": [{ "productId": product, "quantity": 1 }] }), t).await.expect(422);
    assert_eq!(same["errors"]["toWarehouseId"], json!(["O destino deve ser outro depósito."]));
    let repeated = api.post("/v1/stock/transfers", json!({ "fromWarehouseId": warehouse, "toWarehouseId": other,
        "items": [{ "productId": product, "quantity": 1 }, { "productId": product, "quantity": 2 }] }), t).await.expect(422);
    assert_eq!(repeated["errors"]["items[1].productId"], json!(["Produto repetido na transferência."]));
    let made = api.post("/v1/stock/transfers", json!({ "fromWarehouseId": warehouse, "toWarehouseId": other,
        "items": [{ "productId": product, "quantity": 4 }] }), t).await.expect(201);
    assert_eq!(made["code"], "TRF-000001");
    assert_eq!(made["status"], "draft");
    let id = made["id"].as_str().unwrap();
    let done = api.post(&format!("/v1/stock/transfers/{id}/complete"), json!({}), t).await.expect(200);
    assert_eq!(done["status"], "completed");
    assert!(done["completedAt"].is_string());
    let moved = api.get(&format!("/v1/stock/movements?sourceId={id}"), t).await.expect(200);
    assert_eq!(moved.as_array().unwrap().len(), 2);
    let into = api.get(&format!("/v1/stock/balances?warehouseId={other}"), t).await.expect(200);
    assert_eq!(into[0]["quantity"], "4.0000");
    assert_eq!(into[0]["averageCost"], "3.0000");
    let again = api.post(&format!("/v1/stock/transfers/{id}/complete"), json!({}), t).await.expect(409);
    assert_eq!(again["detail"], "Não é possível concluir um documento em completed.");
    let edit = api.put(&format!("/v1/stock/transfers/{id}"), json!({ "fromWarehouseId": warehouse, "toWarehouseId": other,
        "items": [{ "productId": product, "quantity": 1 }] }), t).await.expect(409);
    assert_eq!(edit["detail"], "Um documento em completed não pode ser alterado nem excluído.");
    let big = api.post("/v1/stock/transfers", json!({ "fromWarehouseId": warehouse, "toWarehouseId": other,
        "items": [{ "productId": product, "quantity": 50 }] }), t).await.expect(201);
    assert_eq!(big["code"], "TRF-000002");
    let big_id = big["id"].as_str().unwrap();
    assert_eq!(api.post(&format!("/v1/stock/transfers/{big_id}/complete"), json!({}), t).await.expect(409)["code"], "insufficient_stock");
    // A draft is deleted and restored with its number
    api.delete(&format!("/v1/stock/transfers/{big_id}"), t).await.expect(204);
    let restored = api.post(&format!("/v1/stock/transfers/{big_id}/restore"), json!({}), t).await;
    let restored = restored.expect(200);
    assert_eq!(restored["code"], "TRF-000002");
    assert_eq!(restored["status"], "draft");
    assert_eq!(restored["items"][0]["quantity"], "50.0000");
    assert_eq!(api.get("/v1/stock/transfers/trash", t).await.expect(200), json!([]));

    // An inventory count of the whole warehouse
    let wrong = api.post("/v1/inventory-counts", json!({ "warehouseId": warehouse, "items": [{ "productId": product }] }), t).await.expect(422);
    assert_eq!(wrong["errors"]["items"], json!(["Os itens vêm dos saldos ao iniciar a contagem."]));
    let count = api.post("/v1/inventory-counts", json!({ "warehouseId": warehouse }), t).await.expect(201);
    assert_eq!(count["code"], "INV-000001");
    assert_eq!(count["scope"], "full");
    let cid = count["id"].as_str().unwrap();
    api.put(&format!("/v1/inventory-counts/{cid}/items"), json!({ "items": [{ "productId": product, "countedQuantity": 1 }] }), t).await.expect(409);
    let started = api.post(&format!("/v1/inventory-counts/{cid}/start"), json!({}), t).await.expect(200);
    assert_eq!(started["status"], "counting");
    // The products with stock control, by name: Arruela (no balance), Parafuso (6)
    assert_eq!(started["items"].as_array().unwrap().len(), 2);
    let expected: Vec<&str> = started["items"].as_array().unwrap().iter().map(|i| i["expectedQuantity"].as_str().unwrap()).collect();
    assert!(expected.contains(&"6.0000") && expected.contains(&"0.0000"));
    let empty = api.put(&format!("/v1/inventory-counts/{cid}/items"), json!({ "items": [] }), t).await.expect(422);
    assert_eq!(empty["errors"]["items"], json!(["não deve estar vazio"]));
    let counted = api.put(&format!("/v1/inventory-counts/{cid}/items"), json!({ "items": [
        { "productId": product, "countedQuantity": 8 }, { "productId": second, "countedQuantity": "2.5" }
    ] }), t).await.expect(200);
    let item = counted["items"].as_array().unwrap().iter().find(|i| i["productId"] == product.as_str()).unwrap().clone();
    assert_eq!(item["difference"], "2.0000");
    assert!(item["countedBy"].is_string());
    let closed = api.post(&format!("/v1/inventory-counts/{cid}/close"), json!({}), t).await.expect(200);
    assert_eq!(closed["status"], "closed");
    let after = api.get(&format!("/v1/stock/balances?warehouseId={warehouse}"), t).await.expect(200);
    let quantity = |id: &str| after.as_array().unwrap().iter().find(|b| b["productId"] == id).unwrap()["quantity"].clone();
    assert_eq!(quantity(&product), "8.0000");
    assert_eq!(quantity(&second), "2.5000");
    assert_eq!(api.post(&format!("/v1/inventory-counts/{cid}/cancel"), json!({}), t).await.expect(409)["code"], "invalid_status");

    // A count of selected products, cancelled
    let selected = api.post("/v1/inventory-counts", json!({ "warehouseId": other, "scope": "selected", "items": [{ "productId": product }] }), t).await.expect(201);
    let sid = selected["id"].as_str().unwrap();
    assert_eq!(api.post(&format!("/v1/inventory-counts/{sid}/cancel"), json!({}), t).await.expect(200)["status"], "cancelled");
}

