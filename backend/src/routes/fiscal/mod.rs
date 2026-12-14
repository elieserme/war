//! Fiscal settings, stored fiscal documents & events (WITHOUT ACBr API calls).
//!
//! Per user requirement, external ACBr API calls are intentionally NOT implemented because
//! another NF-e/NFS-e emission system will be integrated later. Settings, stored documents,
//! events, and S3-stored PDF/XML downloads remain fully operational, while ACBr-bound
//! emission/certificate/city-sync endpoints return `503 fiscal_unavailable`.

use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, QueryBuilder};
use utoipa::{IntoParams, ToSchema};
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::{Caller, PlatformCaller},
    error::{AppError, AppResult, ValidationErrors},
    ids::now_utc,
    mail::Mailer,
    pagination::{PageQuery, PageResponse},
};
use crate::routes::finance::service::scale2;

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        // Company fiscal settings & prefecture credentials
        .route(
            "/v1/fiscal/settings",
            get(get_fiscal_settings).put(put_fiscal_settings),
        )
        .route(
            "/v1/fiscal/certificate",
            put(acbr_disabled_company).delete(acbr_disabled_company),
        )
        .route(
            "/v1/fiscal/prefecture-credentials",
            put(put_prefecture_credentials),
        )
        .route("/v1/fiscal/cities/{ibge}", get(acbr_disabled_company))
        // Company fiscal documents & events
        .route("/v1/service-orders/{id}/nfse", post(acbr_disabled_company))
        .route("/v1/service-orders/{id}/nfe", post(acbr_disabled_company))
        .route("/v1/sales-orders/{id}/nfe", post(acbr_disabled_company))
        .route("/v1/fiscal-documents", get(list_fiscal_documents))
        .route("/v1/fiscal-documents/{id}", get(get_fiscal_document))
        .route(
            "/v1/fiscal-documents/{id}/refresh",
            post(acbr_disabled_company),
        )
        .route(
            "/v1/fiscal-documents/{id}/cancel",
            post(acbr_disabled_company),
        )
        .route(
            "/v1/fiscal-documents/{id}/email",
            post(email_fiscal_document),
        )
        .route("/v1/fiscal-documents/{id}/pdf", get(get_fiscal_document_pdf))
        .route("/v1/fiscal-documents/{id}/xml", get(get_fiscal_document_xml))
        .route(
            "/v1/fiscal-documents/{id}/correction",
            post(acbr_disabled_company),
        )
        .route("/v1/fiscal-events", get(list_fiscal_events))
        .route("/v1/fiscal-events/{id}", get(get_fiscal_event))
        .route(
            "/v1/fiscal-events/inutilization",
            post(acbr_disabled_company),
        )
        // Platform fiscal settings & documents
        .route(
            "/v1/platform/fiscal/settings",
            get(get_platform_fiscal_settings).put(put_platform_fiscal_settings),
        )
        .route(
            "/v1/platform/fiscal/certificate",
            put(acbr_disabled_platform).delete(acbr_disabled_platform),
        )
        .route(
            "/v1/platform/fiscal-documents",
            get(list_platform_fiscal_documents),
        )
        .route(
            "/v1/platform/fiscal-documents/{id}",
            get(get_platform_fiscal_document),
        )
        .route(
            "/v1/platform/fiscal-documents/{id}/refresh",
            post(acbr_disabled_platform),
        )
        .route(
            "/v1/platform/fiscal-documents/{id}/cancel",
            post(acbr_disabled_platform),
        )
        .route(
            "/v1/platform/fiscal-documents/{id}/pdf",
            get(get_platform_fiscal_document_pdf),
        )
        .route(
            "/v1/platform/fiscal-documents/{id}/xml",
            get(get_platform_fiscal_document_xml),
        )
        .route(
            "/v1/platform/invoices/{id}/nfse",
            post(acbr_disabled_platform),
        )
        // Billing invoice NFS-e downloads for company
        .route(
            "/v1/billing/invoices/{id}/nfse/pdf",
            get(get_invoice_nfse_pdf),
        )
        .route(
            "/v1/billing/invoices/{id}/nfse/xml",
            get(get_invoice_nfse_xml),
        )
}

fn fiscal_unavailable() -> AppError {
    AppError::problem(
        StatusCode::SERVICE_UNAVAILABLE,
        "fiscal_unavailable",
        "Emissão fiscal indisponível",
        "A emissão fiscal externa não está habilitada nesta API; utilize o novo emissor fiscal.",
    )
}

async fn acbr_disabled_company(caller: Caller) -> AppResult<Response> {
    let _ = caller.active_company()?;
    Err(fiscal_unavailable())
}

async fn acbr_disabled_platform(caller: PlatformCaller) -> AppResult<Response> {
    caller.require_operator()?;
    Err(fiscal_unavailable())
}

fn crt_of(regime: &str) -> i32 {
    match regime {
        "simples_nacional" => 1,
        "simples_excesso" => 2,
        "mei" => 4,
        _ => 3,
    }
}

