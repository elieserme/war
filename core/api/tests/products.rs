//! Products (03 §5): the rules, the cost by permission, the lookup, the prices in bulk, the
//! main image and the gallery; and the image of a category

mod common;

use common::TestApi;
use reqwest::Method;
use serde_json::{Value, json};

const A: &str = "11222333000181";

fn token(auth: &Value) -> String {
    auth["accessToken"].as_str().unwrap().to_string()
}

fn png(w: u32, h: u32) -> Vec<u8> {
    let img = image::RgbImage::from_pixel(w, h, image::Rgb([200, 30, 30]));
    let mut out = Vec::new();
    img.write_with_encoder(image::codecs::png::PngEncoder::new(&mut out)).unwrap();
    out
}

#[tokio::test]
async fn products_with_cost_lookup_and_prices() {
    let api = TestApi::start().await;
    let maria = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(maria.as_str());
    let unit = api.get("/v1/units?code=UN", t).await.expect(200)[0]["id"].as_str().unwrap().to_string();
    let root = api.post("/v1/product-categories", json!({ "name": "Ferramentas" }), t).await.expect(201);
    let child = api.post("/v1/product-categories", json!({ "name": "Chaves", "parentId": root["id"] }), t).await.expect(201);

    let bad = api.post("/v1/products", json!({
        "sku": " ", "name": "Chave", "unitId": unit, "kind": "thing", "salePrice": -1, "ncm": "123", "origin": 9,
        "costPrice": "1234567890123.1"
    }), t).await.expect(422);
    let e = &bad["errors"];
    assert_eq!(e["sku"], json!(["não deve estar em branco"]));
    assert_eq!(e["salePrice"], json!(["deve ser maior que ou igual à 0"]));
    assert_eq!(e["ncm"], json!(["deve corresponder a \"[0-9]{8}\""]));
    assert_eq!(e["origin"], json!(["deve ser menor que ou igual à 8"]));
    assert!(e["kind"][0].as_str().unwrap().starts_with("deve corresponder a"));
    assert!(e["costPrice"][0].as_str().unwrap().starts_with("valor numérico fora do limite"));
    let gtin = api.post("/v1/products", json!({ "sku": "x", "name": "Chave", "unitId": unit, "barcode": "7891000315508" }), t).await.expect(422);
    assert_eq!(gtin["errors"]["barcode"], json!(["Código de barras (GTIN) inválido."]));
    let no_unit = api.post("/v1/products", json!({ "sku": "x", "name": "Chave", "unitId": uuid::Uuid::now_v7() }), t).await.expect(422);
    assert_eq!(no_unit["errors"]["unitId"], json!(["Unidade não encontrada."]));
    let stock = api.post("/v1/products", json!({ "sku": "x", "name": "Chave", "unitId": unit, "minStock": 5, "maxStock": 2 }), t).await.expect(422);
    assert_eq!(stock["errors"]["maxStock"], json!(["O estoque máximo deve ser maior que o mínimo."]));

    let made = api.post("/v1/products", json!({
        "sku": " ch-10 ", "name": "Chave de fenda", "unitId": unit, "categoryId": child["id"], "barcode": "7891000315507",
        "costPrice": "4.5", "salePrice": 10, "tags": ["aço"], "promoStartsAt": "2026-01-01T00:00:00-03:00", "promoEndsAt": "2026-02-01T00:00:00-03:00"
    }), t).await.expect(201);
    assert_eq!(made["sku"], "CH-10");
    assert_eq!(made["kind"], "product");
    assert_eq!(made["costPrice"], "4.5000");
    assert_eq!(made["averageCost"], "0.0000");
    assert_eq!(made["salePrice"], "10.00");
    assert_eq!(made["minStock"], "0.0000");
    assert_eq!(made["controlsStock"], true);
    assert_eq!(made["imageUrl"], Value::Null);
    assert!(made.get("imagePath").is_none());
    let id = made["id"].as_str().unwrap().to_string();
    let service = api.post("/v1/products", json!({ "kind": "service", "sku": "srv-1", "name": "Afiação", "unitId": unit, "salePrice": "25" }), t).await.expect(201);
    assert_eq!(service["controlsStock"], false);
    assert_eq!(service["costPrice"], "0.0000");
    assert_eq!(api.post("/v1/products", json!({ "sku": "CH-10", "name": "Outra", "unitId": unit }), t).await.status, 409);

    // The category filter includes the subcategories
    let in_root = api.get(&format!("/v1/products?categoryId={}", root["id"].as_str().unwrap()), t).await.expect(200);
    assert_eq!(in_root.as_array().unwrap().len(), 1);
    api.get("/v1/products?categoryId=abc", t).await.expect(400);
    assert_eq!(api.get("/v1/products?lowStock=true", t).await.expect(200).as_array().unwrap().len(), 0);

    assert_eq!(api.get("/v1/products/lookup?code=7891000315507", t).await.expect(200)["id"], id.as_str());
    assert_eq!(api.get("/v1/products/lookup?code=ch-10", t).await.expect(200)["id"], id.as_str());
    api.get("/v1/products/lookup?code=nada", t).await.expect(404);
    assert_eq!(api.get("/v1/products/lookup", t).await.expect(422)["errors"]["code"], json!(["Informe o código de barras ou o SKU."]));

    // Without products.view_cost: no cost in the answer, and a PUT keeps the stored one
    let clerk = api.post("/v1/roles", json!({ "code": "clerk", "name": "Balconista", "permissionCodes": ["products.read", "products.update"] }), t).await.expect(201);
    api.post("/v1/users/invitations", json!({ "email": "joao@loja.com", "roleIds": [clerk["id"]] }), t).await.expect(201);
    let link = api.mailed_token("invite", "joao@loja.com").await;
    let joao = token(&api.post(&format!("/v1/auth/invitations/{link}/accept"), json!({ "name": "João", "password": "senha-joao-1" }), None).await.expect(200));
    let seen = api.get(&format!("/v1/products/{id}"), Some(&joao)).await.expect(200);
    assert_eq!(seen["costPrice"], Value::Null);
    assert_eq!(seen["averageCost"], Value::Null);
    assert_eq!(seen["salePrice"], "10.00");
    let mut body = made.clone();
    body["costPrice"] = json!("99");
    body["name"] = json!("Chave de fenda 10");
    api.put(&format!("/v1/products/{id}"), body, Some(&joao)).await.expect(204);
    let now = api.get(&format!("/v1/products/{id}"), t).await.expect(200);
    assert_eq!(now["name"], "Chave de fenda 10");
    assert_eq!(now["costPrice"], "4.5000");

    // Prices in bulk: half away from zero
    let invalid = api.post("/v1/products/bulk-price", json!({ "mode": "double" }), t).await.expect(422);
    assert!(invalid["errors"]["mode"][0].as_str().unwrap().starts_with("deve corresponder a"));
    assert_eq!(invalid["errors"]["value"], json!(["não deve ser nulo"]));
    let neither = api.post("/v1/products/bulk-price", json!({ "mode": "fixed", "value": 1 }), t).await.expect(422);
    assert_eq!(neither["errors"]["productIds"], json!(["Informe productIds ou categoryId."]));
    let up = api.post("/v1/products/bulk-price", json!({ "categoryId": root["id"], "mode": "percent", "value": "10.05" }), t).await.expect(200);
    assert_eq!(up, json!({ "updated": 1 }));
    assert_eq!(api.get(&format!("/v1/products/{id}"), t).await.expect(200)["salePrice"], "11.01");
    let negative = api.post("/v1/products/bulk-price", json!({ "productIds": [id], "mode": "fixed", "value": -20 }), t).await.expect(422);
    assert_eq!(negative["errors"]["value"], json!(["O preço de CH-10 ficaria negativo."]));
}

