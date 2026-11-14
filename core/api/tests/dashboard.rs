//! The dashboard (04 §12.1): the sales of the period against the previous one, the open
//! orders, the dues, the balances, the low stock, the top products, the chart, and the
//! visibility of a seller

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
async fn the_dashboard_of_the_owner_and_of_a_seller() {
    let api = TestApi::start().await;
    let owner = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(owner.as_str());
    let warehouses = api.get("/v1/warehouses", t).await.expect(200);
    let store = warehouses[0]["storeId"].clone();
    let unit = id(&api.get("/v1/units?code=UN", t).await.expect(200)[0]);
    let p1 = id(&api.post("/v1/products", json!({ "sku": "p1", "name": "Parafuso", "unitId": unit, "salePrice": 10, "minStock": 5 }), t)
        .await.expect(201));
    api.post("/v1/stock/adjustments", json!({ "warehouseId": id(&warehouses[0]), "reason": "initial", "items": [
        { "productId": p1, "quantity": 6, "unitCost": 4 }] }), t).await.expect(201);
    let methods = api.get("/v1/payment-methods?size=20", t).await.expect(200);
    let pix = id(methods.as_array().unwrap().iter().find(|m| m["name"] == "PIX").unwrap());
    for quantity in [1, 2] {
        api.post("/v1/sales-orders", json!({ "storeId": store, "complete": true, "items": [{ "productId": p1, "quantity": quantity }],
            "payments": [{ "paymentMethodId": pix, "amount": 10 * quantity }] }), t).await.expect(201);
    }

    let summary = api.get("/v1/dashboard/summary", t).await.expect(200);
    assert_eq!(summary["dateFrom"], summary["dateTo"]);
    assert_eq!(summary["sales"]["current"], json!({ "count": 2, "total": "30.00", "averageTicket": "15.00" }));
    assert_eq!(summary["sales"]["previous"]["count"], 0);
    assert_eq!(summary["sales"]["totalChangePercent"], Value::Null);
    assert_eq!(summary["serviceOrders"].as_array().unwrap().len(), 7);
    assert_eq!(summary["receivable"], json!({ "today": "0.00", "overdue": "0.00" }));
    assert!(summary["accounts"].as_array().unwrap().iter().any(|a| a["balance"] == "30.00"));
    // 6 − 3 sold = 3 below the minimum of 5
    assert_eq!(summary["lowStock"], 1);
    assert_eq!(summary["topProducts"], json!([{ "productId": p1, "sku": "P1", "name": "Parafuso", "quantity": "3.0000", "total": "30.00" }]));
    let month = api.get(&format!("/v1/dashboard/summary?period=7d&storeId={}", store.as_str().unwrap()), t).await.expect(200);
    assert_eq!(month["sales"]["current"]["count"], 2);
    assert_eq!(api.get("/v1/dashboard/summary?period=year", t).await.expect(422)["errors"]["period"], json!(["Use today, 7d, 30d, month ou custom."]));
    assert!(api.get("/v1/dashboard/summary?period=custom&dateFrom=2026-01-01", t).await.expect(422)["errors"]["dateTo"].is_array());
    api.get("/v1/dashboard/summary?storeId=abc", t).await.expect(400);

    let chart = api.get("/v1/dashboard/sales-chart", t).await.expect(200);
    let points = chart.as_array().unwrap();
    assert_eq!(points.len(), 30);
    assert_eq!(points[29]["count"], 2);
    assert_eq!(points[29]["total"], "30.00");
    assert_eq!(points[0]["total"], "0.00");
    let weeks = api.get("/v1/dashboard/sales-chart?period=custom&dateFrom=2026-11-01&dateTo=2026-11-30&groupBy=week", t).await.expect(200);
    assert_eq!(weeks[0]["date"], "2026-10-26");
    assert_eq!(weeks.as_array().unwrap().len(), 6);
    assert!(api.get("/v1/dashboard/sales-chart?groupBy=year", t).await.expect(422)["errors"]["groupBy"].is_array());

    // A seller sees only their sales, and no money
    let role = api.post("/v1/roles", json!({ "code": "clerk", "name": "Balconista", "permissionCodes": ["dashboard.read", "sales.read"] }), t)
        .await.expect(201);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [id(&role)] }), t).await.expect(201);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = token(&api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None)
        .await.expect(200));
    let j = Some(joao.as_str());
    let his = api.get("/v1/dashboard/summary", j).await.expect(200);
    assert_eq!(his["sales"]["current"]["count"], 0);
    assert_eq!(his["receivable"], Value::Null);
    assert_eq!(his["accounts"], Value::Null);
    assert_eq!(his["serviceOrders"], Value::Null);
}
