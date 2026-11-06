// Partners, payment methods and terms (04 §5, §8)

use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn a_partner_keeps_its_addresses_and_contacts() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let cnpj = numeric_cnpj();
    let mut body = json!({
        "personType": "company",
        "document": cnpj,
        "name": "Fornecedor Ltda",
        "isSupplier": true,
        "email": "Compras@Fornecedor.com.br",
        "tags": ["atacado"],
        "addresses": [
            {"street": "Rua B", "city": "Campinas", "state": "SP"},
            {"street": "Rua A", "city": "São Paulo", "state": "sp", "zipCode": "01310-100", "isDefault": true},
        ],
        "contacts": [{"name": "João"}, {"name": "Ana"}],
    });
    let id = api.create(&owner, "/v1/partners", body.clone()).await;
    let partner = api.get(&format!("/v1/partners/{id}"), o).await.expect(200);
    assert_eq!(s(&partner, "document"), cnpj);
    assert_eq!(s(&partner, "email"), "compras@fornecedor.com.br");
    assert_eq!(partner["tags"], json!(["atacado"]));
    assert_eq!(partner["isCustomer"], json!(true));
    assert_eq!(s(&partner, "ieIndicator"), "non_contributor");
    // The default address first
    assert_eq!(s(&partner, "addresses[0].state"), "SP");
    assert_eq!(s(&partner, "addresses[0].zipCode"), "01310100");
    assert_eq!(s(&partner, "addresses[0].kind"), "main");
    assert_eq!(s(&partner, "addresses[1].street"), "Rua B");
    let mut contacts = all(&partner["contacts"], "name");
    contacts.sort();
    assert_eq!(contacts, ["Ana", "João"]);
    // Items without id are created, missing ones are deleted
    let joao = find(&partner["contacts"], "name", "João").clone();
    body["addresses"] = partner["addresses"].clone();
    body["contacts"] = json!([joao, {"name": "Carla"}]);
    api.put(&format!("/v1/partners/{id}"), body.clone(), o)
        .await
        .expect(204);
    let partner = api.get(&format!("/v1/partners/{id}"), o).await.expect(200);
    let mut contacts = all(&partner["contacts"], "name");
    contacts.sort();
    assert_eq!(contacts, ["Carla", "João"]);
    assert_eq!(find(&partner["contacts"], "name", "João")["id"], joao["id"]);
    let formatted = format!(
        "{}.{}.{}/{}-{}",
        &cnpj[..2],
        &cnpj[2..5],
        &cnpj[5..8],
        &cnpj[8..12],
        &cnpj[12..]
    );
    let path = format!(
        "/v1/partners/lookup?document={}",
        percent_encode(&formatted)
    );
    assert_eq!(s(&api.get(&path, o).await.expect(200), "id"), id);
    api.get("/v1/partners/lookup?document=11444777000161", o)
        .await
        .expect(404);
    api.get("/v1/partners/lookup", o).await.invalid("document");
    assert_eq!(
        all(&api.get("/v1/partners?q=FORNEC", o).await.expect(200), "id"),
        [id.as_str()]
    );
    assert_eq!(
        all(
            &api.get("/v1/partners?isSupplier=true", o).await.expect(200),
            "id"
        ),
        [id.as_str()]
    );
    assert_eq!(
        api.get("/v1/partners?isSupplier=false", o)
            .await
            .expect(200),
        json!([])
    );
    api.get("/v1/partners?isSupplier=talvez", o)
        .await
        .expect(400);
    // The document is unique in the company
    api.post("/v1/partners", body, o).await.expect(409);
    assert_eq!(
        all(
            &api.get(&format!("/v1/partners/{id}/revisions"), o)
                .await
                .expect(200),
            "type"
        ),
        ["create", "update"]
    );
}

fn percent_encode(text: &str) -> String {
    url::form_urlencoded::byte_serialize(text.as_bytes()).collect()
}

