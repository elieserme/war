// Categories and products (04 §5)

use decisao::entities::company::product;
use reqwest::Method;
use sea_orm::sea_query::Expr;
use sea_orm::{ColumnTrait, EntityTrait, QueryFilter};
use serde_json::{Value, json};

use crate::support::*;

async fn product(api: &Api, session: &Session, sku: &str, price: Value) -> Value {
    json!({"sku": sku, "name": format!("Produto {sku}"), "unitId": api.unit_id(session, "UN").await, "salePrice": price})
}

fn upload(form: &str) -> Body {
    Body::Form(file_form(png(), form, "image/png"))
}

#[tokio::test]
async fn categories_form_a_tree_of_three_levels() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let parts = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Peças e Acessórios"}),
        )
        .await;
    assert_eq!(
        s(
            &api.get(&format!("/v1/product-categories/{parts}"), o)
                .await
                .expect(200),
            "slug"
        ),
        "pecas-e-acessorios"
    );
    let engine = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Motor", "parentId": parts}),
        )
        .await;
    let filters = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Filtros", "parentId": engine}),
        )
        .await;
    let body = api
        .post(
            "/v1/product-categories",
            json!({"name": "Óleo", "parentId": filters}),
            o,
        )
        .await
        .problem(422, "validation_error");
    assert_eq!(s(&body, "errors.parentId[0]"), "Máximo de 3 níveis.");
    // A category is never under itself or one of its children
    api.put(
        &format!("/v1/product-categories/{parts}"),
        json!({"name": "Peças e Acessórios", "parentId": filters}),
        o,
    )
    .await
    .invalid("parentId");
    api.post(
        "/v1/product-categories",
        json!({"name": "X", "parentId": uuid_v7()}),
        o,
    )
    .await
    .invalid("parentId");
    api.post(
        "/v1/product-categories",
        json!({"name": "X", "slug": "Com Espaço"}),
        o,
    )
    .await
    .invalid("slug");
    let tree = api.get("/v1/product-categories/tree", o).await.expect(200);
    assert_eq!(all(&tree, "data.name"), ["Peças e Acessórios"]);
    assert_eq!(s(&tree, "[0].children[0].children[0].data.name"), "Filtros");
    assert_eq!(
        all(
            &api.get(&format!("/v1/product-categories?parentId={parts}"), o)
                .await
                .expect(200),
            "name"
        ),
        ["Motor"]
    );
    // A category with children cannot be deleted
    api.delete(&format!("/v1/product-categories/{parts}"), o)
        .await
        .expect(409);
    // Its image
    let token = Some(owner.access.as_str());
    let category = api
        .send(
            Method::PUT,
            &format!("/v1/product-categories/{filters}/image"),
            upload("c.png"),
            token,
            &[],
        )
        .await
        .expect(200);
    assert!(
        s(&category, "imageUrl").contains(&format!("{}/categories/{filters}/", owner.company_id))
    );
    assert!(category.get("imagePath").is_none());
    // A PUT keeps the image
    api.put(
        &format!("/v1/product-categories/{filters}"),
        json!({"name": "Filtros de óleo", "parentId": engine}),
        o,
    )
    .await
    .expect(204);
    let category = api
        .get(&format!("/v1/product-categories/{filters}"), o)
        .await
        .expect(200);
    assert!(category["imageUrl"].is_string());
    // A blank slug comes from the name again
    assert_eq!(s(&category, "slug"), "filtros-de-oleo");
    api.delete(&format!("/v1/product-categories/{filters}/image"), o)
        .await
        .expect(204);
    assert!(
        api.get(&format!("/v1/product-categories/{filters}"), o)
            .await
            .expect(200)["imageUrl"]
            .is_null()
    );
    api.send(
        Method::PUT,
        &format!("/v1/product-categories/{}/image", uuid_v7()),
        upload("c.png"),
        token,
        &[],
    )
    .await
    .problem(404, "not_found");
}

