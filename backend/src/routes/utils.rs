use std::collections::HashMap;
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderValue, StatusCode, header},
    response::IntoResponse,
    routing::get,
};
use bytes::Bytes;
use reqwest::Client;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use utoipa::{IntoParams, ToSchema};

use crate::AppState;
use crate::catalog::{enums::all_enums_json, service_codes::{ServiceCode, find_service_code, search_service_codes}};
use crate::core::{
    auth::Caller,
    config::Settings,
    error::{AppError, AppResult},
    ids::{is_valid_cnpj, is_valid_state, is_valid_zip_code, normalize_cnpj, only_digits},
};

const DAY: Duration = Duration::from_secs(86_400);
const MAX_LOOKUP_BYTES: usize = 1 << 20;

struct TtlCache {
    ttl: Duration,
    entries: Mutex<HashMap<String, (Value, Instant)>>,
}

impl TtlCache {
    fn new(ttl: Duration) -> Self {
        Self {
            ttl,
            entries: Mutex::new(HashMap::new()),
        }
    }

    fn get(&self, key: &str) -> Option<Value> {
        let guard = self.entries.lock().ok()?;
        let (val, expires) = guard.get(key)?;
        if Instant::now() < *expires {
            Some(val.clone())
        } else {
            None
        }
    }

    fn put(&self, key: String, value: Value) {
        if let Ok(mut guard) = self.entries.lock() {
            if guard.len() >= 50_000 {
                guard.clear();
            }
            guard.insert(key, (value, Instant::now() + self.ttl));
        }
    }
}

/// Public Brazilian data lookups (BrasilAPI, ViaCEP fallback, IBGE) with per-instance TTL caches.
pub struct Lookups {
    http: Client,
    enabled: bool,
    brasil_api: String,
    via_cep: String,
    ibge: String,
    ceps: TtlCache,
    cnpjs: TtlCache,
    lists: TtlCache,
}

enum LookupErr {
    NotFound,
    Unavailable(String),
}

impl Lookups {
    pub fn from_settings(s: &Settings) -> Self {
        let http = Client::builder()
            .timeout(Duration::from_secs(5))
            .build()
            .expect("build lookup HTTP client");
        Self {
            http,
            enabled: s.external_lookups_enabled,
            brasil_api: s.brasil_api_url.trim_end_matches('/').to_string(),
            via_cep: s.via_cep_url.trim_end_matches('/').to_string(),
            ibge: s.ibge_url.trim_end_matches('/').to_string(),
            ceps: TtlCache::new(30 * DAY),
            cnpjs: TtlCache::new(7 * DAY),
            lists: TtlCache::new(30 * DAY),
        }
    }

    fn require_enabled(&self) -> AppResult<()> {
        if !self.enabled {
            return Err(AppError::problem(
                StatusCode::SERVICE_UNAVAILABLE,
                "lookups_disabled",
                "Consulta indisponível",
                "As consultas externas estão desligadas (EXTERNAL_LOOKUPS_ENABLED=false).",
            ));
        }
        Ok(())
    }

    async fn fetch_json(&self, url: &str) -> Result<Value, LookupErr> {
        let resp = self
            .http
            .get(url)
            .send()
            .await
            .map_err(|e| LookupErr::Unavailable(e.to_string()))?;
        let status = resp.status();
        if status == StatusCode::NOT_FOUND {
            return Err(LookupErr::NotFound);
        }
        if !status.is_success() {
            return Err(LookupErr::Unavailable(format!("{url} answered {status}")));
        }
        let bytes = resp
            .bytes()
            .await
            .map_err(|e| LookupErr::Unavailable(e.to_string()))?;
        let slice = if bytes.len() > MAX_LOOKUP_BYTES {
            &bytes[..MAX_LOOKUP_BYTES]
        } else {
            &bytes[..]
        };
        serde_json::from_slice(slice).map_err(|e| LookupErr::Unavailable(e.to_string()))
    }

    fn map_err(err: LookupErr, not_found_msg: &str) -> AppError {
        match err {
            LookupErr::NotFound => AppError::not_found_because(not_found_msg),
            LookupErr::Unavailable(msg) => {
                tracing::warn!(error = %msg, "external lookup failed");
                AppError::problem(
                    StatusCode::SERVICE_UNAVAILABLE,
                    "lookup_unavailable",
                    "Consulta indisponível",
                    "O serviço de consulta não respondeu. Tente de novo ou preencha os dados manualmente.",
                )
            }
        }
    }