// ---------------------------------------------------------------------------
// Company Fiscal Settings
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, FromRow)]
struct FiscalSettingsRow {
    nfe_enabled: bool,
    nfe_environment: String,
    nfe_series: i16,
    nfe_next_number_homologacao: i32,
    nfe_next_number_producao: i32,
    nfe_operation_nature: String,
    nfe_cfop_internal: String,
    nfe_cfop_interstate: String,
    nfe_additional_info: Option<String>,
    nfse_enabled: bool,
    nfse_environment: String,
    nfse_provider: Option<String>,
    nfse_city_environments: Vec<String>,
    nfse_city_credentials: Vec<String>,
    nfse_national_code: Option<String>,
    nfse_municipal_code: Option<String>,
    nfse_iss_rate: Option<Decimal>,
    nfse_special_regime: i16,
    nfse_prefecture_sealed: Option<String>,
    certificate_subject: Option<String>,
    certificate_cnpj: Option<String>,
    certificate_issuer: Option<String>,
    certificate_serial: Option<String>,
    certificate_thumbprint: Option<String>,
    certificate_valid_from: Option<DateTime<Utc>>,
    certificate_valid_until: Option<DateTime<Utc>>,
    certificate_uploaded_at: Option<DateTime<Utc>>,
    acbr_synced_at: Option<DateTime<Utc>>,
}