#[tokio::test]
async fn products_are_searched_and_looked_up() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let parts = api
        .create(&owner, "/v1/product-categories", json!({"name": "Peças"}))
        .await;
    let filters = api
        .create(
            &owner,
            "/v1/product-categories",
            json!({"name": "Filtros", "parentId": parts}),
        )
        .await;
    let mut oil = product(&api, &owner, "oleo-5w30", json!("49.90")).await;
    oil["barcode"] = json!("7891000315507");
    oil["categoryId"] = json!(filters);
    let oil = api.create(&owner, "/v1/products", oil).await;
    let filter = api
        .create(
            &owner,
            "/v1/products",
            product(&api, &owner, "FILTRO-1", json!("19.90")).await,
        )
        .await;
    let mut service = product(&api, &owner, "TROCA", json!("80.00")).await;
    service["kind"] = json!("service");
    let service = api.create(&owner, "/v1/products", service).await;
    let created = api.get(&format!("/v1/products/{oil}"), o).await.expect(200);
    assert_eq!(s(&created, "sku"), "OLEO-5W30");
    assert_eq!(s(&created, "salePrice"), "49.90");
    assert_eq!(s(&created, "costPrice"), "0.0000");
    assert_eq!(created["tags"], json!([]));
    assert_eq!(
        api.get(&format!("/v1/products/{service}"), o)
            .await
            .expect(200)["controlsStock"],
        json!(false)
    );
    assert_eq!(
        s(
            &api.get("/v1/products/lookup?code=7891000315507", o)
                .await
                .expect(200),
            "id"
        ),
        oil
    );
    assert_eq!(
        s(
            &api.get("/v1/products/lookup?code=filtro-1", o)
                .await
                .expect(200),
            "id"
        ),
        filter
    );
    api.get("/v1/products/lookup?code=000", o).await.expect(404);
    api.get("/v1/products/lookup", o).await.invalid("code");
    assert_eq!(
        all(&api.get("/v1/products?q=OLEO", o).await.expect(200), "id"),
        [oil.as_str()]
    );
    assert_eq!(
        all(
            &api.get("/v1/products?kind=service", o).await.expect(200),
            "id"
        ),
        [service.as_str()]
    );
    // categoryId includes the subcategories
    assert_eq!(
        all(
            &api.get(&format!("/v1/products?categoryId={parts}"), o)
                .await
                .expect(200),
            "id"
        ),
        [oil.as_str()]
    );
    api.get("/v1/products?categoryId=abc", o)
        .await
        .problem(400, "bad_request");
    assert_eq!(
        all(
            &api.get("/v1/products?salePrice:gte=20&sort=salePrice", o)
                .await
                .expect(200),
            "id"
        ),
        [oil.clone(), service]
    );
    assert_eq!(
        all(
            &api.get("/v1/products?salePrice:lt=20", o).await.expect(200),
            "id"
        ),
        [filter]
    );
    // The unit and the category are in use
    api.delete(&format!("/v1/units/{}", api.unit_id(&owner, "UN").await), o)
        .await
        .expect(409);
    api.delete(&format!("/v1/product-categories/{filters}"), o)
        .await
        .expect(409);
}

#[tokio::test]
async fn products_are_validated() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["barcode"] = json!("7891000315508");
    api.post("/v1/products", body, o).await.invalid("barcode");
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["unitId"] = json!(uuid_v7());
    api.post("/v1/products", body, o).await.invalid("unitId");
    api.post(
        "/v1/products",
        product(&api, &owner, "P1", json!("-1")).await,
        o,
    )
    .await
    .invalid("salePrice");
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["ncm"] = json!("123");
    api.post("/v1/products", body, o).await.invalid("ncm");
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["tags"] = json!(["ok", " "]);
    api.post("/v1/products", body, o)
        .await
        .invalid("tags[1].<list element>");
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["minStock"] = json!("5");
    body["maxStock"] = json!("2");
    api.post("/v1/products", body, o).await.invalid("maxStock");
    api.create(
        &owner,
        "/v1/products",
        product(&api, &owner, "P1", json!("10")).await,
    )
    .await;
    api.post(
        "/v1/products",
        product(&api, &owner, "p1", json!("12")).await,
        o,
    )
    .await
    .expect(409);
}

