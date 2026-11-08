//! Partners (03 §4): customers and suppliers with their documents, addresses and contacts,
//! the lookup by document and the summary

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn partners_with_addresses_and_contacts() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());

    let bad = api.post("/v1/partners", json!({
        "personType": "person", "name": "Ana", "email": "nope", "birthDate": "2999-01-01", "creditLimit": -1,
        "tags": ["vip", " "],
        "addresses": [{ "street": "Rua A", "city": "SP", "state": "XX", "zipCode": "123" }],
        "contacts": [{ "name": "" }]
    }), t).await.expect(422);
    let e = &bad["errors"];
    assert!(e["personType"][0].as_str().unwrap().starts_with("deve corresponder a"));
    assert_eq!(e["email"], json!(["deve ser um endereço de e-mail bem formado"]));
    assert_eq!(e["birthDate"], json!(["deve ser uma data passada"]));
    assert_eq!(e["creditLimit"], json!(["deve ser maior que ou igual à 0"]));
    assert_eq!(e["tags[1].<list element>"], json!(["não deve estar em branco"]));
    assert_eq!(e["addresses[0].state"], json!(["UF inválida."]));
    assert_eq!(e["addresses[0].zipCode"], json!(["CEP deve ter 8 dígitos."]));
    assert_eq!(e["contacts[0].name"], json!(["não deve estar em branco"]));

    let cpf = api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "document": "529.982.247-24" }), t).await.expect(422);
    assert_eq!(cpf["errors"]["document"], json!(["CPF inválido."]));
    let neither = api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "isCustomer": false }), t).await.expect(422);
    assert_eq!(neither["errors"]["isCustomer"], json!(["O parceiro deve ser cliente, fornecedor ou ambos."]));
    let two = api.post("/v1/partners", json!({ "personType": "individual", "name": "Ana", "addresses": [
        { "street": "A", "city": "SP", "state": "SP", "isDefault": true }, { "street": "B", "city": "SP", "state": "SP", "isDefault": true }
    ] }), t).await.expect(422);
    assert_eq!(two["errors"]["addresses"], json!(["Só um endereço pode ser o padrão."]));

    let made = api.post("/v1/partners", json!({
        "personType": "individual", "name": "Ana Souza", "document": "529.982.247-25", "email": " Ana@X.com ",
        "creditLimit": "1500.5", "tags": ["vip"],
        "addresses": [
            { "kind": "shipping", "street": "Rua B", "city": "Campinas", "state": "sp", "zipCode": "13010-000" },
            { "street": "Rua A", "number": "10", "city": "São Paulo", "state": "SP", "isDefault": true }
        ],
        "contacts": [{ "name": "João", "role": "Marido", "email": "JOAO@x.com" }]
    }), t).await.expect(201);
    assert_eq!(made["document"], "52998224725");
    assert_eq!(made["email"], "ana@x.com");
    assert_eq!(made["ieIndicator"], "non_contributor");
    assert_eq!(made["creditLimit"], "1500.50");
    assert_eq!(made["isCustomer"], true);
    // The default address first
    assert_eq!(made["addresses"][0]["street"], "Rua A");
    assert_eq!(made["addresses"][0]["kind"], "main");
    assert_eq!(made["addresses"][0]["country"], "BR");
    assert_eq!(made["addresses"][1]["state"], "SP");
    assert_eq!(made["addresses"][1]["zipCode"], "13010000");
    assert_eq!(made["contacts"][0]["email"], "joao@x.com");
    let id = made["id"].as_str().unwrap();

    let dup = api.post("/v1/partners", json!({ "personType": "individual", "name": "Outra", "document": "52998224725" }), t).await;
    assert_eq!(dup.status, 409);
    assert_eq!(api.get("/v1/partners/lookup?document=529.982.247-25", t).await.expect(200)["id"], id);
    api.get("/v1/partners/lookup?document=11111111111", t).await.expect(404);
    assert_eq!(api.get("/v1/partners/lookup", t).await.expect(422)["errors"]["document"], json!(["Informe o documento."]));
    assert_eq!(api.get("/v1/partners?q=souza&isCustomer=true", t).await.expect(200).as_array().unwrap().len(), 1);

    let summary = api.get(&format!("/v1/partners/{id}/summary"), t).await.expect(200);
    assert_eq!(summary["totalSold"], "0.00");
    assert_eq!(summary["salesCount"], 0);
    assert_eq!(summary["lastSaleAt"], Value::Null);
    api.get(&format!("/v1/partners/{}/summary", uuid::Uuid::now_v7()), t).await.expect(404);

    // A PUT edits the children by id
    let mut body = made.clone();
    body["contacts"] = json!([{ "name": "Carlos" }]);
    body["addresses"].as_array_mut().unwrap().truncate(1);
    api.put(&format!("/v1/partners/{id}"), body, t).await.expect(204);
    let now = api.get(&format!("/v1/partners/{id}"), t).await.expect(200);
    assert_eq!(now["addresses"].as_array().unwrap().len(), 1);
    assert_eq!(now["addresses"][0]["id"], made["addresses"][0]["id"]);
    assert_eq!(now["contacts"][0]["name"], "Carlos");
}