impl Default for FiscalSettingsRow {
    fn default() -> Self {
        Self {
            nfe_enabled: false,
            nfe_environment: "homologacao".into(),
            nfe_series: 1,
            nfe_next_number_homologacao: 1,
            nfe_next_number_producao: 1,
            nfe_operation_nature: "Venda de mercadoria".into(),
            nfe_cfop_internal: "5102".into(),
            nfe_cfop_interstate: "6102".into(),
            nfe_additional_info: None,
            nfse_enabled: false,
            nfse_environment: "homologacao".into(),
            nfse_provider: None,
            nfse_city_environments: Vec::new(),
            nfse_city_credentials: Vec::new(),
            nfse_national_code: None,
            nfse_municipal_code: None,
            nfse_iss_rate: None,
            nfse_special_regime: 0,
            nfse_prefecture_sealed: None,
            certificate_subject: None,
            certificate_cnpj: None,
            certificate_issuer: None,
            certificate_serial: None,
            certificate_thumbprint: None,
            certificate_valid_from: None,
            certificate_valid_until: None,
            certificate_uploaded_at: None,
            acbr_synced_at: None,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct NFeSettingsInput {
    #[serde(default)]
    pub enabled: bool,
    pub environment: Option<String>,
    pub series: Option<i16>,
    pub next_number_homologacao: Option<i32>,
    pub next_number_producao: Option<i32>,
    pub operation_nature: Option<String>,
    pub cfop_internal: Option<String>,
    pub cfop_interstate: Option<String>,
    pub additional_info: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct NFSeSettingsInput {
    #[serde(default)]
    pub enabled: bool,
    pub environment: Option<String>,
    pub national_code: Option<String>,
    pub municipal_code: Option<String>,
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub iss_rate: Option<Decimal>,
    pub special_regime: Option<i16>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FiscalSettingsInput {
    pub nfe: Option<NFeSettingsInput>,
    pub nfse: Option<NFSeSettingsInput>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PrefectureCredentialsInput {
    pub login: Option<String>,
    pub password: Option<String>,
    pub token: Option<String>,
}

#[derive(Debug, FromRow)]
struct CompanyFiscalInfo {
    tax_regime: String,
    email: Option<String>,
    street: Option<String>,
    number: Option<String>,
    district: Option<String>,
    zip_code: Option<String>,
    city_ibge_code: Option<String>,
    state: Option<String>,
    state_registration: Option<String>,
    municipal_registration: Option<String>,
}

fn build_settings_json(c: &CompanyFiscalInfo, s: &FiscalSettingsRow) -> Value {
    let now = now_utc();
    let mut missing = Vec::new();
    if c.email.as_deref().map(str::trim).unwrap_or("").is_empty() {
        missing.push("email");
    }
    let addr_fields = [
        &c.street,
        &c.number,
        &c.district,
        &c.zip_code,
        &c.city_ibge_code,
        &c.state,
    ];
    if addr_fields
        .iter()
        .any(|f| f.as_deref().map(str::trim).unwrap_or("").is_empty())
    {
        missing.push("address");
    }
    if s.nfe_enabled {
        if c.state_registration
            .as_deref()
            .map(str::trim)
            .unwrap_or("")
            .is_empty()
        {
            missing.push("stateRegistration");
        }
        if crt_of(&c.tax_regime) == 3 {
            missing.push("taxRegime");
        }
    }
    if s.nfse_enabled {
        if c.municipal_registration
            .as_deref()
            .map(str::trim)
            .unwrap_or("")
            .is_empty()
        {
            missing.push("municipalRegistration");
        }
        if s.nfse_national_code
            .as_deref()
            .map(str::trim)
            .unwrap_or("")
            .is_empty()
        {
            missing.push("nationalCode");
        }
        if !s.nfse_city_credentials.is_empty() && s.nfse_prefecture_sealed.is_none() {
            missing.push("prefectureCredentials");
        }
    }
    match s.certificate_valid_until {
        None => missing.push("certificate"),
        Some(until) if now >= until => missing.push("certificateExpired"),
        _ => {}
    }

    let cert = s.certificate_valid_until.map(|until| {
        let days_left = ((until - now).num_seconds() as f64 / 86400.0).ceil() as i64;
        json!({
            "subject": s.certificate_subject,
            "cnpj": s.certificate_cnpj,
            "issuer": s.certificate_issuer,
            "serialNumber": s.certificate_serial,
            "thumbprint": s.certificate_thumbprint,
            "validFrom": s.certificate_valid_from,
            "validUntil": until,
            "daysLeft": days_left,
            "expired": now >= until,
            "uploadedAt": s.certificate_uploaded_at
        })
    });

    json!({
        "available": false,
        "nfe": {
            "enabled": s.nfe_enabled,
            "environment": s.nfe_environment,
            "series": s.nfe_series,
            "nextNumberHomologacao": s.nfe_next_number_homologacao,
            "nextNumberProducao": s.nfe_next_number_producao,
            "operationNature": s.nfe_operation_nature,
            "cfopInternal": s.nfe_cfop_internal,
            "cfopInterstate": s.nfe_cfop_interstate,
            "additionalInfo": s.nfe_additional_info,
            "crt": crt_of(&c.tax_regime)
        },
        "nfse": {
            "enabled": s.nfse_enabled,
            "environment": s.nfse_environment,
            "nationalCode": s.nfse_national_code,
            "municipalCode": s.nfse_municipal_code,
            "issRate": s.nfse_iss_rate.map(|v| format!("{:.2}", scale2(v))),
            "specialRegime": s.nfse_special_regime,
            "provider": s.nfse_provider,
            "cityEnvironments": s.nfse_city_environments,
            "cityCredentials": s.nfse_city_credentials,
            "prefectureCredentialsSet": s.nfse_prefecture_sealed.is_some()
        },
        "certificate": cert,
        "syncedAt": s.acbr_synced_at,
        "missing": missing
    })
}

async fn load_fiscal_settings(
    pool: &sqlx::PgPool,
    tenant: &str,
) -> AppResult<(CompanyFiscalInfo, FiscalSettingsRow)> {
    let comp: CompanyFiscalInfo = sqlx::query_as(
        r#"
        SELECT tax_regime, email, street, number, district, zip_code, city_ibge_code, state,
               state_registration, municipal_registration
        FROM public.company WHERE id = $1
        "#,
    )
    .bind(tenant)
    .fetch_optional(pool)
    .await?
    .ok_or_else(AppError::not_found)?;

    let row: Option<FiscalSettingsRow> = sqlx::query_as(
        r#"
        SELECT nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao, nfe_next_number_producao,
               nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate, nfe_additional_info,
               nfse_enabled, nfse_environment, nfse_provider, nfse_city_environments, nfse_city_credentials,
               nfse_national_code, nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
               nfse_prefecture_sealed, certificate_subject, certificate_cnpj, certificate_issuer,
               certificate_serial, certificate_thumbprint, certificate_valid_from, certificate_valid_until,
               certificate_uploaded_at, acbr_synced_at
        FROM public.fiscal_settings
        WHERE tenant_id = $1
        "#,
    )
    .bind(tenant)
    .fetch_optional(pool)
    .await?;

    Ok((comp, row.unwrap_or_default()))
}

#[utoipa::path(
    get,
    path = "/v1/fiscal/settings",
    tag = "Fiscal",
    responses((status = 200, body = Value)),
    security(("Bearer" = []))
)]
pub async fn get_fiscal_settings(
    State(state): State<Arc<AppState>>,
    caller: Caller,
) -> AppResult<Json<Value>> {
    let tenant = caller.allow("fiscal.read")?;
    let (comp, settings) = load_fiscal_settings(&state.db, tenant).await?;
    Ok(Json(build_settings_json(&comp, &settings)))
}

#[utoipa::path(
    put,
    path = "/v1/fiscal/settings",
    tag = "Fiscal",
    request_body = FiscalSettingsInput,
    responses((status = 200, body = Value)),
    security(("Bearer" = []))
)]
pub async fn put_fiscal_settings(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<FiscalSettingsInput>,
) -> AppResult<Json<Value>> {
    let tenant = caller.allow("fiscal.manage")?;
    caller.require_writable()?;

    let (comp, mut s) = load_fiscal_settings(&state.db, tenant).await?;
    let mut errs = ValidationErrors::default();

    if let Some(nfe) = input.nfe {
        s.nfe_enabled = nfe.enabled;
        if let Some(env) = nfe.environment {
            if !matches!(env.as_str(), "homologacao" | "producao") {
                errs.add("nfe.environment", "Use homologacao ou producao.");
            } else {
                s.nfe_environment = env;
            }
        }
        if let Some(ser) = nfe.series {
            if !(1..=999).contains(&ser) {
                errs.add("nfe.series", "Série entre 1 e 999.");
            } else {
                s.nfe_series = ser;
            }
        }
        if let Some(nh) = nfe.next_number_homologacao {
            if nh < 1 {
                errs.add("nfe.nextNumberHomologacao", "Deve ser >= 1.");
            } else {
                s.nfe_next_number_homologacao = nh;
            }
        }
        if let Some(np) = nfe.next_number_producao {
            if np < 1 {
                errs.add("nfe.nextNumberProducao", "Deve ser >= 1.");
            } else {
                s.nfe_next_number_producao = np;
            }
        }
        if let Some(nat) = nfe.operation_nature {
            let t = nat.trim();
            if t.is_empty() || t.chars().count() > 60 {
                errs.add("nfe.operationNature", "Natureza da operação até 60 caracteres.");
            } else {
                s.nfe_operation_nature = t.to_string();
            }
        }
        if let Some(cfop) = nfe.cfop_internal {
            if cfop.len() != 4 || !cfop.bytes().all(|b| b.is_ascii_digit()) {
                errs.add("nfe.cfopInternal", "CFOP deve ter 4 dígitos.");
            } else {
                s.nfe_cfop_internal = cfop;
            }
        }
        if let Some(cfop) = nfe.cfop_interstate {
            if cfop.len() != 4 || !cfop.bytes().all(|b| b.is_ascii_digit()) {
                errs.add("nfe.cfopInterstate", "CFOP deve ter 4 dígitos.");
            } else {
                s.nfe_cfop_interstate = cfop;
            }
        }
        s.nfe_additional_info = nfe
            .additional_info
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(ToOwned::to_owned);
    }

    if let Some(nfse) = input.nfse {
        s.nfse_enabled = nfse.enabled;
        if let Some(env) = nfse.environment {
            if !matches!(env.as_str(), "homologacao" | "producao") {
                errs.add("nfse.environment", "Use homologacao ou producao.");
            } else {
                s.nfse_environment = env;
            }
        }
        s.nfse_national_code = nfse
            .national_code
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(ToOwned::to_owned);
        s.nfse_municipal_code = nfse
            .municipal_code
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(ToOwned::to_owned);
        if let Some(rate) = nfse.iss_rate {
            if rate < Decimal::ZERO || rate > Decimal::from(100) {
                errs.add("nfse.issRate", "Alíquota ISS entre 0 e 100.");
            } else {
                s.nfse_iss_rate = Some(scale2(rate));
            }
        } else {
            s.nfse_iss_rate = None;
        }
        if let Some(sr) = nfse.special_regime {
            s.nfse_special_regime = sr;
        }
    }
    errs.check()?;

    let now = now_utc();
    sqlx::query(
        r#"
        INSERT INTO public.fiscal_settings (
            tenant_id, nfe_enabled, nfe_environment, nfe_series, nfe_next_number_homologacao,
            nfe_next_number_producao, nfe_operation_nature, nfe_cfop_internal, nfe_cfop_interstate,
            nfe_additional_info, nfse_enabled, nfse_environment, nfse_national_code,
            nfse_municipal_code, nfse_iss_rate, nfse_special_regime,
            created_at, created_by, updated_at, updated_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $17, $18)
        ON CONFLICT (tenant_id) DO UPDATE SET
            nfe_enabled = EXCLUDED.nfe_enabled,
            nfe_environment = EXCLUDED.nfe_environment,
            nfe_series = EXCLUDED.nfe_series,
            nfe_next_number_homologacao = EXCLUDED.nfe_next_number_homologacao,
            nfe_next_number_producao = EXCLUDED.nfe_next_number_producao,
            nfe_operation_nature = EXCLUDED.nfe_operation_nature,
            nfe_cfop_internal = EXCLUDED.nfe_cfop_internal,
            nfe_cfop_interstate = EXCLUDED.nfe_cfop_interstate,
            nfe_additional_info = EXCLUDED.nfe_additional_info,
            nfse_enabled = EXCLUDED.nfse_enabled,
            nfse_environment = EXCLUDED.nfse_environment,
            nfse_national_code = EXCLUDED.nfse_national_code,
            nfse_municipal_code = EXCLUDED.nfse_municipal_code,
            nfse_iss_rate = EXCLUDED.nfse_iss_rate,
            nfse_special_regime = EXCLUDED.nfse_special_regime,
            updated_at = EXCLUDED.updated_at,
            updated_by = EXCLUDED.updated_by
        "#,
    )
    .bind(tenant)
    .bind(s.nfe_enabled)
    .bind(&s.nfe_environment)
    .bind(s.nfe_series)
    .bind(s.nfe_next_number_homologacao)
    .bind(s.nfe_next_number_producao)
    .bind(&s.nfe_operation_nature)
    .bind(&s.nfe_cfop_internal)
    .bind(&s.nfe_cfop_interstate)
    .bind(&s.nfe_additional_info)
    .bind(s.nfse_enabled)
    .bind(&s.nfse_environment)
    .bind(&s.nfse_national_code)
    .bind(&s.nfse_municipal_code)
    .bind(s.nfse_iss_rate)
    .bind(s.nfse_special_regime)
    .bind(now)
    .bind(caller.user_id)
    .execute(&state.db)
    .await?;

    Ok(Json(build_settings_json(&comp, &s)))
}

#[utoipa::path(
    put,
    path = "/v1/fiscal/prefecture-credentials",
    tag = "Fiscal",
    request_body = PrefectureCredentialsInput,
    responses((status = 200, body = Value)),
    security(("Bearer" = []))
)]
pub async fn put_prefecture_credentials(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<PrefectureCredentialsInput>,
) -> AppResult<Json<Value>> {
    let tenant = caller.allow("fiscal.manage")?;
    caller.require_writable()?;
    let payload = json!({
        "login": input.login.unwrap_or_default().trim().to_string(),
        "password": input.password.unwrap_or_default(),
        "token": input.token.unwrap_or_default().trim().to_string(),
    });
    let sealed = state
        .sealer
        .seal(&payload.to_string())
        .map_err(AppError::Internal)?;
    let now = now_utc();

    sqlx::query(
        r#"
        INSERT INTO public.fiscal_settings (tenant_id, nfse_prefecture_sealed, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, $4, $3, $4)
        ON CONFLICT (tenant_id) DO UPDATE SET
            nfse_prefecture_sealed = EXCLUDED.nfse_prefecture_sealed,
            updated_at = EXCLUDED.updated_at,
            updated_by = EXCLUDED.updated_by
        "#,
    )
    .bind(tenant)
    .bind(&sealed)
    .bind(now)
    .bind(caller.user_id)
    .execute(&state.db)
    .await?;

    let (comp, settings) = load_fiscal_settings(&state.db, tenant).await?;
    Ok(Json(build_settings_json(&comp, &settings)))
}