#[tokio::test]
async fn the_cost_is_only_for_who_may_see_it() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let o = Some(&owner);
    let mut body = product(&api, &owner, "P1", json!("10")).await;
    body["costPrice"] = json!("6.1234");
    let id = api.create(&owner, "/v1/products", body.clone()).await;
    let found = api.get(&format!("/v1/products/{id}"), o).await.expect(200);
    assert_eq!(s(&found, "costPrice"), "6.1234");
    assert_eq!(s(&found, "averageCost"), "0.0000");
    let found = api
        .get(&format!("/v1/products/{id}"), Some(&seller))
        .await
        .expect(200);
    assert!(found["costPrice"].is_null());
    assert!(found["averageCost"].is_null());
    assert!(api.get("/v1/products", Some(&seller)).await.expect(200)[0]["costPrice"].is_null());
    // averageCost is kept by the stock
    body["averageCost"] = json!("99");
    body["salePrice"] = json!("11");
    api.put(&format!("/v1/products/{id}"), body.clone(), o)
        .await
        .expect(204);
    let found = api.get(&format!("/v1/products/{id}"), o).await.expect(200);
    assert_eq!(s(&found, "averageCost"), "0.0000");
    assert_eq!(s(&found, "salePrice"), "11.00");
    // A null cost keeps the stored one
    body["costPrice"] = Value::Null;
    api.put(&format!("/v1/products/{id}"), body, o)
        .await
        .expect(204);
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{id}"), o).await.expect(200),
            "costPrice"
        ),
        "6.1234"
    );
}

#[tokio::test]
async fn prices_change_in_bulk() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let a = api
        .create(
            &owner,
            "/v1/products",
            product(&api, &owner, "A", json!("10.00")).await,
        )
        .await;
    let b = api
        .create(
            &owner,
            "/v1/products",
            product(&api, &owner, "B", json!("19.99")).await,
        )
        .await;
    let c = api
        .create(
            &owner,
            "/v1/products",
            product(&api, &owner, "C", json!("5.00")).await,
        )
        .await;
    let reply = api
        .post(
            "/v1/products/bulk-price",
            json!({"productIds": [a, b], "mode": "percent", "value": "10"}),
            o,
        )
        .await;
    assert_eq!(reply.expect(200), json!({"updated": 2}));
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{a}"), o).await.expect(200),
            "salePrice"
        ),
        "11.00"
    );
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{b}"), o).await.expect(200),
            "salePrice"
        ),
        "21.99"
    );
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{c}"), o).await.expect(200),
            "salePrice"
        ),
        "5.00"
    );
    api.post(
        "/v1/products/bulk-price",
        json!({"productIds": [c], "mode": "fixed", "value": "-6"}),
        o,
    )
    .await
    .invalid("value");
    api.post(
        "/v1/products/bulk-price",
        json!({"mode": "fixed", "value": "1"}),
        o,
    )
    .await
    .invalid("productIds");
    api.post(
        "/v1/products/bulk-price",
        json!({"productIds": [c], "mode": "x", "value": "1"}),
        o,
    )
    .await
    .invalid("mode");
    // By category, with its subcategories
    let parts = api
        .create(&owner, "/v1/product-categories", json!({"name": "Peças"}))
        .await;
    let mut body = product(&api, &owner, "D", json!("1.00")).await;
    body["categoryId"] = json!(parts);
    let d = api.create(&owner, "/v1/products", body).await;
    api.post(
        "/v1/products/bulk-price",
        json!({"categoryId": parts, "mode": "fixed", "value": 0.5}),
        o,
    )
    .await
    .expect(200);
    assert_eq!(
        s(
            &api.get(&format!("/v1/products/{d}"), o).await.expect(200),
            "salePrice"
        ),
        "1.50"
    );
    assert_eq!(
        all(
            &api.get(&format!("/v1/products/{d}/revisions"), o)
                .await
                .expect(200),
            "type"
        ),
        ["create", "update"]
    );
}

