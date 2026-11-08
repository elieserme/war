//! The service orders (04 §9, §11.4): opened with equipments and items, worked on (the parts
//! reserved), completed (the parts out at their cost), reopened (the parts back), delivered
//! (the money in), cancelled, signed, printed, on the board, and a technician who sees only
//! the orders assigned to them

mod common;

use common::TestApi;
use reqwest::Method;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

fn id(v: &Value) -> String {
    v["id"].as_str().unwrap().to_string()
}

fn png() -> Vec<u8> {
    let img = image::RgbaImage::from_pixel(40, 20, image::Rgba([0, 0, 0, 255]));
    let mut out = Vec::new();
    img.write_with_encoder(image::codecs::png::PngEncoder::new(&mut out)).unwrap();
    out
}

async fn balance(api: &TestApi, t: Option<&str>, product: &str) -> (String, String) {
    let b = api.get(&format!("/v1/stock/balances?productId={product}"), t).await.expect(200);
    (b[0]["quantity"].as_str().unwrap().into(), b[0]["reserved"].as_str().unwrap().into())
}

#[tokio::test]
async fn a_service_order_from_the_entry_to_the_delivery() {
    let api = TestApi::start().await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(owner.as_str());
    let me = api.get("/v1/auth/me", t).await.expect(200)["user"]["id"].clone();
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let warehouse = id(&warehouses[0]);
    let store = warehouses[0]["storeId"].clone();
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    let part = id(&api.post("/v1/products", json!({ "sku": "tela", "name": "Tela", "unitId": unit, "salePrice": 100 }), t).await.expect(201));
    let labor = id(&api.post("/v1/products", json!({ "kind": "service", "sku": "mo", "name": "Mão de obra", "unitId": unit, "salePrice": 80 }), t)
        .await.expect(201));
    api.post("/v1/stock/adjustments", json!({ "warehouseId": warehouse, "reason": "initial", "items": [
        { "productId": part, "quantity": 10, "unitCost": 40 }] }), t).await.expect(201);
    let customer = id(&api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "document": "52998224725" }), t).await.expect(201));

    let invalid = api.post("/v1/service-orders", json!({ "storeId": store, "customerId": customer, "reportedIssue": " " }), t).await.expect(422);
    assert!(invalid["errors"]["reportedIssue"].is_array(), "{invalid}");
    let order = api.post("/v1/service-orders", json!({ "storeId": store, "customerId": customer, "reportedIssue": "Tela quebrada",
        "discountAmount": 10, "equipments": [{ "equipmentType": "Celular", "brand": "X", "serialNumber": "SN123", "passwordHint": "1234" }],
        "items": [{ "productId": part, "quantity": 1 }, { "productId": labor, "quantity": 1, "discountAmount": 5 }] }), t).await.expect(201);
    let oid = id(&order);
    assert_eq!(order["code"], "OS-000001");
    assert_eq!(order["status"], "open");
    assert_eq!(order["priority"], "normal");
    assert_eq!(order["attendantId"], me);
    assert_eq!(order["contactName"], "Ana");
    assert_eq!(order["warehouseId"], warehouse.as_str());
    assert_eq!(order["items"][1]["kind"], "service");
    assert_eq!(order["items"][1]["description"], "Mão de obra");
    assert_eq!(order["subtotalProducts"], "100.00");
    assert_eq!(order["subtotalServices"], "75.00");
    assert_eq!(order["total"], "165.00");
    assert_eq!(order["equipments"][0]["passwordHint"], "1234");
    assert_eq!(order["overdue"], false);
    assert_eq!(order["history"].as_array().unwrap().len(), 1);
    assert_eq!(order["history"][0]["toStatus"], "open");
    // The history of the record has no status history
    let revisions = api.get(&format!("/v1/service-orders/{oid}/revisions"), t).await.expect(200);
    assert!(revisions[0]["snapshot"].get("history").is_none_or(Value::is_null), "{revisions}");
    // ?q= also looks in the equipments and the customer
    assert_eq!(api.get("/v1/service-orders?q=sn12", t).await.header("x-total-count"), "1");
    assert_eq!(api.get("/v1/service-orders?q=ana", t).await.header("x-total-count"), "1");
    assert_eq!(api.get("/v1/service-orders?q=nada", t).await.header("x-total-count"), "0");

    // Approval only while awaiting it; the transitions are checked
    let wrong = api.post(&format!("/v1/service-orders/{oid}/status"), json!({ "status": "awaiting_parts" }), t).await.expect(409);
    assert_eq!(wrong["code"], "invalid_transition");
    api.post(&format!("/v1/service-orders/{oid}/status"), json!({ "status": "diagnosing" }), t).await.expect(200);
    let waiting = api.post(&format!("/v1/service-orders/{oid}/status"), json!({ "status": "awaiting_approval" }), t).await.expect(200);
    assert_eq!(waiting["approvalStatus"], "pending");
    let approved = api.post(&format!("/v1/service-orders/{oid}/approval"), json!({ "approved": true, "approvedByName": "Ana", "channel": "whatsapp" }), t)
        .await.expect(200);
    assert_eq!(approved["status"], "approved");
    assert_eq!(approved["history"][3]["notes"], "Aprovada por Ana");

    // In progress, the parts are reserved and follow the items
    let working = api.post(&format!("/v1/service-orders/{oid}/status"), json!({ "status": "in_progress" }), t).await.expect(200);
    assert_eq!(working["stockReserved"], true);
    assert!(working["startedAt"].is_string());
    assert_eq!(balance(&api, t, &part).await, ("10.0000".into(), "1.0000".into()));
    let more = api.put(&format!("/v1/service-orders/{oid}/items"), json!({ "items": [
        { "productId": part, "quantity": 2 }, { "productId": labor, "quantity": 1 }] }), t).await.expect(200);
    assert_eq!(more["total"], "270.00");
    assert_eq!(balance(&api, t, &part).await, ("10.0000".into(), "2.0000".into()));
    api.put(&format!("/v1/service-orders/{oid}/equipments"), json!({ "equipments": [{ "equipmentType": "Tablet" }] }), t).await.expect(200);

    // Completed: the parts out at their cost; the warranty
    let blank = api.post(&format!("/v1/service-orders/{oid}/complete"), json!({}), t).await.expect(422);
    assert!(blank["errors"]["solution"].is_array(), "{blank}");
    let done = api.post(&format!("/v1/service-orders/{oid}/complete"), json!({ "solution": "Tela trocada", "warrantyDays": 30 }), t).await.expect(200);
    assert_eq!(done["status"], "completed");
    assert_eq!(done["stockReserved"], false);
    assert_eq!(done["items"][0]["stockApplied"], true);
    assert_eq!(done["items"][0]["unitCost"], "40.0000");
    assert_eq!(done["items"][1]["stockApplied"], false);
    assert!(done["warrantyUntil"].is_string());
    assert_eq!(balance(&api, t, &part).await, ("8.0000".into(), "0.0000".into()));
    api.put(&format!("/v1/service-orders/{oid}/items"), json!({ "items": [] }), t).await.expect(409);

    // Reopened, the parts come back; completed again
    let reopened = api.post(&format!("/v1/service-orders/{oid}/status"), json!({ "status": "in_progress" }), t).await.expect(200);
    assert_eq!(reopened["completedAt"], Value::Null);
    assert_eq!(balance(&api, t, &part).await, ("10.0000".into(), "2.0000".into()));
    api.post(&format!("/v1/service-orders/{oid}/complete"), json!({}), t).await.expect(200);
    assert_eq!(balance(&api, t, &part).await, ("8.0000".into(), "0.0000".into()));

    let board = api.get("/v1/service-orders/board", t).await.expect(200);
    let completed = board.as_array().unwrap().iter().find(|c| c["status"] == "completed").unwrap();
    assert_eq!(completed["count"], 1);
    assert_eq!(completed["orders"][0]["customerName"], "Ana");
    assert_eq!(board.as_array().unwrap().len(), 7);

    // Delivered: payments or a term; the customer's signature
    let none = api.post(&format!("/v1/service-orders/{oid}/deliver"), json!({}), t).await.expect(422);
    assert!(none["errors"]["payments"].is_array(), "{none}");
    let methods = api.get("/v1/payment-methods?size=20", t).await.expect(200);
    let pix = id(methods.as_array().unwrap().iter().find(|m| m["name"] == "PIX").unwrap());
    let signature = format!("data:image/png;base64,{}", base64::Engine::encode(&base64::engine::general_purpose::STANDARD, png()));
    let delivered = api.post(&format!("/v1/service-orders/{oid}/deliver"), json!({ "signature": signature,
        "payments": [{ "paymentMethodId": pix, "amount": "270.00" }] }), t).await.expect(200);
    assert_eq!(delivered["status"], "delivered");
    assert_eq!(delivered["paidAmount"], "270.00");
    assert!(delivered["customerSignatureUrl"].is_string());
    let titles = api.get(&format!("/v1/financial-titles?sourceId={oid}"), t).await.expect(200);
    assert_eq!(titles[0]["status"], "paid");
    assert_eq!(titles[0]["totalAmount"], "270.00");
    assert_eq!(titles[0]["description"], "OS OS-000001 (PIX)");
    let cancel = api.post(&format!("/v1/service-orders/{oid}/cancel"), json!({ "reason": "Desistiu" }), t).await.expect(409);
    assert_eq!(cancel["code"], "invalid_status");
    let signed = api.upload(Method::PUT, &format!("/v1/service-orders/{oid}/signature"), png(), &[("kind", "technician")], t).await.expect(200);
    assert!(signed["technicianSignatureUrl"].is_string());
    api.upload(Method::PUT, &format!("/v1/service-orders/{oid}/signature"), png(), &[], t).await.expect(422);

    let printed = api.get(&format!("/v1/service-orders/{oid}/print"), t).await.expect(200);
    assert_eq!(printed["customer"]["name"], "Ana");
    assert_eq!(printed["order"]["code"], "OS-000001");
    assert!(printed["totalInWords"].as_str().unwrap().starts_with("duzentos e setenta reais"));

    // Only an open order is deleted; the others are cancelled, their parts back
    let other = api.post("/v1/service-orders", json!({ "storeId": store, "customerId": customer, "reportedIssue": "Não liga",
        "items": [{ "productId": part, "quantity": 3 }] }), t).await.expect(201);
    let other_id = id(&other);
    assert_eq!(other["code"], "OS-000002");
    api.post(&format!("/v1/service-orders/{other_id}/status"), json!({ "status": "in_progress" }), t).await.expect(200);
    assert_eq!(balance(&api, t, &part).await, ("8.0000".into(), "3.0000".into()));
    api.delete(&format!("/v1/service-orders/{other_id}"), t).await.expect(409);
    let cancelled = api.post(&format!("/v1/service-orders/{other_id}/status"), json!({ "status": "cancelled", "notes": "Sem conserto" }), t)
        .await.expect(200);
    assert_eq!(cancelled["status"], "cancelled");
    assert_eq!(cancelled["cancelReason"], "Sem conserto");
    assert_eq!(balance(&api, t, &part).await, ("8.0000".into(), "0.0000".into()));
    let third = api.post("/v1/service-orders", json!({ "storeId": store, "customerId": customer, "reportedIssue": "Riscado" }), t).await.expect(201);
    api.delete(&format!("/v1/service-orders/{}", id(&third)), t).await.expect(204);
}

