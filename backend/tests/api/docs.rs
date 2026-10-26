// The OpenAPI document and the Scalar page, and the health checks

use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn the_document_has_the_routes_and_their_schemas() {
    let api = Api::start().await;
    let doc = api.get("/openapi/v1.json", None).await.expect(200);
    assert_eq!(doc["servers"], json!([{"url": "/"}]));
    for path in [
        "/v1/auth/signin",
        "/v1/colors",
        "/v1/colors/{id}",
        "/v1/brands/{id}/revisions",
        "/v1/users/{id}",
        "/v1/permissions",
        "/v1/product-categories/tree",
        "/v1/products/{id}/images/order",
        "/v1/partners/lookup",
        "/v1/stock/balances",
        "/v1/stock/movements/{id}/reverse",
        "/v1/stock/transfers/{id}/complete",
        "/v1/inventory-counts/{id}/items",
        "/v1/financial-accounts/{id}/statement",
        "/v1/financial-titles/{id}",
        "/v1/financial-installments/settle-batch",
        "/v1/financial-transactions/{id}/reverse",
        "/v1/financial-transfers",
        "/v1/purchase-orders/{id}/receive",
        "/v1/purchase-receipts/{id}/confirm",
        "/v1/sales-orders/{id}/complete",
        "/v1/sales-orders/calculate",
        "/v1/cash-sessions/{id}/close",
        "/v1/cash-sessions/current",
        "/v1/service-orders/{id}/deliver",
        "/v1/service-orders/board",
        "/v1/partners/{id}/summary",
        "/v1/reports/{id}",
        "/v1/dashboard/summary",
    ] {
        assert!(doc["paths"][path].is_object(), "no {path}");
    }
    assert_eq!(
        doc["paths"]["/v1/auth/signin"]["post"]["security"],
        json!([])
    );
    assert!(doc["components"]["schemas"]["Brand"]["properties"]["models"].is_object());
    assert_eq!(
        doc["components"]["schemas"]["FinancialTitle"]["properties"]["paymentTermId"]["writeOnly"],
        json!(true)
    );
    assert!(doc["components"]["schemas"]["AuthResponse"]["properties"]["accessToken"].is_object());
    assert!(
        doc["components"]["schemas"]["SignInRequest"]["properties"]["tenantId"]["description"]
            .is_string()
    );
    // Every reference points at a schema of the document
    let text = doc.to_string();
    for reference in text.split("\"#/components/schemas/").skip(1) {
        let name = &reference[..reference.find('"').unwrap()];
        assert!(
            doc["components"]["schemas"][name].is_object(),
            "no schema {name}"
        );
    }
    let page = api.get("/docs", None).await;
    assert_eq!(page.status, 200);
    assert!(page.text.contains("/openapi/v1.json"));
}

#[tokio::test]
async fn health() {
    let api = Api::start().await;
    assert_eq!(
        api.get("/q/health/live", None).await.expect(200),
        json!({"status": "UP", "checks": []})
    );
    let ready = api.get("/q/health/ready", None).await.expect(200);
    assert_eq!(ready["status"], json!("UP"));
    assert_eq!(
        ready["checks"][0]["name"],
        json!("Database connections health check")
    );
}
