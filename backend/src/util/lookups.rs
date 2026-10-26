//! Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
//! CNPJ 7 days, cities and banks 30 days. Failures are not cached. With
//! EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.

use std::time::Duration;

use moka::future::Cache;
use serde::Deserialize;
use serde::de::DeserializeOwned;
use serde_json::{Value, json};

use crate::core::documents;
use crate::core::problem::{ApiResult, Problem};
use crate::core::settings::Settings;

pub struct Lookups {
    http: reqwest::Client,
    enabled: bool,
    brasilapi: String,
    viacep: String,
    ibge: String,
    ceps: Cache<String, Value>,
    cnpjs: Cache<String, Value>,
    lists: Cache<String, Value>,
}

enum Failure {
    NotFound,
    Other(String),
}

const DAY: u64 = 24 * 3600;

impl Lookups {
    pub fn new(settings: &Settings) -> Self {
        let cache = |days: u64| {
            Cache::builder()
                .time_to_live(Duration::from_secs(days * DAY))
                .max_capacity(50_000)
                .build()
        };
        Lookups {
            http: reqwest::Client::builder()
                .timeout(Duration::from_secs(5))
                .build()
                .expect("HTTP client"),
            enabled: settings.external_lookups_enabled,
            brasilapi: settings.brasilapi_url.trim_end_matches('/').to_string(),
            viacep: settings.viacep_url.trim_end_matches('/').to_string(),
            ibge: settings.ibge_url.trim_end_matches('/').to_string(),
            ceps: cache(30),
            cnpjs: cache(7),
            lists: cache(30),
        }
    }

    fn require_enabled(&self) -> ApiResult<()> {
        if !self.enabled {
            return Err(Problem::new(
                503,
                "lookups_disabled",
                "Consulta indisponível",
                "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).",
            )
            .into());
        }
        Ok(())
    }

    async fn get<T: DeserializeOwned>(&self, url: &str) -> Result<T, Failure> {
        let response = self
            .http
            .get(url)
            .send()
            .await
            .map_err(|e| Failure::Other(e.to_string()))?;
        if response.status().as_u16() == 404 {
            return Err(Failure::NotFound);
        }
        if !response.status().is_success() {
            return Err(Failure::Other(format!(
                "{} answered {}",
                url,
                response.status()
            )));
        }
        response
            .json::<T>()
            .await
            .map_err(|e| Failure::Other(e.to_string()))
    }

    fn fail(failure: Failure, not_found: &str) -> Problem {
        match failure {
            Failure::NotFound => Problem::not_found_because(not_found),
            Failure::Other(message) => {
                tracing::warn!("External lookup failed: {message}");
                Problem::new(
                    503,
                    "lookup_unavailable",
                    "Consulta indisponível",
                    "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.",
                )
            }
        }
    }

    /// BrasilAPI first; ViaCEP when BrasilAPI fails for another reason than an unknown CEP
    pub async fn cep(&self, cep: &str) -> ApiResult<Value> {
        if let Some(found) = self.ceps.get(cep).await {
            return Ok(found);
        }
        self.require_enabled()?;
        #[derive(Deserialize)]
        struct BrasilCep {
            cep: Option<String>,
            state: Option<String>,
            city: Option<String>,
            neighborhood: Option<String>,
            street: Option<String>,
            ibge: Option<Ibge>,
        }
        #[derive(Deserialize)]
        struct Ibge {
            city: Option<Value>,
        }
        #[derive(Deserialize)]
        struct ViaCep {
            cep: Option<String>,
            logradouro: Option<String>,
            bairro: Option<String>,
            localidade: Option<String>,
            uf: Option<String>,
            ibge: Option<String>,
            erro: Option<Value>,
        }
        let address = match self
            .get::<BrasilCep>(&format!("{}/cep/v2/{cep}", self.brasilapi))
            .await
        {
            Ok(found) => json!({
                "zipCode": digits(found.cep), "street": blank(found.street), "district": blank(found.neighborhood),
                "city": blank(found.city), "cityIbgeCode": found.ibge.and_then(|i| i.city).and_then(|c| blank(text(c))),
                "state": found.state,
            }),
            Err(Failure::NotFound) => {
                return Err(Problem::not_found_because("CEP não encontrado.").into());
            }
            Err(Failure::Other(message)) => {
                tracing::warn!("BrasilAPI failed for CEP {cep} ({message}), trying ViaCEP");
                let via = self
                    .get::<ViaCep>(&format!("{}/ws/{cep}/json/", self.viacep))
                    .await
                    .map_err(|f| Self::fail(f, "CEP não encontrado."))?;
                if via.erro.as_ref().is_some_and(|e| !e.is_null()) {
                    return Err(Problem::not_found_because("CEP não encontrado.").into());
                }
                json!({
                    "zipCode": digits(via.cep), "street": blank(via.logradouro), "district": blank(via.bairro),
                    "city": blank(via.localidade), "cityIbgeCode": blank(via.ibge), "state": via.uf,
                })
            }
        };
        self.ceps.insert(cep.to_string(), address.clone()).await;
        Ok(address)
    }

