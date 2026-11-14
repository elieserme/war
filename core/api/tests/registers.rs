//! The registers (03 §5–6): normalized names, the rules, children edited with the parent,
//! the store with its default warehouse, and the default warehouse of a store.

mod common;

use common::TestApi;
use serde_json::{Value, json};

const A: &str = "11222333000181";
const B: &str = "11444777000161";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

#[tokio::test]
async fn colors_and_units() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());
    let red = api.post("/v1/colors", json!({ "name": "Vermelho", "rgb": "#f00" }), t).await.expect(201);
    assert_eq!(red["name"], "VERMELHO");
    let bad = api.post("/v1/colors", json!({ "name": " ", "rgb": "red" }), t).await.expect(422);
    assert_eq!(bad["errors"]["name"], json!(["não deve estar em branco"]));
    assert!(bad["errors"]["rgb"][0].as_str().unwrap().starts_with("deve corresponder a"));
    // A unique key: 409 without a body
    let dup = api.post("/v1/colors", json!({ "name": "vermelho" }), t).await;
    assert_eq!(dup.status, 409);
    assert_eq!(dup.body, Value::Null);
    assert_eq!(api.get("/v1/colors?name=vermelho", t).await.expect(200).as_array().unwrap().len(), 1);
    assert_eq!(api.get("/v1/colors?rgb:null=", t).await.expect(200), json!([]));

    let units = api.get("/v1/units?decimals:gte=2&sort=code", t).await.expect(200);
    let codes: Vec<&str> = units.as_array().unwrap().iter().map(|u| u["code"].as_str().unwrap()).collect();
    assert_eq!(codes, ["HR", "KG", "L", "M", "M2"]);
    let unit = api.post("/v1/units", json!({ "code": " dz ", "description": "Dúzia", "decimals": 0 }), t).await.expect(201);
    assert_eq!(unit["code"], "DZ");
    let bad = api.post("/v1/units", json!({ "code": "CT", "description": "Cento", "decimals": 5 }), t).await.expect(422);
    assert_eq!(bad["errors"]["decimals"], json!(["deve ser menor que ou igual à 4"]));
    api.get("/v1/units?decimals=x", t).await.expect(400);
    assert_eq!(api.get("/v1/units?q=duzia", t).await.expect(200)[0]["code"], "DZ");
}

#[tokio::test]
async fn brands_edit_their_models() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());
    let bad = api.post("/v1/brands", json!({ "name": "Fiat", "models": [{ "name": "Uno" }, { "name": "" }] }), t).await.expect(422);
    assert_eq!(bad["errors"]["models[1].name"], json!(["não deve estar em branco"]));
    let brand = api.post("/v1/brands", json!({ "name": "Fiat", "models": [{ "name": "Uno" }, { "name": "Palio" }] }), t).await.expect(201);
    let id = brand["id"].as_str().unwrap().to_string();
    let models = brand["models"].as_array().unwrap();
    assert_eq!(models.len(), 2);
    let (uno, palio) = (models[0]["id"].clone(), models[1]["id"].clone());
    assert_eq!(models[0]["name"], "UNO");

    // Renames one, drops one, adds one; the new one may take the name of the one that left
    api.put(&format!("/v1/brands/{id}"), json!({ "name": "Fiat", "models": [
        { "id": uno, "name": "Uno Mille" }, { "name": "Palio" }
    ] }), t).await.expect(204);
    let now = api.get(&format!("/v1/brands/{id}"), t).await.expect(200);
    let names: Vec<&str> = now["models"].as_array().unwrap().iter().map(|m| m["name"].as_str().unwrap()).collect();
    assert_eq!(names, ["UNO MILLE", "PALIO"]);
    assert_eq!(now["models"][0]["id"], uno);
    assert_ne!(now["models"][1]["id"], palio);
    // The same again changes nothing: no revision
    api.put(&format!("/v1/brands/{id}"), json!({ "name": "fiat", "models": now["models"] }), t).await.expect(204);
    let history = api.get(&format!("/v1/brands/{id}/revisions"), t).await.expect(200);
    assert_eq!(history.as_array().unwrap().len(), 2);
    assert_eq!(history[1]["data"]["models"][0]["name"], "UNO MILLE");

    // Deleted with its models, restored with them and their ids
    api.delete(&format!("/v1/brands/{id}"), t).await.expect(204);
    assert_eq!(api.get("/v1/brands/trash", t).await.expect(200)[0]["data"]["models"].as_array().unwrap().len(), 2);
    let back = api.post(&format!("/v1/brands/{id}/restore"), json!({}), t).await.expect(200);
    assert_eq!(back["models"], now["models"]);
}

#[tokio::test]
async fn stores_and_their_warehouses() {
    let api = TestApi::start().await;
    let a = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(a.as_str());
    let b = token(&api.sign_up("Loja B", B, "joao@loja.com").await);
    let head = api.get("/v1/stores", t).await.expect(200);
    assert_eq!(head[0]["name"], "MATRIZ");
    assert_eq!(head[0]["cnpj"], A);

    let bad = api.post("/v1/stores", json!({ "name": "Filial", "cnpj": "11.222.333/0001-82" }), t).await.expect(422);
    assert_eq!(bad["errors"]["cnpj"], json!(["CNPJ inválido."]));
    let branch = api.post("/v1/stores", json!({ "name": "Filial", "cnpj": "11.444.777/0001-61" }), t).await.expect(201);
    assert_eq!(branch["cnpj"], B);
    let store = branch["id"].as_str().unwrap().to_string();
    // Its default warehouse came with it
    let houses = api.get(&format!("/v1/warehouses?storeId={store}"), t).await.expect(200);
    assert_eq!(houses[0]["code"], "D02");
    assert_eq!(houses[0]["isDefault"], true);
    let first = houses[0]["id"].as_str().unwrap().to_string();

    // A new default replaces the previous one of the store
    let second = api.post("/v1/warehouses", json!({ "storeId": store, "code": "d03", "name": "Fundos", "isDefault": true }), t).await.expect(201);
    assert_eq!(second["code"], "D03");
    let old = api.get(&format!("/v1/warehouses/{first}"), t).await.expect(200);
    assert_eq!(old["isDefault"], false);
    assert_eq!(api.get(&format!("/v1/warehouses/{first}/revisions"), t).await.expect(200)[1]["type"], "update");
    let second_id = second["id"].as_str().unwrap();
    let keep = api.put(&format!("/v1/warehouses/{second_id}"), json!({ "storeId": store, "code": "D03", "name": "Fundos", "isDefault": false }), t).await.expect(422);
    assert!(keep["errors"]["isDefault"].is_array());
    assert_eq!(api.delete(&format!("/v1/warehouses/{second_id}"), t).await.expect(409)["code"], "default_warehouse");
    // A store of another company is not found
    let other = api.get("/v1/stores", Some(&b)).await.expect(200)[0]["id"].clone();
    let foreign = api.post("/v1/warehouses", json!({ "storeId": other, "code": "X1", "name": "X" }), t).await.expect(422);
    assert_eq!(foreign["errors"]["storeId"], json!(["Loja não encontrada."]));

    // The store goes with its warehouses
    api.delete(&format!("/v1/stores/{store}"), t).await.expect(204);
    assert_eq!(api.get(&format!("/v1/warehouses?storeId={store}"), t).await.expect(200), json!([]));
    assert_eq!(api.get("/v1/warehouses/trash", t).await.header("x-total-count"), "2");
}