    pub async fn cep(&self, cep: &str) -> AppResult<Value> {
        if let Some(hit) = self.ceps.get(cep) {
            return Ok(hit);
        }
        self.require_enabled()?;

        let brasil_url = format!("{}/cep/v2/{cep}", self.brasil_api);
        let address = match self.fetch_json(&brasil_url).await {
            Ok(brasil) => {
                let ibge = brasil
                    .get("ibge")
                    .and_then(|v| v.get("city"))
                    .and_then(val_text)
                    .and_then(|s| non_blank(&s));
                json!({
                    "zipCode": field_digits(&brasil, "cep"),
                    "street": field_blank(&brasil, "street"),
                    "district": field_blank(&brasil, "neighborhood"),
                    "city": field_blank(&brasil, "city"),
                    "cityIbgeCode": ibge,
                    "state": field_text(&brasil, "state"),
                })
            }
            Err(LookupErr::NotFound) => {
                return Err(AppError::not_found_because("CEP não encontrado."));
            }
            Err(LookupErr::Unavailable(err)) => {
                tracing::warn!(cep = %cep, error = %err, "BrasilAPI failed for CEP, trying ViaCEP");
                let via_url = format!("{}/ws/{cep}/json/", self.via_cep);
                let via = self
                    .fetch_json(&via_url)
                    .await
                    .map_err(|e| Self::map_err(e, "CEP não encontrado."))?;
                if via.get("erro").is_some_and(|v| !v.is_null() && v != &Value::Bool(false)) {
                    return Err(AppError::not_found_because("CEP não encontrado."));
                }
                json!({
                    "zipCode": field_digits(&via, "cep"),
                    "street": field_blank(&via, "logradouro"),
                    "district": field_blank(&via, "bairro"),
                    "city": field_blank(&via, "localidade"),
                    "cityIbgeCode": field_blank(&via, "ibge"),
                    "state": field_text(&via, "uf"),
                })
            }
        };

        self.ceps.put(cep.to_string(), address.clone());
        Ok(address)
    }

    pub async fn cnpj(&self, cnpj: &str) -> AppResult<Value> {
        if let Some(hit) = self.cnpjs.get(cnpj) {
            return Ok(hit);
        }
        self.require_enabled()?;

        let url = format!("{}/cnpj/v1/{cnpj}", self.brasil_api);
        let found = self
            .fetch_json(&url)
            .await
            .map_err(|e| Self::map_err(e, "CNPJ não encontrado."))?;

        let mut street = field_text(&found, "logradouro");
        if let (Some(kind), Some(st)) = (field_text(&found, "descricao_tipo_de_logradouro"), street.as_ref()) {
            if !st.to_uppercase().starts_with(&kind.to_uppercase()) {
                street = Some(format!("{kind} {st}"));
            }
        }
        let cnae = found.get("cnae_fiscal").and_then(|v| v.as_i64()).map(|code| {
            json!({
                "code": format!("{code:07}"),
                "description": field_blank(&found, "cnae_fiscal_descricao"),
            })
        });

        let data = json!({
            "cnpj": field_text(&found, "cnpj"),
            "legalName": field_blank(&found, "razao_social"),
            "tradeName": field_blank(&found, "nome_fantasia"),
            "status": field_blank(&found, "descricao_situacao_cadastral"),
            "openedAt": field_text(&found, "data_inicio_atividade"),
            "cnae": cnae,
            "email": field_blank(&found, "email"),
            "phone": field_digits(&found, "ddd_telefone_1"),
            "address": {
                "zipCode": field_digits(&found, "cep"),
                "street": street.as_deref().and_then(non_blank),
                "number": field_blank(&found, "numero"),
                "complement": field_blank(&found, "complemento"),
                "district": field_blank(&found, "bairro"),
                "city": field_blank(&found, "municipio"),
                "cityIbgeCode": field_text(&found, "codigo_municipio_ibge"),
                "state": field_text(&found, "uf"),
            }
        });

        self.cnpjs.put(cnpj.to_string(), data.clone());
        Ok(data)
    }