#[tokio::test]
async fn partners_are_validated() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    api.post(
        "/v1/partners",
        json!({"personType": "individual", "name": "Maria", "document": "12345678900"}),
        o,
    )
    .await
    .invalid("document");
    api.post(
        "/v1/partners",
        json!({"personType": "company", "name": "Empresa", "document": "11111111111111"}),
        o,
    )
    .await
    .invalid("document");
    api.post(
        "/v1/partners",
        json!({"personType": "individual", "name": "Maria", "isCustomer": false}),
        o,
    )
    .await
    .invalid("isCustomer");
    api.post(
        "/v1/partners",
        json!({"personType": "pessoa", "name": "Maria"}),
        o,
    )
    .await
    .invalid("personType");
    let address = json!({"personType": "individual", "name": "Maria", "addresses": [{"street": "Rua", "city": "X", "state": "XX"}]});
    let body = api.post("/v1/partners", address, o).await.expect(422);
    assert_eq!(
        body["errors"]["addresses[0].state"],
        json!(["UF inválida."])
    );
    let defaults = json!({"personType": "individual", "name": "Maria", "addresses": [
        {"street": "Rua", "city": "X", "state": "SP", "isDefault": true},
        {"street": "Rua", "city": "Y", "state": "SP", "isDefault": true},
    ]});
    api.post("/v1/partners", defaults, o)
        .await
        .invalid("addresses");
    api.post(
        "/v1/partners",
        json!({"personType": "individual", "name": "Maria", "defaultPaymentTermId": uuid_v7()}),
        o,
    )
    .await
    .invalid("defaultPaymentTermId");
    api.post(
        "/v1/partners",
        json!({"personType": "individual", "name": "Maria", "birthDate": "2999-01-01"}),
        o,
    )
    .await
    .invalid("birthDate");
    let created = api
        .post(
            "/v1/partners",
            json!({"personType": "individual", "name": "Maria", "document": "529.982.247-25"}),
            o,
        )
        .await;
    assert_eq!(s(&created.expect(201), "document"), "52998224725");
}

#[tokio::test]
async fn the_signup_seeds_the_payment_methods_and_terms() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let methods = api
        .get("/v1/payment-methods?sort=sortOrder", o)
        .await
        .expect(200);
    assert_eq!(
        all(&methods, "name"),
        [
            "Dinheiro",
            "PIX",
            "Cartão de débito",
            "Cartão de crédito",
            "Boleto",
            "Transferência",
            "Crediário"
        ]
    );
    let cash = find(&methods, "kind", "cash");
    assert_eq!(cash["allowsChange"], json!(true));
    assert!(cash["financialAccountId"].is_string());
    assert_eq!(s(cash, "feePercent"), "0.0000");
    let mut terms = all(&api.get("/v1/payment-terms", o).await.expect(200), "name");
    terms.sort();
    assert_eq!(terms, ["30 dias", "30/60", "30/60/90", "À vista"]);
    let three = find(
        &api.get("/v1/payment-terms", o).await.expect(200),
        "name",
        "30/60/90",
    )
    .clone();
    assert_eq!(
        three["installments"],
        json!([{"days": 30, "percent": "33.3334"}, {"days": 60, "percent": "33.3333"}, {"days": 90, "percent": "33.3333"}])
    );
}

#[tokio::test]
async fn payment_terms_add_to_a_hundred_percent() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let id = api
        .create(&owner, "/v1/payment-terms", json!({"name": "15/30", "installments": [{"days": 15, "percent": "50"}, {"days": 30, "percent": 50}]}))
        .await;
    let term = api
        .get(&format!("/v1/payment-terms/{id}"), o)
        .await
        .expect(200);
    assert_eq!(
        term["installments"],
        json!([{"days": 15, "percent": "50"}, {"days": 30, "percent": "50"}])
    );
    let body = api
        .post("/v1/payment-terms", json!({"name": "X", "installments": [{"days": 15, "percent": "50"}, {"days": 30, "percent": "40"}]}), o)
        .await
        .problem(422, "validation_error");
    assert_eq!(
        s(&body, "errors.installments[0]"),
        "A soma dos percentuais deve ser 100 (hoje 90)."
    );
    api.post("/v1/payment-terms", json!({"name": "X", "installments": [{"days": 30, "percent": "50"}, {"days": 15, "percent": "50"}]}), o)
        .await
        .invalid("installments[1].days");
    api.post(
        "/v1/payment-terms",
        json!({"name": "X", "installments": []}),
        o,
    )
    .await
    .invalid("installments");
    api.post(
        "/v1/payment-terms",
        json!({"name": "X", "installments": [{"days": 30, "percent": "0"}]}),
        o,
    )
    .await
    .invalid("installments[0].percent");
    api.post(
        "/v1/payment-terms",
        json!({"name": "X", "installments": [{"percent": "100"}]}),
        o,
    )
    .await
    .invalid("installments[0].days");
    // A term in use by a partner stays
    api.create(
        &owner,
        "/v1/partners",
        json!({"personType": "individual", "name": "Maria", "defaultPaymentTermId": id}),
    )
    .await;
    api.delete(&format!("/v1/payment-terms/{id}"), o)
        .await
        .expect(409);
}