#[tokio::test]
async fn products_have_an_image_and_a_gallery() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let token = Some(owner.access.as_str());
    let id = api
        .create(
            &owner,
            "/v1/products",
            product(&api, &owner, "P1", json!("10")).await,
        )
        .await;
    let image = api
        .send(
            Method::PUT,
            &format!("/v1/products/{id}/image"),
            upload("p.png"),
            token,
            &[],
        )
        .await
        .expect(200);
    assert!(image["imageUrl"].is_string());
    assert!(image["imageThumbUrl"].is_string());
    let first = api
        .send(
            Method::POST,
            &format!("/v1/products/{id}/images"),
            upload("1.png"),
            token,
            &[],
        )
        .await;
    let first = first.expect(201);
    assert_eq!(first["sortOrder"], json!(0));
    assert!(first["url"].is_string());
    let form = file_form(png(), "2.png", "image/png").text("altText", "Lateral");
    let second = api
        .send(
            Method::POST,
            &format!("/v1/products/{id}/images"),
            Body::Form(form),
            token,
            &[],
        )
        .await
        .expect(201);
    assert_eq!(second["sortOrder"], json!(1));
    assert_eq!(s(&second, "altText"), "Lateral");
    let (first, second) = (s(&first, "id"), s(&second, "id"));
    let order = api
        .put(
            &format!("/v1/products/{id}/images/order"),
            json!({"imageIds": [second, first]}),
            o,
        )
        .await
        .expect(200);
    assert_eq!(all(&order, "id"), [second.clone(), first.clone()]);
    api.put(
        &format!("/v1/products/{id}/images/order"),
        json!({"imageIds": [second]}),
        o,
    )
    .await
    .invalid("imageIds");
    api.delete(&format!("/v1/products/{id}/images/{second}"), o)
        .await
        .expect(204);
    api.delete(&format!("/v1/products/{id}/images/{second}"), o)
        .await
        .expect(404);
    assert_eq!(
        all(
            &api.get(&format!("/v1/products/{id}/images"), o)
                .await
                .expect(200),
            "id"
        ),
        [first]
    );
    // The gallery goes with the product; the main image comes back with a restore
    api.delete(&format!("/v1/products/{id}"), o)
        .await
        .expect(204);
    assert!(
        api.post(&format!("/v1/products/{id}/restore"), json!(null), o)
            .await
            .expect(200)["imageUrl"]
            .is_string()
    );
    assert_eq!(
        api.get(&format!("/v1/products/{id}/images"), o)
            .await
            .expect(200),
        json!([])
    );
    api.get(&format!("/v1/products/{}/images", uuid_v7()), o)
        .await
        .problem(404, "not_found");
}

#[tokio::test]
async fn a_product_of_another_company_is_never_referenced() {
    let api = Api::start().await;
    let a = api.signup("Loja A").await;
    let b = api.signup("Loja B").await;
    let category = api
        .create(
            &a,
            "/v1/product-categories",
            json!({"name": "Categoria de A"}),
        )
        .await;
    let product_b = api
        .create(
            &b,
            "/v1/products",
            product(&api, &b, "B1", json!("1")).await,
        )
        .await;
    let mut body = api
        .get(&format!("/v1/products/{product_b}"), Some(&b))
        .await
        .expect(200);
    body["categoryId"] = json!(category);
    api.put(&format!("/v1/products/{product_b}"), body, Some(&b))
        .await
        .invalid("categoryId");
    // Past the API too: the schema of B has no category of A
    let tx = api.in_company(&b.company_id).await;
    let error = product::Entity::update_many()
        .col_expr(
            product::Column::CategoryId,
            Expr::val(uuid::Uuid::parse_str(&category).unwrap()),
        )
        .filter(product::Column::Id.eq(uuid::Uuid::parse_str(&product_b).unwrap()))
        .exec(&tx)
        .await
        .unwrap_err();
    assert!(
        matches!(
            error.sql_err(),
            Some(sea_orm::SqlErr::ForeignKeyConstraintViolation(_))
        ),
        "{error}"
    );
}