    pub async fn cities(&self, state: &str) -> AppResult<Value> {
        let key = format!("cities:{state}");
        if let Some(hit) = self.lists.get(&key) {
            return Ok(hit);
        }
        self.require_enabled()?;

        let url = format!("{}/api/v1/localidades/estados/{state}/municipios", self.ibge);
        let raw = self
            .fetch_json(&url)
            .await
            .map_err(|e| Self::map_err(e, "UF não encontrada."))?;

        let arr = raw.as_array().cloned().unwrap_or_default();
        let mut items: Vec<(String, Option<String>)> = arr
            .into_iter()
            .map(|c| {
                let id = c.get("id").and_then(val_text).unwrap_or_default();
                let name = field_text(&c, "nome");
                (id, name)
            })
            .collect();
        items.sort_by(|a, b| a.1.cmp(&b.1));

        let out = Value::Array(
            items
                .into_iter()
                .map(|(id, name)| json!({ "ibgeCode": id, "name": name }))
                .collect(),
        );
        self.lists.put(key, out.clone());
        Ok(out)
    }

    pub async fn banks(&self) -> AppResult<Value> {
        if let Some(hit) = self.lists.get("banks") {
            return Ok(hit);
        }
        self.require_enabled()?;

        let url = format!("{}/banks/v1", self.brasil_api);
        let raw = self
            .fetch_json(&url)
            .await
            .map_err(|e| Self::map_err(e, "Lista de bancos indisponível."))?;

        let arr = raw.as_array().cloned().unwrap_or_default();
        let mut list: Vec<(String, Option<String>, Option<String>, Option<String>)> = Vec::new();
        for b in arr {
            let Some(code_num) = b.get("code").and_then(|v| v.as_i64()) else {
                continue;
            };
            list.push((
                format!("{code_num:03}"),
                field_text(&b, "name"),
                field_text(&b, "fullName"),
                field_text(&b, "ispb"),
            ));
        }
        list.sort_by(|a, b| a.0.cmp(&b.0));

        let out = Value::Array(
            list.into_iter()
                .map(|(code, name, full_name, ispb)| {
                    json!({
                        "code": code,
                        "name": name,
                        "fullName": full_name,
                        "ispb": ispb,
                    })
                })
                .collect(),
        );
        self.lists.put("banks".to_string(), out.clone());
        Ok(out)
    }
}

fn val_text(v: &Value) -> Option<String> {
    match v {
        Value::String(s) => Some(s.clone()),
        Value::Number(n) => Some(n.to_string()),
        _ => None,
    }
}

fn field_text(obj: &Value, key: &str) -> Option<String> {
    obj.get(key).and_then(val_text)
}

fn non_blank(s: &str) -> Option<String> {
    let t = s.trim();
    if t.is_empty() { None } else { Some(t.to_string()) }
}

fn field_blank(obj: &Value, key: &str) -> Option<String> {
    field_text(obj, key).and_then(|s| non_blank(&s))
}

fn field_digits(obj: &Value, key: &str) -> Option<String> {
    field_text(obj, key).and_then(|s| only_digits(&s))
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct CitiesQuery {
    pub state: Option<String>,
}

#[derive(Debug, Deserialize, IntoParams)]
pub struct ServiceCodeQuery {
    pub q: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CepAddressResponse {
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
}

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/utils/cep/{cep}", get(lookup_cep))
        .route("/v1/utils/cnpj/{cnpj}", get(lookup_cnpj))
        .route("/v1/utils/ibge/cities", get(lookup_cities))
        .route("/v1/utils/banks", get(lookup_banks))
        .route("/v1/utils/service-codes", get(list_service_codes))
        .route("/v1/utils/service-codes/{code}", get(get_service_code))
        .route("/v1/enums", get(get_enums))
}

#[utoipa::path(
    get,
    path = "/v1/utils/cep/{cep}",
    tag = "utils",
    params(("cep" = String, Path, description = "CEP com 8 dígitos")),
    responses(
        (status = 200, description = "Endereço encontrado", body = CepAddressResponse),
        (status = 404, description = "CEP não encontrado"),
        (status = 422, description = "CEP inválido")
    )
)]
pub async fn lookup_cep(
    State(state): State<Arc<AppState>>,
    Path(cep): Path<String>,
) -> AppResult<Json<Value>> {
    let Some(digits) = only_digits(&cep) else {
        return Err(AppError::invalid("cep", "CEP deve ter 8 dígitos."));
    };
    if !is_valid_zip_code(&digits) {
        return Err(AppError::invalid("cep", "CEP deve ter 8 dígitos."));
    }
    let found = state.lookups.cep(&digits).await?;
    Ok(Json(found))
}

