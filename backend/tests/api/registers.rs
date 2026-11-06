// The registers of phase 1a (04 §5, §6) and the seed of a new company (02 §11)

use decisao::entities::company::{
    document_sequence, financial_account, financial_category, payment_method, payment_term, role,
};
use sea_orm::{ColumnTrait, EntityTrait, QueryFilter};
use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn the_signup_seeds_the_company() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let units = api.get("/v1/units?sort=code&size=50", o).await.expect(200);
    assert_eq!(
        all(&units, "code"),
        [
            "CX", "G", "HR", "KG", "L", "M", "M2", "ML", "PAR", "PC", "UN"
        ]
    );
    assert_eq!(find(&units, "code", "KG")["decimals"], json!(3));
    let stores = api.get("/v1/stores", o).await.expect(200);
    assert_eq!(all(&stores, "name"), ["MATRIZ"]);
    assert_eq!(s(&stores, "[0].cnpj"), owner.company_id);
    let warehouses = api.get("/v1/warehouses", o).await.expect(200);
    assert_eq!(all(&warehouses, "code"), ["D01"]);
    assert_eq!(warehouses[0]["isDefault"], json!(true));
    assert_eq!(s(&warehouses, "[0].storeId"), s(&stores, "[0].id"));
    // Each company in its own schema
    let company = &owner.company_id;
    assert_eq!(
        api.count_in(company, payment_method::Entity::find()).await,
        7
    );
    assert_eq!(api.count_in(company, payment_term::Entity::find()).await, 4);
    assert_eq!(
        api.count_in(company, financial_account::Entity::find())
            .await,
        3
    );
    assert_eq!(
        api.count_in(company, financial_category::Entity::find())
            .await,
        19
    );
    assert_eq!(
        api.count_in(company, document_sequence::Entity::find())
            .await,
        8
    );
    assert_eq!(
        api.count_in(
            company,
            role::Entity::find().filter(role::Column::IsSystem.eq(true))
        )
        .await,
        7
    );
    let tx = api.in_company(company).await;
    let method = payment_method::Entity::find()
        .filter(payment_method::Column::Kind.eq("cash"))
        .filter(payment_method::Column::AllowsChange.eq(true))
        .one(&tx)
        .await
        .unwrap()
        .unwrap();
    let cash = financial_account::Entity::find_by_id(method.financial_account_id.unwrap())
        .one(&tx)
        .await
        .unwrap()
        .map(|a| a.name);
    assert_eq!(cash.as_deref(), Some("Caixa da loja"));
}

#[tokio::test]
async fn units_keep_their_code_in_upper_case() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let id = api
        .create(
            &owner,
            "/v1/units",
            json!({"code": "dz", "description": "Dúzia"}),
        )
        .await;
    let unit = api.get(&format!("/v1/units/{id}"), o).await.expect(200);
    assert_eq!(s(&unit, "code"), "DZ");
    assert_eq!(unit["decimals"], json!(0));
    api.post(
        "/v1/units",
        json!({"code": "DZ", "description": "Outra"}),
        o,
    )
    .await
    .expect(409);
    api.post(
        "/v1/units",
        json!({"code": "X", "description": "X", "decimals": 5}),
        o,
    )
    .await
    .invalid("decimals");
    api.post(
        "/v1/units",
        json!({"code": "X", "description": "X", "decimals": null}),
        o,
    )
    .await
    .problem(400, "bad_request");
    assert_eq!(
        all(
            &api.get("/v1/units?q=d%C3%BAz", o).await.expect(200),
            "code"
        ),
        ["DZ"]
    );
    assert_eq!(
        all(
            &api.get("/v1/units?decimals:gte=3&sort=code", o)
                .await
                .expect(200),
            "code"
        ),
        ["KG", "L"]
    );
}

#[tokio::test]
async fn a_store_gets_its_default_warehouse() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let store = api
        .create(&owner, "/v1/stores", json!({"name": "Filial"}))
        .await;
    let warehouses = api
        .get(&format!("/v1/warehouses?storeId={store}"), o)
        .await
        .expect(200);
    assert_eq!(all(&warehouses, "code"), ["D02"]);
    assert_eq!(s(&warehouses, "[0].name"), "Principal");
    assert_eq!(warehouses[0]["isDefault"], json!(true));
    // The warehouses go with the store
    api.delete(&format!("/v1/stores/{store}"), o)
        .await
        .expect(204);
    assert_eq!(
        api.get(&format!("/v1/warehouses?storeId={store}"), o)
            .await
            .expect(200),
        json!([])
    );
}

#[tokio::test]
async fn a_store_has_one_default_warehouse() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let store = api.store(&owner).await;
    let first = s(
        &api.get("/v1/warehouses?isDefault=true", o)
            .await
            .expect(200),
        "[0].id",
    );
    api.post(
        "/v1/warehouses",
        json!({"storeId": uuid_v7(), "code": "x", "name": "X"}),
        o,
    )
    .await
    .invalid("storeId");
    api.post("/v1/warehouses", json!({"code": "x", "name": "X"}), o)
        .await
        .invalid("storeId");
    let second = api
        .create(
            &owner,
            "/v1/warehouses",
            json!({"storeId": store, "code": "loja", "name": "Loja"}),
        )
        .await;
    let created = api
        .get(&format!("/v1/warehouses/{second}"), o)
        .await
        .expect(200);
    assert_eq!(s(&created, "code"), "LOJA");
    assert_eq!(created["isDefault"], json!(false));
    assert_eq!(created["allowSale"], json!(true));
    // The code is unique in the company
    api.post(
        "/v1/warehouses",
        json!({"storeId": store, "code": "LOJA", "name": "Outra"}),
        o,
    )
    .await
    .expect(409);
    // A new default takes the place of the old one
    api.put(
        &format!("/v1/warehouses/{second}"),
        json!({"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": true}),
        o,
    )
    .await
    .expect(204);
    assert_eq!(
        all(
            &api.get("/v1/warehouses?isDefault=true", o)
                .await
                .expect(200),
            "id"
        ),
        std::slice::from_ref(&second)
    );
    assert_eq!(
        api.get(&format!("/v1/warehouses/{first}"), o)
            .await
            .expect(200)["isDefault"],
        json!(false)
    );
    // The default cannot be unset nor deleted
    api.put(
        &format!("/v1/warehouses/{second}"),
        json!({"storeId": store, "code": "LOJA", "name": "Loja", "isDefault": false}),
        o,
    )
    .await
    .invalid("isDefault");
    api.delete(&format!("/v1/warehouses/{second}"), o)
        .await
        .problem(409, "default_warehouse");
    api.delete(&format!("/v1/warehouses/{first}"), o)
        .await
        .expect(204);
}

#[tokio::test]
async fn registers_need_their_permissions() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let s = Some(&seller);
    api.get("/v1/units", s).await.expect(200);
    api.post(
        "/v1/units",
        json!({"code": "DZ", "description": "Dúzia"}),
        s,
    )
    .await
    .problem(403, "forbidden");
    api.get("/v1/units/trash", s).await.expect(403);
    api.get(&format!("/v1/units/{}/revisions", uuid_v7()), s)
        .await
        .expect(403);
}