#[tokio::test]
async fn images_and_gallery() {
    let api = TestApi::start().await;
    let maria = token(&api.sign_up("Loja A", A, "maria@loja.com").await);
    let t = Some(maria.as_str());
    let unit = api.get("/v1/units?code=UN", t).await.expect(200)[0]["id"].as_str().unwrap().to_string();
    let made = api.post("/v1/products", json!({ "sku": "a", "name": "A", "unitId": unit }), t).await.expect(201);
    let id = made["id"].as_str().unwrap().to_string();

    // The main image
    let not_multipart = api.put(&format!("/v1/products/{id}/image"), json!({}), t).await;
    assert_eq!(not_multipart.status, 415);
    let gif = api.upload(Method::PUT, &format!("/v1/products/{id}/image"), b"GIF89a....".to_vec(), &[], t).await.expect(415);
    assert_eq!(gif["detail"], "Envie uma imagem JPEG, PNG ou WebP.");
    let broken = api.upload(Method::PUT, &format!("/v1/products/{id}/image"), vec![0x89, b'P', b'N', b'G', 13, 10, 0x1A, 10, 0], &[], t).await.expect(422);
    assert_eq!(broken["errors"]["file"], json!(["Imagem inválida ou corrompida."]));
    api.upload(Method::PUT, &format!("/v1/products/{}/image", uuid::Uuid::now_v7()), png(10, 10), &[], t).await.expect(404);
    let with = api.upload(Method::PUT, &format!("/v1/products/{id}/image"), png(2000, 1000), &[], t).await.expect(200);
    let url = with["imageUrl"].as_str().unwrap();
    assert!(url.starts_with(&format!("memory://{A}/products/{id}/")) && url.contains(".jpg?ttl=3600"), "{url}");
    assert!(with["imageThumbUrl"].as_str().unwrap().contains("_thumb.jpg"));
    // A PUT of the product keeps its image
    api.put(&format!("/v1/products/{id}"), json!({ "sku": "a", "name": "A 2", "unitId": unit }), t).await.expect(204);
    assert_eq!(api.get(&format!("/v1/products/{id}"), t).await.expect(200)["imageUrl"], url);
    api.delete(&format!("/v1/products/{id}/image"), t).await.expect(204);
    assert_eq!(api.get(&format!("/v1/products/{id}"), t).await.expect(200)["imageUrl"], Value::Null);

    // The gallery
    let base = format!("/v1/products/{id}/images");
    let first = api.upload(Method::POST, &base, png(50, 50), &[("altText", " Frente ")], t).await;
    assert_eq!(first.status, 201);
    assert!(first.header("location").ends_with(&format!("{base}/{}", first.body["id"].as_str().unwrap())));
    assert_eq!(first.body["altText"], "Frente");
    assert_eq!(first.body["sortOrder"], 0);
    let second = api.upload(Method::POST, &base, png(50, 50), &[], t).await.expect(201);
    assert_eq!(second["sortOrder"], 1);
    let (a, b) = (first.body["id"].clone(), second["id"].clone());
    let missing = api.put(&format!("{base}/order"), json!({ "imageIds": [b] }), t).await.expect(422);
    assert_eq!(missing["errors"]["imageIds"], json!(["Informe todas as imagens da galeria, uma vez cada."]));
    let ordered = api.put(&format!("{base}/order"), json!({ "imageIds": [b, a] }), t).await.expect(200);
    assert_eq!(ordered[0]["id"], b);
    assert_eq!(ordered[1]["sortOrder"], 1);
    api.delete(&format!("{base}/{}", a.as_str().unwrap()), t).await.expect(204);
    api.delete(&format!("{base}/{}", a.as_str().unwrap()), t).await.expect(404);
    assert_eq!(api.get(&base, t).await.expect(200).as_array().unwrap().len(), 1);
    // The gallery goes with the product
    api.delete(&format!("/v1/products/{id}"), t).await.expect(204);
    api.get(&base, t).await.expect(404);

    // The image of a category
    let category = api.post("/v1/product-categories", json!({ "name": "Tintas" }), t).await.expect(201);
    let cid = category["id"].as_str().unwrap();
    let with = api.upload(Method::PUT, &format!("/v1/product-categories/{cid}/image"), png(20, 20), &[], t).await.expect(200);
    assert!(with["imageUrl"].as_str().unwrap().contains("/categories/"));
    let tree = api.get("/v1/product-categories/tree", t).await.expect(200);
    assert_eq!(tree[0]["data"]["imageUrl"], with["imageUrl"]);
}