#[utoipa::path(
    get,
    path = "/v1/utils/cnpj/{cnpj}",
    tag = "utils",
    params(("cnpj" = String, Path, description = "CNPJ (numérico ou alfanumérico 2026)")),
    responses(
        (status = 200, description = "Dados do CNPJ"),
        (status = 404, description = "CNPJ não encontrado"),
        (status = 422, description = "CNPJ inválido")
    )
)]
pub async fn lookup_cnpj(
    State(state): State<Arc<AppState>>,
    Path(cnpj): Path<String>,
) -> AppResult<Json<Value>> {
    let normalized = normalize_cnpj(&cnpj);
    if !is_valid_cnpj(&normalized) {
        return Err(AppError::invalid("cnpj", "CNPJ inválido."));
    }
    let found = state.lookups.cnpj(&normalized).await?;
    Ok(Json(found))
}

#[utoipa::path(
    get,
    path = "/v1/utils/ibge/cities",
    tag = "utils",
    security(("bearerAuth" = [])),
    params(CitiesQuery),
    responses((status = 200, description = "Municípios do estado (IBGE)"))
)]
pub async fn lookup_cities(
    _caller: Caller,
    State(state): State<Arc<AppState>>,
    Query(query): Query<CitiesQuery>,
) -> AppResult<Json<Value>> {
    let uf = query.state.unwrap_or_default().trim().to_ascii_uppercase();
    if !is_valid_state(&uf) {
        return Err(AppError::invalid("state", "UF inválida."));
    }
    let found = state.lookups.cities(&uf).await?;
    Ok(Json(found))
}

#[utoipa::path(
    get,
    path = "/v1/utils/banks",
    tag = "utils",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Lista de bancos (COMPE)"))
)]
pub async fn lookup_banks(
    _caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<Value>> {
    let found = state.lookups.banks().await?;
    Ok(Json(found))
}

#[utoipa::path(
    get,
    path = "/v1/utils/service-codes",
    tag = "utils",
    security(("bearerAuth" = [])),
    params(ServiceCodeQuery),
    responses((status = 200, description = "Códigos de tributação nacional NFS-e", body = [ServiceCode]))
)]
pub async fn list_service_codes(
    _caller: Caller,
    Query(query): Query<ServiceCodeQuery>,
) -> AppResult<Json<Vec<ServiceCode>>> {
    let q = query.q.unwrap_or_default();
    Ok(Json(search_service_codes(&q, 20)))
}

#[utoipa::path(
    get,
    path = "/v1/utils/service-codes/{code}",
    tag = "utils",
    security(("bearerAuth" = [])),
    params(("code" = String, Path, description = "Código de serviço (com ou sem pontos)")),
    responses(
        (status = 200, description = "Código encontrado", body = ServiceCode),
        (status = 404, description = "Não encontrado")
    )
)]
pub async fn get_service_code(
    _caller: Caller,
    Path(code): Path<String>,
) -> AppResult<Json<ServiceCode>> {
    let found = find_service_code(&code).ok_or_else(AppError::not_found)?;
    Ok(Json(found))
}

static ENUMS_JSON: OnceLock<Bytes> = OnceLock::new();

#[utoipa::path(
    get,
    path = "/v1/enums",
    tag = "utils",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Todos os enums da API com labels pt-BR"))
)]
pub async fn get_enums(_caller: Caller) -> impl IntoResponse {
    let bytes = ENUMS_JSON
        .get_or_init(|| {
            Bytes::from(
                serde_json::to_vec(&all_enums_json()).expect("serialize static enums catalog"),
            )
        })
        .clone();
    (
        [(
            header::CONTENT_TYPE,
            HeaderValue::from_static("application/json"),
        )],
        bytes,
    )
}
