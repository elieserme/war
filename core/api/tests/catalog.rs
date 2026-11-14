//! Product categories (a tree of 3 levels), payment methods and payment terms (03 §5, §8)

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn categories_are_a_tree_of_three_levels() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());
    let root = api.post("/v1/product-categories", json!({ "name": "Peças e Acessórios" }), t).await.expect(201);
    assert_eq!(root["slug"], "pecas-e-acessorios");
    assert_eq!(root["imageUrl"], Value::Null);
    let r = root["id"].as_str().unwrap().to_string();
    let bad = api.post("/v1/product-categories", json!({ "name": "X", "slug": "Não Pode" }), t).await.expect(422);
    assert_eq!(bad["errors"]["slug"], json!(["Use letras minúsculas, números e hífens."]));
    let missing = api.post("/v1/product-categories", json!({ "name": "X", "parentId": uuid::Uuid::now_v7() }), t).await.expect(422);
    assert_eq!(missing["errors"]["parentId"], json!(["Categoria pai não encontrada."]));
    let child = api.post("/v1/product-categories", json!({ "name": "Motor", "parentId": r, "sortOrder": 2 }), t).await.expect(201);
    let c = child["id"].as_str().unwrap().to_string();
    let other = api.post("/v1/product-categories", json!({ "name": "Freios", "parentId": r, "sortOrder": 1 }), t).await.expect(201);
    let grand = api.post("/v1/product-categories", json!({ "name": "Pistões", "parentId": c }), t).await.expect(201);
    let deep = api.post("/v1/product-categories", json!({ "name": "Anéis", "parentId": grand["id"] }), t).await.expect(422);
    assert_eq!(deep["errors"]["parentId"], json!(["Máximo de 3 níveis."]));
    let own = api.put(&format!("/v1/product-categories/{r}"), json!({ "name": "Peças", "parentId": r }), t).await.expect(422);
    assert_eq!(own["errors"]["parentId"], json!(["A categoria não pode ficar abaixo dela mesma."]));
    // Moving a subtree counts its levels
    let moved = api.put(&format!("/v1/product-categories/{c}"), json!({ "name": "Motor", "parentId": other["id"] }), t).await.expect(422);
    assert_eq!(moved["errors"]["parentId"], json!(["Máximo de 2 níveis."]));

    let tree = api.get("/v1/product-categories/tree", t).await.expect(200);
    assert_eq!(tree.as_array().unwrap().len(), 1);
    let names: Vec<&str> = tree[0]["children"].as_array().unwrap().iter().map(|n| n["data"]["name"].as_str().unwrap()).collect();
    assert_eq!(names, ["Freios", "Motor"]);
    assert_eq!(tree[0]["children"][1]["children"][0]["data"]["name"], "Pistões");
    assert_eq!(api.get(&format!("/v1/product-categories?parentId={r}&sort=sortOrder"), t).await.expect(200)[0]["name"], "Freios");
    assert_eq!(api.get("/v1/product-categories?q=pistoes", t).await.expect(200).as_array().unwrap().len(), 1);
    // A category with subcategories is kept by its key: 409 without a body
    let kept = api.delete(&format!("/v1/product-categories/{r}"), t).await;
    assert_eq!((kept.status, kept.body), (409, Value::Null));
}

#[tokio::test]
async fn payment_methods_and_terms() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());
    let methods = api.get("/v1/payment-methods?sort=sortOrder", t).await;
    assert_eq!(methods.header("x-total-count"), "7");
    assert_eq!(methods.body[0]["name"], "Dinheiro");
    assert_eq!(methods.body[0]["feePercent"], "0.0000");
    assert_eq!(methods.body[0]["allowsChange"], true);
    assert!(methods.body[0]["financialAccountId"].is_string());

    let made = api.post("/v1/payment-methods", json!({ "name": "Vale", "kind": "voucher", "feePercent": "2.5" }), t).await.expect(201);
    assert_eq!(made["feePercent"], "2.5000");
    assert_eq!(made["maxInstallments"], 1);
    let bad = api.post("/v1/payment-methods", json!({ "name": "X", "kind": "gold", "feePercent": 101, "maxInstallments": 0 }), t).await.expect(422);
    assert!(bad["errors"]["kind"][0].as_str().unwrap().starts_with("deve corresponder a"));
    assert_eq!(bad["errors"]["feePercent"], json!(["deve ser menor que ou igual à 100"]));
    assert_eq!(bad["errors"]["maxInstallments"], json!(["deve ser maior que ou igual à 1"]));
    let digits = api.post("/v1/payment-methods", json!({ "name": "X", "kind": "pix", "feePercent": "1.23456" }), t).await.expect(422);
    assert_eq!(digits["errors"]["feePercent"], json!(["valor numérico fora do limite (<3 dígitos>.<4 dígitos> esperados)"]));
    let account = api.post("/v1/payment-methods", json!({ "name": "X", "kind": "pix", "financialAccountId": uuid::Uuid::now_v7() }), t).await.expect(422);
    assert_eq!(account["errors"]["financialAccountId"], json!(["Conta financeira não encontrada."]));
    assert_eq!(api.get("/v1/payment-methods?feePercent:gt=1", t).await.expect(200).as_array().unwrap().len(), 1);

    let terms = api.get("/v1/payment-terms?name=30/60/90", t).await.expect(200);
    assert_eq!(terms[0]["installments"][0], json!({ "days": 30, "percent": "33.3334" }));
    let sum = api.post("/v1/payment-terms", json!({ "name": "X", "installments": [{ "days": 30, "percent": 40 }, { "days": 60, "percent": "50" }] }), t).await.expect(422);
    assert_eq!(sum["errors"]["installments"], json!(["A soma dos percentuais deve ser 100 (hoje 90)."]));
    let order = api.post("/v1/payment-terms", json!({ "name": "X", "installments": [{ "days": 60, "percent": 50 }, { "days": 30, "percent": 50 }] }), t).await.expect(422);
    assert_eq!(order["errors"]["installments[1].days"], json!(["Os prazos devem ser crescentes."]));
    let rules = api.post("/v1/payment-terms", json!({ "name": "X", "installments": [{ "days": 30 }] }), t).await.expect(422);
    assert_eq!(rules["errors"]["installments[0].percent"], json!(["não deve ser nulo"]));
    let empty = api.post("/v1/payment-terms", json!({ "name": "X", "installments": [] }), t).await.expect(422);
    assert_eq!(empty["errors"]["installments"], json!(["não deve estar vazio"]));
    let made = api.post("/v1/payment-terms", json!({ "name": "28/56", "installments": [{ "days": "28", "percent": 50 }, { "days": 56, "percent": "50.00" }] }), t).await.expect(201);
    assert_eq!(made["installments"], json!([{ "days": 28, "percent": "50" }, { "days": 56, "percent": "50.00" }]));
}