// ---------------------------------------------------------------------------
// Stored Fiscal Documents & Events (Read & S3 Downloads)
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FiscalDocumentView {
    pub id: Uuid,
    pub kind: String,
    pub environment: String,
    pub source_type: String,
    pub source_id: Uuid,
    pub source_code: String,
    pub status: String,
    pub series: Option<String>,
    pub number: Option<String>,
    pub access_key: Option<String>,
    pub verification_code: Option<String>,
    pub link_url: Option<String>,
    pub customer_name: Option<String>,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub amount: Decimal,
    pub messages: Value,
    pub issued_at: Option<DateTime<Utc>>,
    pub authorized_at: Option<DateTime<Utc>>,
    pub cancel_reason: Option<String>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub created_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Deserialize, IntoParams)]
#[serde(rename_all = "camelCase")]
pub struct FiscalDocumentsQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub kind: Option<String>,
    pub status: Option<String>,
    pub source_id: Option<Uuid>,
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-documents",
    tag = "Fiscal",
    params(FiscalDocumentsQuery),
    responses((status = 200, body = Vec<FiscalDocumentView>)),
    security(("Bearer" = []))
)]
pub async fn list_fiscal_documents(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<FiscalDocumentsQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("fiscal.read")?;
    let (page, size) = PageQuery::of(query.page, query.size).resolve()?;

    let mut count_qb: QueryBuilder<Postgres> =
        QueryBuilder::new("SELECT COUNT(*) FROM public.fiscal_document WHERE tenant_id = ");
    count_qb.push_bind(tenant);
    if let Some(ref k) = query.kind {
        count_qb.push(" AND kind = ");
        count_qb.push_bind(k.clone());
    }
    if let Some(ref st) = query.status {
        count_qb.push(" AND status = ");
        count_qb.push_bind(st.clone());
    }
    if let Some(sid) = query.source_id {
        count_qb.push(" AND source_id = ");
        count_qb.push_bind(sid);
    }
    let total: i64 = count_qb.build_query_scalar().fetch_one(&state.db).await?;

    let mut qb: QueryBuilder<Postgres> = QueryBuilder::new(
        r#"
        SELECT id, kind, environment, source_type, source_id, source_code, status,
               series, number, access_key, verification_code, link_url, customer_name,
               amount, messages, issued_at, authorized_at, cancel_reason, cancelled_at, created_at
        FROM public.fiscal_document
        WHERE tenant_id = "#,
    );
    qb.push_bind(tenant);
    if let Some(ref k) = query.kind {
        qb.push(" AND kind = ");
        qb.push_bind(k.clone());
    }
    if let Some(ref st) = query.status {
        qb.push(" AND status = ");
        qb.push_bind(st.clone());
    }
    if let Some(sid) = query.source_id {
        qb.push(" AND source_id = ");
        qb.push_bind(sid);
    }
    qb.push(" ORDER BY created_at DESC, id DESC LIMIT ");
    qb.push_bind(size);
    qb.push(" OFFSET ");
    qb.push_bind(page * size);

    let items: Vec<FiscalDocumentView> = qb.build_query_as().fetch_all(&state.db).await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/fiscal-documents").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-documents/{id}",
    tag = "Fiscal",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FiscalDocumentView)),
    security(("Bearer" = []))
)]
pub async fn get_fiscal_document(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FiscalDocumentView>> {
    let tenant = caller.allow("fiscal.read")?;
    let row: FiscalDocumentView = sqlx::query_as(
        r#"
        SELECT id, kind, environment, source_type, source_id, source_code, status,
               series, number, access_key, verification_code, link_url, customer_name,
               amount, messages, issued_at, authorized_at, cancel_reason, cancelled_at, created_at
        FROM public.fiscal_document
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

async fn serve_stored_file(
    state: &AppState,
    path: Option<String>,
    content_type: &'static str,
    filename: String,
) -> AppResult<Response> {
    let Some(key) = path else {
        return Err(AppError::not_found_because(
            "Arquivo fiscal ainda não disponível.",
        ));
    };
    let bytes = state
        .images
        .storage
        .get(&key)
        .await
        .map_err(AppError::Internal)?
        .ok_or_else(|| AppError::not_found_because("Arquivo fiscal não encontrado no storage."))?;
    let mut headers = HeaderMap::new();
    headers.insert(header::CONTENT_TYPE, HeaderValue::from_static(content_type));
    if let Ok(cd) = HeaderValue::from_str(&format!("inline; filename=\"{filename}\"")) {
        headers.insert(header::CONTENT_DISPOSITION, cd);
    }
    Ok((StatusCode::OK, headers, bytes).into_response())
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-documents/{id}/pdf",
    tag = "Fiscal",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("Bearer" = []))
)]
pub async fn get_fiscal_document_pdf(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("fiscal.read")?;
    let row: Option<(String, Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT kind, number, pdf_path FROM public.fiscal_document WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    let Some((kind, number, pdf_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        pdf_path,
        "application/pdf",
        format!("{kind}-{}.pdf", number.unwrap_or_else(|| id.to_string())),
    )
    .await
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-documents/{id}/xml",
    tag = "Fiscal",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("Bearer" = []))
)]
pub async fn get_fiscal_document_xml(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("fiscal.read")?;
    let row: Option<(String, Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT kind, number, xml_path FROM public.fiscal_document WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    let Some((kind, number, xml_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        xml_path,
        "application/xml; charset=UTF-8",
        format!("{kind}-{}.xml", number.unwrap_or_else(|| id.to_string())),
    )
    .await
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct EmailFiscalDocInput {
    pub email: String,
}

#[utoipa::path(
    post,
    path = "/v1/fiscal-documents/{id}/email",
    tag = "Fiscal",
    params(("id" = Uuid, Path)),
    request_body = EmailFiscalDocInput,
    responses((status = 204)),
    security(("Bearer" = []))
)]
pub async fn email_fiscal_document(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<EmailFiscalDocInput>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("fiscal.issue")?;
    let email = input.email.trim().to_lowercase();
    if email.is_empty() || !email.contains('@') {
        return Err(AppError::invalid("email", "Informe um e-mail válido."));
    }
    let row: Option<(String, String, Option<String>, Option<String>, Option<String>)> =
        sqlx::query_as(
            "SELECT kind, status, number, pdf_path, xml_path FROM public.fiscal_document WHERE tenant_id = $1 AND id = $2",
        )
        .bind(tenant)
        .bind(id)
        .fetch_optional(&state.db)
        .await?;
    let Some((kind, status, number, pdf_path, xml_path)) = row else {
        return Err(AppError::not_found());
    };
    if status != "authorized" {
        return Err(AppError::invalid_status(&status, "enviar por e-mail"));
    }
    Mailer::enqueue(
        &state.db,
        Some(tenant),
        &email,
        "fiscal_document",
        &json!({
            "kind": kind.to_uppercase(),
            "number": number.unwrap_or_default(),
            "pdfUrl": pdf_path.as_deref().map(|p| state.images.presigned(p)),
            "xmlUrl": xml_path.as_deref().map(|p| state.images.presigned(p)),
        }),
    )
    .await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct FiscalEventView {
    pub id: Uuid,
    pub kind: String,
    pub environment: String,
    pub document_id: Option<Uuid>,
    pub sequence: Option<i16>,
    pub series: Option<i16>,
    pub number_start: Option<i32>,
    pub number_end: Option<i32>,
    pub year: Option<i16>,
    pub text: String,
    pub status: String,
    pub protocol: Option<String>,
    pub messages: Value,
    pub created_at: DateTime<Utc>,
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-events",
    tag = "Fiscal",
    params(PageQuery),
    responses((status = 200, body = Vec<FiscalEventView>)),
    security(("Bearer" = []))
)]
pub async fn list_fiscal_events(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = caller.allow("fiscal.read")?;
    let (page, size) = query.resolve()?;
    let total: i64 =
        sqlx::query_scalar("SELECT COUNT(*) FROM public.fiscal_event WHERE tenant_id = $1")
            .bind(tenant)
            .fetch_one(&state.db)
            .await?;
    let items: Vec<FiscalEventView> = sqlx::query_as(
        r#"
        SELECT id, kind, environment, document_id, sequence, series, number_start, number_end,
               year, text, status, protocol, messages, created_at
        FROM public.fiscal_event
        WHERE tenant_id = $1
        ORDER BY created_at DESC, id DESC
        LIMIT $2 OFFSET $3
        "#,
    )
    .bind(tenant)
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;
    Ok(PageResponse::new(items, page, size, total, "/v1/fiscal-events").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/fiscal-events/{id}",
    tag = "Fiscal",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = FiscalEventView)),
    security(("Bearer" = []))
)]
pub async fn get_fiscal_event(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<FiscalEventView>> {
    let tenant = caller.allow("fiscal.read")?;
    let row: FiscalEventView = sqlx::query_as(
        r#"
        SELECT id, kind, environment, document_id, sequence, series, number_start, number_end,
               year, text, status, protocol, messages, created_at
        FROM public.fiscal_event
        WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

// ---------------------------------------------------------------------------
// Platform Fiscal Settings & Stored Documents
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Serialize, Deserialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformFiscalSettingsView {
    pub cnpj: Option<String>,
    pub legal_name: Option<String>,
    pub trade_name: Option<String>,
    pub municipal_registration: Option<String>,
    pub tax_regime: String,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
    pub nfse_enabled: bool,
    pub nfse_environment: String,
    pub nfse_national_code: Option<String>,
    pub nfse_municipal_code: Option<String>,
    #[serde(default, with = "rust_decimal::serde::str_option")]
    #[schema(value_type = Option<String>)]
    pub nfse_iss_rate: Option<Decimal>,
    pub nfse_special_regime: i16,
    pub nfse_description: Option<String>,
}

impl Default for PlatformFiscalSettingsView {
    fn default() -> Self {
        Self {
            cnpj: None,
            legal_name: None,
            trade_name: None,
            municipal_registration: None,
            tax_regime: "simples_nacional".into(),
            email: None,
            phone: None,
            zip_code: None,
            street: None,
            number: None,
            complement: None,
            district: None,
            city: None,
            city_ibge_code: None,
            state: None,
            nfse_enabled: false,
            nfse_environment: "homologacao".into(),
            nfse_national_code: None,
            nfse_municipal_code: None,
            nfse_iss_rate: None,
            nfse_special_regime: 0,
            nfse_description: None,
        }
    }
}

#[utoipa::path(
    get,
    path = "/v1/platform/fiscal/settings",
    tag = "platform",
    responses((status = 200, body = Value)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_fiscal_settings(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<Value>> {
    caller.require_operator()?;
    let row: Option<PlatformFiscalSettingsView> = sqlx::query_as(
        r#"
        SELECT cnpj, legal_name, trade_name, municipal_registration, tax_regime, email, phone,
               zip_code, street, number, complement, district, city, city_ibge_code, state,
               nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code,
               nfse_iss_rate, nfse_special_regime, nfse_description
        FROM public.platform_fiscal_settings WHERE id = 1
        "#,
    )
    .fetch_optional(&state.db)
    .await?;
    let s = row.unwrap_or_default();
    Ok(Json(json!({
        "available": false,
        "settings": s,
        "certificate": null
    })))
}

#[utoipa::path(
    put,
    path = "/v1/platform/fiscal/settings",
    tag = "platform",
    request_body = PlatformFiscalSettingsView,
    responses((status = 200, body = Value)),
    security(("platformAuth" = []))
)]
pub async fn put_platform_fiscal_settings(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Json(input): Json<PlatformFiscalSettingsView>,
) -> AppResult<Json<Value>> {
    caller.require_operator()?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    sqlx::query(
        r#"
        INSERT INTO public.platform_fiscal_settings (
            id, cnpj, legal_name, trade_name, municipal_registration, tax_regime, email, phone,
            zip_code, street, number, complement, district, city, city_ibge_code, state,
            nfse_enabled, nfse_environment, nfse_national_code, nfse_municipal_code,
            nfse_iss_rate, nfse_special_regime, nfse_description, updated_at, updated_by
        )
        VALUES (1, $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20, $21, $22, $23, $24)
        ON CONFLICT (id) DO UPDATE SET
            cnpj = EXCLUDED.cnpj,
            legal_name = EXCLUDED.legal_name,
            trade_name = EXCLUDED.trade_name,
            municipal_registration = EXCLUDED.municipal_registration,
            tax_regime = EXCLUDED.tax_regime,
            email = EXCLUDED.email,
            phone = EXCLUDED.phone,
            zip_code = EXCLUDED.zip_code,
            street = EXCLUDED.street,
            number = EXCLUDED.number,
            complement = EXCLUDED.complement,
            district = EXCLUDED.district,
            city = EXCLUDED.city,
            city_ibge_code = EXCLUDED.city_ibge_code,
            state = EXCLUDED.state,
            nfse_enabled = EXCLUDED.nfse_enabled,
            nfse_environment = EXCLUDED.nfse_environment,
            nfse_national_code = EXCLUDED.nfse_national_code,
            nfse_municipal_code = EXCLUDED.nfse_municipal_code,
            nfse_iss_rate = EXCLUDED.nfse_iss_rate,
            nfse_special_regime = EXCLUDED.nfse_special_regime,
            nfse_description = EXCLUDED.nfse_description,
            updated_at = EXCLUDED.updated_at,
            updated_by = EXCLUDED.updated_by
        "#,
    )
    .bind(&input.cnpj)
    .bind(&input.legal_name)
    .bind(&input.trade_name)
    .bind(&input.municipal_registration)
    .bind(&input.tax_regime)
    .bind(&input.email)
    .bind(&input.phone)
    .bind(&input.zip_code)
    .bind(&input.street)
    .bind(&input.number)
    .bind(&input.complement)
    .bind(&input.district)
    .bind(&input.city)
    .bind(&input.city_ibge_code)
    .bind(&input.state)
    .bind(input.nfse_enabled)
    .bind(&input.nfse_environment)
    .bind(&input.nfse_national_code)
    .bind(&input.nfse_municipal_code)
    .bind(input.nfse_iss_rate.map(scale2))
    .bind(input.nfse_special_regime)
    .bind(&input.nfse_description)
    .bind(now)
    .bind(caller.account_id)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "fiscal.settings_updated",
        "platform_fiscal",
        "1",
        &json!({}),
    )
    .await?;
    tx.commit().await?;

    Ok(Json(json!({
        "available": false,
        "settings": input,
        "certificate": null
    })))
}

#[derive(Debug, Clone, Serialize, FromRow, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformFiscalDocumentView {
    pub id: Uuid,
    pub company_id: String,
    pub invoice_id: Uuid,
    pub invoice_number: i64,
    pub kind: String,
    pub environment: String,
    pub status: String,
    pub number: Option<String>,
    pub verification_code: Option<String>,
    pub link_url: Option<String>,
    pub customer_name: Option<String>,
    #[serde(with = "rust_decimal::serde::str")]
    #[schema(value_type = String)]
    pub amount: Decimal,
    pub messages: Value,
    pub issued_at: Option<DateTime<Utc>>,
    pub authorized_at: Option<DateTime<Utc>>,
    pub cancelled_at: Option<DateTime<Utc>>,
    pub created_at: DateTime<Utc>,
}

#[utoipa::path(
    get,
    path = "/v1/platform/fiscal-documents",
    tag = "platform",
    params(PageQuery),
    responses((status = 200, body = Vec<PlatformFiscalDocumentView>)),
    security(("platformAuth" = []))
)]
pub async fn list_platform_fiscal_documents(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let (page, size) = query.resolve()?;
    let total: i64 = sqlx::query_scalar("SELECT COUNT(*) FROM public.platform_fiscal_document")
        .fetch_one(&state.db)
        .await?;
    let items: Vec<PlatformFiscalDocumentView> = sqlx::query_as(
        r#"
        SELECT id, company_id, invoice_id, invoice_number, kind, environment, status,
               number, verification_code, link_url, customer_name, amount, messages,
               issued_at, authorized_at, cancelled_at, created_at
        FROM public.platform_fiscal_document
        ORDER BY created_at DESC, id DESC
        LIMIT $1 OFFSET $2
        "#,
    )
    .bind(size)
    .bind(page * size)
    .fetch_all(&state.db)
    .await?;
    Ok(
        PageResponse::new(items, page, size, total, "/v1/platform/fiscal-documents")
            .into_response(),
    )
}

