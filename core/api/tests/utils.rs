//! The enums and the lookups of public data (04 §13), against a fake BrasilAPI, ViaCEP and
//! IBGE: the mapping of each answer, the fallback to ViaCEP, the cache, and 503 when the
//! lookups are off or the services fail

mod common;

use std::sync::Arc;
use std::sync::atomic::{AtomicUsize, Ordering};

use axum::Router;
use axum::extract::{Path, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use common::TestApi;
use serde_json::json;

const A: &str = "11222333000181";

/// The fake services on a free port; answers its URL and the count of the calls
async fn fake() -> (String, Arc<AtomicUsize>) {
    let calls = Arc::new(AtomicUsize::new(0));
    let app = Router::new()
        .route("/cep/v2/{cep}", get(async |State(c): State<Arc<AtomicUsize>>, Path(cep): Path<String>| -> Response {
            c.fetch_add(1, Ordering::Relaxed);
            match cep.as_str() {
                "01310100" => axum::Json(json!({ "cep": "01310-100", "state": "SP", "city": "São Paulo", "neighborhood": "Bela Vista",
                    "street": "Avenida Paulista", "ibge": { "city": 3550308 } })).into_response(),
                "20040002" => StatusCode::BAD_GATEWAY.into_response(),
                _ => StatusCode::NOT_FOUND.into_response(),
            }
        }))
        .route("/ws/{cep}/json/", get(async |Path(cep): Path<String>| {
            assert_eq!(cep, "20040002");
            axum::Json(json!({ "cep": "20040-002", "logradouro": "Rua da Assembleia", "bairro": "Centro", "localidade": "Rio de Janeiro",
                "uf": "RJ", "ibge": "3304557" }))
        }))
        .route("/cnpj/v1/{cnpj}", get(async |Path(_): Path<String>| axum::Json(json!({
            "cnpj": "11222333000181", "razao_social": "LOJA A LTDA", "nome_fantasia": "", "descricao_situacao_cadastral": "ATIVA",
            "data_inicio_atividade": "2010-05-01", "cnae_fiscal": 4744099, "cnae_fiscal_descricao": "Comércio varejista",
            "email": null, "ddd_telefone_1": "1133334444", "cep": "01310100", "descricao_tipo_de_logradouro": "AVENIDA",
            "logradouro": "PAULISTA", "numero": "1000", "complemento": " ", "bairro": "BELA VISTA", "municipio": "SAO PAULO",
            "codigo_municipio_ibge": 3550308, "uf": "SP" }))))
        .route("/api/v1/localidades/estados/{uf}/municipios", get(async || axum::Json(json!([
            { "id": 3550308, "nome": "São Paulo" }, { "id": 3509502, "nome": "Campinas" } ]))))
        .route("/banks/v1", get(async || axum::Json(json!([
            { "ispb": "00360305", "name": "CAIXA", "code": 104, "fullName": "Caixa Econômica Federal" },
            { "ispb": "00000000", "name": "BCO DO BRASIL S.A.", "code": 1, "fullName": "Banco do Brasil S.A." },
            { "ispb": "12345678", "name": "Sem código", "code": null, "fullName": "Sem código" } ]))))
        .with_state(calls.clone());
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let url = format!("http://{}", listener.local_addr().unwrap());
    tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
    (url, calls)
}

#[tokio::test]
async fn the_enums_and_lookups_turned_off() {
    let api = TestApi::start().await;
    api.get("/v1/enums", None).await.expect(401);
    let owner = api.sign_up("Loja A", A, "maria@loja.com").await["accessToken"].as_str().unwrap().to_string();
    let enums = api.get("/v1/enums", Some(&owner)).await.expect(200);
    assert_eq!(enums["taxRegime"][0], json!({ "value": "mei", "label": "MEI" }));
    assert_eq!(enums["serviceOrderStatus"].as_array().unwrap().len(), 9);

    assert_eq!(api.get("/v1/utils/cep/0131", None).await.expect(422)["errors"]["cep"][0], "CEP deve ter 8 dígitos.");
    assert_eq!(api.get("/v1/utils/cnpj/11222333000180", None).await.expect(422)["errors"]["cnpj"][0], "CNPJ inválido.");
    assert_eq!(api.get("/v1/utils/cep/01310-100", None).await.expect(503)["code"], "lookups_disabled");
    api.get("/v1/utils/banks", None).await.expect(401);
    assert_eq!(api.get("/v1/utils/ibge/cities?state=xx", Some(&owner)).await.expect(422)["errors"]["state"][0], "UF inválida.");
}

#[tokio::test]
async fn the_lookups() {
    let (url, calls) = fake().await;
    let api = TestApi::start_with(|s| {
        s.external_lookups_enabled = true;
        s.brasilapi_url = format!("{url}/");
        s.viacep_url = url.clone();
        s.ibge_url = url.clone();
    })
    .await;
    let paulista = json!({ "zipCode": "01310100", "street": "Avenida Paulista", "district": "Bela Vista", "city": "São Paulo",
        "cityIbgeCode": "3550308", "state": "SP" });
    assert_eq!(api.get("/v1/utils/cep/01310-100", None).await.expect(200), paulista);
    // Cached
    assert_eq!(api.get("/v1/utils/cep/01310100", None).await.expect(200), paulista);
    assert_eq!(calls.load(Ordering::Relaxed), 1);
    // BrasilAPI fails: ViaCEP
    assert_eq!(api.get("/v1/utils/cep/20040002", None).await.expect(200), json!({ "zipCode": "20040002",
        "street": "Rua da Assembleia", "district": "Centro", "city": "Rio de Janeiro", "cityIbgeCode": "3304557", "state": "RJ" }));
    assert_eq!(api.get("/v1/utils/cep/99999999", None).await.expect(404)["detail"], "CEP não encontrado.");

    assert_eq!(api.get("/v1/utils/cnpj/11.222.333-0001-81", None).await.expect(200), json!({
        "cnpj": "11222333000181", "legalName": "LOJA A LTDA", "tradeName": null, "status": "ATIVA", "openedAt": "2010-05-01",
        "cnae": { "code": "4744099", "description": "Comércio varejista" }, "email": null, "phone": "1133334444",
        "address": { "zipCode": "01310100", "street": "AVENIDA PAULISTA", "number": "1000", "complement": null,
            "district": "BELA VISTA", "city": "SAO PAULO", "cityIbgeCode": "3550308", "state": "SP" } }));

    let owner = api.sign_up("Loja A", A, "maria@loja.com").await["accessToken"].as_str().unwrap().to_string();
    assert_eq!(api.get("/v1/utils/ibge/cities?state=sp", Some(&owner)).await.expect(200), json!([
        { "ibgeCode": "3509502", "name": "Campinas" }, { "ibgeCode": "3550308", "name": "São Paulo" } ]));
    assert_eq!(api.get("/v1/utils/banks", Some(&owner)).await.expect(200), json!([
        { "code": "001", "name": "BCO DO BRASIL S.A.", "fullName": "Banco do Brasil S.A.", "ispb": "00000000" },
        { "code": "104", "name": "CAIXA", "fullName": "Caixa Econômica Federal", "ispb": "00360305" } ]));
}

#[tokio::test]
async fn a_failing_service_answers_503() {
    let api = TestApi::start_with(|s| {
        s.external_lookups_enabled = true;
        s.brasilapi_url = "http://127.0.0.1:9".into();
        s.viacep_url = "http://127.0.0.1:9".into();
    })
    .await;
    assert_eq!(api.get("/v1/utils/cep/01310100", None).await.expect(503)["code"], "lookup_unavailable");
    assert_eq!(api.get("/v1/utils/cnpj/11222333000181", None).await.expect(503)["code"], "lookup_unavailable");
}
