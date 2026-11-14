//! Lookups of public data in external services (04 §13), cached per instance: CEP 30 days,
//! CNPJ 7 days, cities and banks 30 days. Failures are not cached. With
//! EXTERNAL_LOOKUPS_ENABLED=false nothing is called and every lookup answers 503.

use std::collections::HashMap;
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde_json::{Value, json};

use crate::error::{Error, Result};

const DAY: Duration = Duration::from_secs(86_400);

struct Cache {
    ttl: Duration,
    entries: Mutex<HashMap<String, (Value, Instant)>>,
}

impl Cache {
    fn new(ttl: Duration) -> Cache {
        Cache { ttl, entries: Mutex::default() }
    }

    fn get(&self, key: &str) -> Option<Value> {
        let entries = self.entries.lock().expect("cache");
        entries.get(key).filter(|(_, expires)| Instant::now() < *expires).map(|(v, _)| v.clone())
    }

    fn put(&self, key: &str, value: &Value) {
        let mut entries = self.entries.lock().expect("cache");
        if entries.len() >= 50_000 {
            entries.clear();
        }
        entries.insert(key.to_string(), (value.clone(), Instant::now() + self.ttl));
    }
}

/// Where the lookups go (EXTERNAL_LOOKUPS_ENABLED, BRASILAPI_URL, VIACEP_URL, IBGE_URL)
pub struct LookupSettings {
    pub enabled: bool,
    pub brasil_api: String,
    pub via_cep: String,
    pub ibge: String,
}

#[derive(Clone)]
pub struct Lookups(Arc<Inner>);

struct Inner {
    http: reqwest::Client,
    enabled: bool,
    brasil_api: String,
    via_cep: String,
    ibge: String,
    ceps: Cache,
    cnpjs: Cache,
    lists: Cache,
}

/// A failure of a service: its 404, or another with its message
enum Failure {
    NotFound,
    Other(String),
}

fn not_found(detail: &str) -> Error {
    Error::Status(404, "not_found", "Não encontrado", detail.into())
}

fn fail(failure: Failure, missing: &str) -> Error {
    match failure {
        Failure::NotFound => not_found(missing),
        Failure::Other(e) => {
            tracing::warn!(error = e, "External lookup failed");
            Error::Status(503, "lookup_unavailable", "Consulta indisponível",
                "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.".into())
        }
    }
}

/// A JSON string or number as text
fn text(v: &Value) -> Option<String> {
    match v {
        Value::String(s) => Some(s.clone()),
        Value::Number(n) => Some(n.to_string()),
        _ => None,
    }
}

/// Trimmed, null when blank
fn blank(v: Option<String>) -> Value {
    v.map(|s| s.trim().to_string()).filter(|s| !s.is_empty()).map_or(Value::Null, Value::String)
}

/// The digits, null when none
fn digits(v: Option<String>) -> Value {
    v.map(|s| crate::documents::only_digits(&s)).filter(|s| !s.is_empty()).map_or(Value::Null, Value::String)
}

fn or_null(v: Option<String>) -> Value {
    v.map_or(Value::Null, Value::String)
}

impl Lookups {
    pub fn new(s: LookupSettings) -> Lookups {
        let trim = |url: &str| url.trim_end_matches('/').to_string();
        Lookups(Arc::new(Inner {
            http: reqwest::Client::builder().timeout(Duration::from_secs(5)).build().expect("http client"),
            enabled: s.enabled, brasil_api: trim(&s.brasil_api), via_cep: trim(&s.via_cep), ibge: trim(&s.ibge),
            ceps: Cache::new(30 * DAY), cnpjs: Cache::new(7 * DAY), lists: Cache::new(30 * DAY),
        }))
    }

    fn require_enabled(&self) -> Result<()> {
        if !self.0.enabled {
            return Err(Error::Status(503, "lookups_disabled", "Consulta indisponível",
                "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).".into()));
        }
        Ok(())
    }

    async fn get(&self, url: &str) -> std::result::Result<Value, Failure> {
        let response = self.0.http.get(url).send().await.map_err(|e| Failure::Other(e.to_string()))?;
        if response.status() == reqwest::StatusCode::NOT_FOUND {
            return Err(Failure::NotFound);
        }
        if !response.status().is_success() {
            return Err(Failure::Other(format!("{url} answered {}", response.status())));
        }
        response.json().await.map_err(|e| Failure::Other(e.to_string()))
    }

