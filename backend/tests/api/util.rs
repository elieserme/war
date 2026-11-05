// /utils (04 §13) against the stubs, and /enums

use std::sync::atomic::Ordering;

use serde_json::json;

use crate::support::*;

#[tokio::test]
async fn the_cep_is_looked_up_with_a_fallback() {
    let api = Api::start().await;
    let cep = api.get("/v1/utils/cep/01310-100", None).await.expect(200);
    assert_eq!(s(&cep, "zipCode"), "01310100");
    assert_eq!(s(&cep, "street"), "Avenida Paulista");
    assert_eq!(s(&cep, "district"), "Bela Vista");
    assert_eq!(s(&cep, "city"), "São Paulo");
    assert_eq!(s(&cep, "cityIbgeCode"), "3550308");
    assert_eq!(s(&cep, "state"), "SP");
    // BrasilAPI fails: ViaCEP answers
    let cep = api.get("/v1/utils/cep/99999999", None).await.expect(200);
    assert_eq!(s(&cep, "zipCode"), "99999999");
    assert_eq!(s(&cep, "city"), "Curitiba");
    api.get("/v1/utils/cep/00000000", None)
        .await
        .problem(404, "not_found");
    assert_eq!(
        s(
            &api.get("/v1/utils/cep/123", None).await.expect(422),
            "errors.cep[0]"
        ),
        "CEP deve ter 8 dígitos."
    );
}

#[tokio::test]
async fn the_cnpj_is_looked_up_and_cached() {
    let api = Api::start().await;
    for _ in 0..2 {
        let cnpj = api
            .get("/v1/utils/cnpj/19131243000197", None)
            .await
            .expect(200);
        assert_eq!(s(&cnpj, "legalName"), "EMPRESA TESTE LTDA");
        assert_eq!(s(&cnpj, "tradeName"), "TESTE");
        assert_eq!(s(&cnpj, "status"), "ATIVA");
        assert_eq!(s(&cnpj, "openedAt"), "2013-10-03");
        assert_eq!(s(&cnpj, "cnae.code"), "9430800");
        assert_eq!(s(&cnpj, "phone"), "1123456789");
        assert_eq!(s(&cnpj, "address.street"), "AVENIDA PAULISTA");
        assert_eq!(s(&cnpj, "address.cityIbgeCode"), "3550308");
    }
    assert_eq!(api.cnpj_calls.load(Ordering::SeqCst), 1);
    api.get("/v1/utils/cnpj/11222333000181", None)
        .await
        .expect(404);
    api.get("/v1/utils/cnpj/11111111111111", None)
        .await
        .expect(422);
}

#[tokio::test]
async fn cities_and_banks_need_a_session() {
    let api = Api::start().await;
    api.get("/v1/utils/banks", None).await.expect(401);
    api.get("/v1/utils/ibge/cities?state=AC", None)
        .await
        .expect(401);
    let owner = api.signup("Loja A").await;
    let cities = api
        .get("/v1/utils/ibge/cities?state=ac", Some(&owner))
        .await
        .expect(200);
    assert_eq!(all(&cities, "name"), ["Acrelândia", "Rio Branco"]);
    assert_eq!(s(&cities, "[1].ibgeCode"), "1200401");
    api.get("/v1/utils/ibge/cities?state=XX", Some(&owner))
        .await
        .expect(422);
    assert_eq!(
        all(
            &api.get("/v1/utils/banks", Some(&owner)).await.expect(200),
            "code"
        ),
        ["001", "104"]
    );
}

#[tokio::test]
async fn enums_have_labels() {
    let api = Api::start().await;
    api.get("/v1/enums", None).await.expect(401);
    let owner = api.signup("Loja A").await;
    let enums = api.get("/v1/enums", Some(&owner)).await.expect(200);
    assert!(enums["paymentMethodKind"].is_array());
    assert_eq!(
        find(&enums["personType"], "value", "individual")["label"],
        json!("Pessoa física")
    );
    assert_eq!(enums["state"].as_array().unwrap().len(), 27);
}