#[utoipa::path(
    get,
    path = "/v1/platform/fiscal-documents/{id}",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = PlatformFiscalDocumentView)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_fiscal_document(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<PlatformFiscalDocumentView>> {
    caller.require_operator()?;
    let row: PlatformFiscalDocumentView = sqlx::query_as(
        r#"
        SELECT id, company_id, invoice_id, invoice_number, kind, environment, status,
               number, verification_code, link_url, customer_name, amount, messages,
               issued_at, authorized_at, cancelled_at, created_at
        FROM public.platform_fiscal_document WHERE id = $1
        "#,
    )
    .bind(id)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(row))
}

#[utoipa::path(
    get,
    path = "/v1/platform/fiscal-documents/{id}/pdf",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_fiscal_document_pdf(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let row: Option<(Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT number, pdf_path FROM public.platform_fiscal_document WHERE id = $1",
    )
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    let Some((number, pdf_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        pdf_path,
        "application/pdf",
        format!("nfse-{}.pdf", number.unwrap_or_else(|| id.to_string())),
    )
    .await
}

#[utoipa::path(
    get,
    path = "/v1/platform/fiscal-documents/{id}/xml",
    tag = "platform",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("platformAuth" = []))
)]
pub async fn get_platform_fiscal_document_xml(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Path(id): Path<Uuid>,
) -> AppResult<Response> {
    caller.require_operator()?;
    let row: Option<(Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT number, xml_path FROM public.platform_fiscal_document WHERE id = $1",
    )
    .bind(id)
    .fetch_optional(&state.db)
    .await?;
    let Some((number, xml_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        xml_path,
        "application/xml; charset=UTF-8",
        format!("nfse-{}.xml", number.unwrap_or_else(|| id.to_string())),
    )
    .await
}

#[utoipa::path(
    get,
    path = "/v1/billing/invoices/{id}/nfse/pdf",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("Bearer" = []))
)]
pub async fn get_invoice_nfse_pdf(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(invoice_id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("billing.manage")?;
    let row: Option<(Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT number, pdf_path FROM public.platform_fiscal_document WHERE invoice_id = $1 AND company_id = $2 ORDER BY created_at DESC LIMIT 1",
    )
    .bind(invoice_id)
    .bind(tenant)
    .fetch_optional(&state.db)
    .await?;
    let Some((number, pdf_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        pdf_path,
        "application/pdf",
        format!("nfse-{}.pdf", number.unwrap_or_else(|| invoice_id.to_string())),
    )
    .await
}

#[utoipa::path(
    get,
    path = "/v1/billing/invoices/{id}/nfse/xml",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    responses((status = 200)),
    security(("Bearer" = []))
)]
pub async fn get_invoice_nfse_xml(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(invoice_id): Path<Uuid>,
) -> AppResult<Response> {
    let tenant = caller.allow("billing.manage")?;
    let row: Option<(Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT number, xml_path FROM public.platform_fiscal_document WHERE invoice_id = $1 AND company_id = $2 ORDER BY created_at DESC LIMIT 1",
    )
    .bind(invoice_id)
    .bind(tenant)
    .fetch_optional(&state.db)
    .await?;
    let Some((number, xml_path)) = row else {
        return Err(AppError::not_found());
    };
    serve_stored_file(
        &state,
        xml_path,
        "application/xml; charset=UTF-8",
        format!("nfse-{}.xml", number.unwrap_or_else(|| invoice_id.to_string())),
    )
    .await
}