#[tokio::test]
async fn a_technician_sees_only_their_orders() {
    let api = TestApi::start().await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(owner.as_str());
    let store = api.get("/v1/warehouses", t).await.expect(200)[0]["storeId"].clone();
    let customer = id(&api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "document": "52998224725" }), t).await.expect(201));
    let role = api.post("/v1/roles", json!({ "code": "tech", "name": "Técnico",
        "permissionCodes": ["service_orders.read", "service_orders.create", "service_orders.update", "service_orders.complete"] }), t).await.expect(201);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [id(&role)] }), t).await.expect(201);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None).await.expect(200);
    let joao_id = joao["user"]["id"].clone();
    let j = token(&joao);
    let j = Some(j.as_str());

    let body = json!({ "storeId": store, "customerId": customer, "reportedIssue": "Tela quebrada",
        "equipments": [{ "equipmentType": "Celular", "passwordHint": "1234" }] });
    let assigned = api.post("/v1/service-orders", body.clone(), t).await.expect(201);
    let other = api.post("/v1/service-orders", body.clone(), t).await.expect(201);
    // Assigning needs service_orders.assign
    let mut with_tech = body.clone();
    with_tech["technicianId"] = joao_id.clone();
    api.post("/v1/service-orders", with_tech, j).await.expect(403);
    let stranger = api.post(&format!("/v1/service-orders/{}/assign", id(&assigned)), json!({ "technicianId": uuid::Uuid::now_v7() }), t).await.expect(422);
    assert!(stranger["errors"]["technicianId"].is_array(), "{stranger}");
    let given = api.post(&format!("/v1/service-orders/{}/assign", id(&assigned)), json!({ "technicianId": joao_id }), t).await.expect(200);
    assert_eq!(given["technicianId"], joao_id);
    let own = api.post("/v1/service-orders", body, j).await.expect(201);
    assert_eq!(own["attendantId"], joao_id);
    // His own (attendant) shows no password: he is not its technician
    assert_eq!(own["equipments"][0]["passwordHint"], Value::Null);

    let list = api.get("/v1/service-orders", j).await;
    assert_eq!(list.header("x-total-count"), "2");
    let seen = api.get(&format!("/v1/service-orders/{}", id(&assigned)), j).await.expect(200);
    assert_eq!(seen["equipments"][0]["passwordHint"], "1234");
    api.get(&format!("/v1/service-orders/{}", id(&other)), j).await.expect(404);
    api.post(&format!("/v1/service-orders/{}/status", id(&other)), json!({ "status": "diagnosing" }), j).await.expect(404);
    api.get(&format!("/v1/service-orders/{}/print", id(&other)), j).await.expect(404);
    let board = api.get("/v1/service-orders/board", j).await.expect(200);
    assert_eq!(board[0]["count"], 2);
    assert_eq!(api.get("/v1/service-orders/board", t).await.expect(200)[0]["count"], 3);
}