#[tokio::test]
async fn payment_methods_point_to_an_account() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    api.post(
        "/v1/payment-methods",
        json!({"name": "Vale", "kind": "voucher", "financialAccountId": uuid_v7()}),
        o,
    )
    .await
    .invalid("financialAccountId");
    api.post(
        "/v1/payment-methods",
        json!({"name": "Vale", "kind": "cheque"}),
        o,
    )
    .await
    .invalid("kind");
    api.post(
        "/v1/payment-methods",
        json!({"name": "Vale", "kind": "voucher", "feePercent": "101"}),
        o,
    )
    .await
    .invalid("feePercent");
    let account = s(
        &api.get("/v1/payment-methods?kind=cash", o)
            .await
            .expect(200),
        "[0].financialAccountId",
    );
    let id = api
        .create(
            &owner,
            "/v1/payment-methods",
            json!({"name": "Vale", "kind": "voucher", "financialAccountId": account}),
        )
        .await;
    let method = api
        .get(&format!("/v1/payment-methods/{id}"), o)
        .await
        .expect(200);
    assert_eq!(method["maxInstallments"], json!(1));
    assert_eq!(method["availableInPos"], json!(true));
}

#[tokio::test]
async fn the_catalog_needs_its_permissions() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let seller = api.member(&owner, "seller").await;
    let sl = Some(&seller);
    api.get("/v1/products", sl).await.expect(200);
    api.get("/v1/product-categories/tree", sl).await.expect(200);
    api.post(
        "/v1/products/bulk-price",
        json!({"productIds": [uuid_v7()], "mode": "fixed", "value": "1"}),
        sl,
    )
    .await
    .problem(403, "forbidden");
    api.post(
        "/v1/payment-terms",
        json!({"name": "X", "installments": [{"days": 0, "percent": "100"}]}),
        sl,
    )
    .await
    .expect(403);
}

#[tokio::test]
async fn the_search_ignores_accents_and_case() {
    let api = Api::start().await;
    let owner = api.signup("Loja A").await;
    let o = Some(&owner);
    let partner =
        |name: &str| json!({"personType": "individual", "name": name, "isCustomer": true});
    let joao = api
        .create(&owner, "/v1/partners", partner("João Árvore"))
        .await;
    let aurea = api
        .create(&owner, "/v1/partners", partner("ÁUREA SOUZA"))
        .await;
    let percent = api
        .create(&owner, "/v1/partners", partner("Desconto 100% Silva"))
        .await;
    let search = |q: &str| {
        let path = format!("/v1/partners?q={}&sort=name", percent_encode(q));
        let api = &api;
        async move { all(&api.get(&path, o).await.expect(200), "id") }
    };
    // Either side may have the accents or the capitals
    assert_eq!(search("joao").await, [joao.as_str()]);
    assert_eq!(search("ARVORE").await, [joao.as_str()]);
    assert_eq!(search("Jôão").await, [joao.as_str()]);
    assert_eq!(search("áurea").await, [aurea.as_str()]);
    assert_eq!(search("aurea souza").await, [aurea.as_str()]);
    // The wildcards of LIKE are text
    assert_eq!(search("100%").await, [percent.as_str()]);
    assert_eq!(search("%").await, [percent.as_str()]);
    assert!(search("_").await.is_empty());
    // The searches of the other lists go through the same comparison
    api.create(
        &owner,
        "/v1/products",
        json!({"sku": "CAFE-1", "name": "Café Torrado", "unitId": api.unit_id(&owner, "UN").await, "salePrice": "10.00"}),
    )
    .await;
    let products = api.get("/v1/products?q=cafe", o).await.expect(200);
    assert_eq!(all(&products, "name"), ["Café Torrado"]);
    let balances = api.get("/v1/stock/balances?q=CAFÉ", o).await.expect(200);
    assert!(all(&balances, "name").iter().all(|n| n == "Café Torrado"));
}