    /// The address of a CEP of 8 digits: BrasilAPI first; ViaCEP when BrasilAPI fails for
    /// another reason than an unknown CEP
    pub async fn cep(&self, cep: &str) -> Result<Value> {
        if let Some(found) = self.0.ceps.get(cep) {
            return Ok(found);
        }
        self.require_enabled()?;
        let address = match self.get(&format!("{}/cep/v2/{cep}", self.0.brasil_api)).await {
            Ok(b) => {
                let s = |key: &str| text(&b[key]);
                json!({ "zipCode": digits(s("cep")), "street": blank(s("street")), "district": blank(s("neighborhood")),
                    "city": blank(s("city")), "cityIbgeCode": blank(b["ibge"].get("city").and_then(text)), "state": or_null(s("state")) })
            }
            Err(Failure::NotFound) => return Err(not_found("CEP não encontrado.")),
            Err(Failure::Other(e)) => {
                tracing::warn!(cep, error = e, "BrasilAPI failed for a CEP, trying ViaCEP");
                let via = self.get(&format!("{}/ws/{cep}/json/", self.0.via_cep)).await.map_err(|f| fail(f, "CEP não encontrado."))?;
                if !via["erro"].is_null() {
                    return Err(not_found("CEP não encontrado."));
                }
                let s = |key: &str| via[key].as_str().map(str::to_string);
                json!({ "zipCode": digits(s("cep")), "street": blank(s("logradouro")), "district": blank(s("bairro")),
                    "city": blank(s("localidade")), "cityIbgeCode": blank(s("ibge")), "state": or_null(s("uf")) })
            }
        };
        self.0.ceps.put(cep, &address);
        Ok(address)
    }

    /// The registration of a valid CNPJ, from BrasilAPI
    pub async fn cnpj(&self, cnpj: &str) -> Result<Value> {
        if let Some(found) = self.0.cnpjs.get(cnpj) {
            return Ok(found);
        }
        self.require_enabled()?;
        let f = self.get(&format!("{}/cnpj/v1/{cnpj}", self.0.brasil_api)).await.map_err(|e| fail(e, "CNPJ não encontrado."))?;
        let s = |key: &str| text(&f[key]);
        let mut street = s("logradouro");
        if let (Some(kind), Some(st)) = (s("descricao_tipo_de_logradouro"), &street)
            && !st.to_uppercase().starts_with(&kind.to_uppercase())
        {
            street = Some(format!("{kind} {st}"));
        }
        let cnae = match f["cnae_fiscal"].as_i64() {
            Some(code) => json!({ "code": format!("{code:07}"), "description": blank(s("cnae_fiscal_descricao")) }),
            None => Value::Null,
        };
        let data = json!({
            "cnpj": or_null(s("cnpj")), "legalName": blank(s("razao_social")), "tradeName": blank(s("nome_fantasia")),
            "status": blank(s("descricao_situacao_cadastral")), "openedAt": or_null(s("data_inicio_atividade")), "cnae": cnae,
            "email": blank(s("email")), "phone": digits(s("ddd_telefone_1")),
            "address": { "zipCode": digits(s("cep")), "street": blank(street), "number": blank(s("numero")),
                "complement": blank(s("complemento")), "district": blank(s("bairro")), "city": blank(s("municipio")),
                "cityIbgeCode": or_null(s("codigo_municipio_ibge")), "state": or_null(s("uf")) },
        });
        self.0.cnpjs.put(cnpj, &data);
        Ok(data)
    }

    /// The cities of a state, by name, from the IBGE
    pub async fn cities(&self, state: &str) -> Result<Value> {
        let key = format!("cities:{state}");
        if let Some(found) = self.0.lists.get(&key) {
            return Ok(found);
        }
        self.require_enabled()?;
        let found = self.get(&format!("{}/api/v1/localidades/estados/{state}/municipios", self.0.ibge)).await
            .map_err(|f| fail(f, "UF não encontrada."))?;
        let mut cities: Vec<(Option<String>, String)> = found.as_array().map(Vec::as_slice).unwrap_or_default().iter()
            .map(|c| (c["nome"].as_str().map(str::to_string), text(&c["id"]).unwrap_or_default())).collect();
        // None before any name
        cities.sort_by(|a, b| a.0.cmp(&b.0));
        let list = Value::Array(cities.into_iter().map(|(name, id)| json!({ "ibgeCode": id, "name": name })).collect());
        self.0.lists.put(&key, &list);
        Ok(list)
    }

    /// The banks with a COMPE code, by code
    pub async fn banks(&self) -> Result<Value> {
        if let Some(found) = self.0.lists.get("banks") {
            return Ok(found);
        }
        self.require_enabled()?;
        let found = self.get(&format!("{}/banks/v1", self.0.brasil_api)).await.map_err(|f| fail(f, "Lista de bancos indisponível."))?;
        let mut banks: Vec<(String, Value)> = found.as_array().map(Vec::as_slice).unwrap_or_default().iter()
            .filter_map(|b| {
                let code = b["code"].as_i64()?;
                Some((format!("{code:03}"), json!({ "code": format!("{code:03}"), "name": b["name"], "fullName": b["fullName"], "ispb": b["ispb"] })))
            })
            .collect();
        banks.sort_by(|a, b| a.0.cmp(&b.0));
        let list = Value::Array(banks.into_iter().map(|(_, b)| b).collect());
        self.0.lists.put("banks", &list);
        Ok(list)
    }
}

/// GET /v1/enums: {name: [{value, label}]}
pub fn enums() -> Value {
    Value::Object(crate::enums::ENUMS.iter()
        .map(|e| (e.name.to_string(), e.options.iter().map(|(value, label)| json!({ "value": value, "label": label })).collect()))
        .collect())
}