    pub async fn cnpj(&self, cnpj: &str) -> ApiResult<Value> {
        if let Some(found) = self.cnpjs.get(cnpj).await {
            return Ok(found);
        }
        self.require_enabled()?;
        let found: Value = self
            .get(&format!("{}/cnpj/v1/{cnpj}", self.brasilapi))
            .await
            .map_err(|f| Self::fail(f, "CNPJ não encontrado."))?;
        let s = |key: &str| found.get(key).cloned().and_then(text);
        let street_type = s("descricao_tipo_de_logradouro");
        let street = match (street_type, s("logradouro")) {
            (Some(kind), Some(street))
                if !street.to_uppercase().starts_with(&kind.to_uppercase()) =>
            {
                Some(format!("{kind} {street}"))
            }
            (_, street) => street,
        };
        let cnae = found.get("cnae_fiscal").and_then(Value::as_i64).map(|code| {
            json!({"code": format!("{code:07}"), "description": blank(s("cnae_fiscal_descricao"))})
        });
        let data = json!({
            "cnpj": s("cnpj"),
            "legalName": blank(s("razao_social")),
            "tradeName": blank(s("nome_fantasia")),
            "status": blank(s("descricao_situacao_cadastral")),
            "openedAt": s("data_inicio_atividade"),
            "cnae": cnae,
            "email": blank(s("email")),
            "phone": digits(s("ddd_telefone_1")),
            "address": {
                "zipCode": digits(s("cep")), "street": blank(street), "number": blank(s("numero")),
                "complement": blank(s("complemento")), "district": blank(s("bairro")), "city": blank(s("municipio")),
                "cityIbgeCode": s("codigo_municipio_ibge"), "state": s("uf"),
            },
        });
        self.cnpjs.insert(cnpj.to_string(), data.clone()).await;
        Ok(data)
    }

    pub async fn cities(&self, state: &str) -> ApiResult<Value> {
        let key = format!("cities:{state}");
        if let Some(found) = self.lists.get(&key).await {
            return Ok(found);
        }
        self.require_enabled()?;
        #[derive(Deserialize)]
        struct City {
            id: i64,
            nome: Option<String>,
        }
        let mut cities: Vec<City> = self
            .get(&format!(
                "{}/api/v1/localidades/estados/{state}/municipios",
                self.ibge
            ))
            .await
            .map_err(|f| Self::fail(f, "UF não encontrada."))?;
        cities.sort_by(|a, b| a.nome.cmp(&b.nome));
        let list = Value::Array(
            cities
                .into_iter()
                .map(|c| json!({"ibgeCode": c.id.to_string(), "name": c.nome}))
                .collect(),
        );
        self.lists.insert(key, list.clone()).await;
        Ok(list)
    }

    /// Only banks with a COMPE code, by code
    pub async fn banks(&self) -> ApiResult<Value> {
        if let Some(found) = self.lists.get("banks").await {
            return Ok(found);
        }
        self.require_enabled()?;
        #[derive(Deserialize)]
        #[serde(rename_all = "camelCase")]
        struct Bank {
            ispb: Option<String>,
            name: Option<String>,
            code: Option<i64>,
            full_name: Option<String>,
        }
        let banks: Vec<Bank> = self
            .get(&format!("{}/banks/v1", self.brasilapi))
            .await
            .map_err(|f| Self::fail(f, "Lista de bancos indisponível."))?;
        let mut banks: Vec<(String, Bank)> = banks
            .into_iter()
            .filter_map(|b| b.code.map(|c| (format!("{c:03}"), b)))
            .collect();
        banks.sort_by(|a, b| a.0.cmp(&b.0));
        let list = Value::Array(
            banks
                .into_iter()
                .map(|(code, b)| json!({"code": code, "name": b.name, "fullName": b.full_name, "ispb": b.ispb}))
                .collect(),
        );
        self.lists.insert("banks".to_string(), list.clone()).await;
        Ok(list)
    }
}

fn text(value: Value) -> Option<String> {
    match value {
        Value::String(text) => Some(text),
        Value::Number(number) => Some(number.to_string()),
        _ => None,
    }
}

fn blank(value: Option<String>) -> Option<String> {
    value
        .map(|v| v.trim().to_string())
        .filter(|v| !v.is_empty())
}

fn digits(value: Option<String>) -> Option<String> {
    value
        .and_then(|v| documents::only_digits(&v))
        .filter(|v| !v.is_empty())
}
