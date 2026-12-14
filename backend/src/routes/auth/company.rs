use std::sync::Arc;

use axum::{
    Json,
    extract::{Multipart, State},
    http::StatusCode,
};
use chrono::{DateTime, Utc};
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::FromRow;
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    company_settings::CompanySettings,
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_email, normalize_email, now_utc},
    storage::read_multipart_file,
};
use crate::routes::auth::{
    CompanyBasicRow, CompanyView, TAX_REGIMES, company_view, load_user_by_email, load_user_by_id,
    record_failed_login,
};

#[derive(Debug, FromRow)]
struct CompanyDetailRow {
    id: String,
    legal_name: String,
    trade_name: String,
    tax_regime: String,
    state_registration: Option<String>,
    municipal_registration: Option<String>,
    cnae: Option<String>,
    website: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    zip_code: Option<String>,
    street: Option<String>,
    number: Option<String>,
    complement: Option<String>,
    district: Option<String>,
    city: Option<String>,
    city_ibge_code: Option<String>,
    state: Option<String>,
    logo_path: Option<String>,
    created_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyDetailView {
    pub id: String,
    pub cnpj: String,
    pub legal_name: String,
    pub trade_name: String,
    pub tax_regime: String,
    pub state_registration: Option<String>,
    pub municipal_registration: Option<String>,
    pub cnae: Option<String>,
    pub website: Option<String>,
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
    pub logo_url: Option<String>,
    pub logo_thumb_url: Option<String>,
    pub created_at: Option<DateTime<Utc>>,
}

async fn load_company_detail(state: &AppState, tenant: &str) -> AppResult<CompanyDetailView> {
    let row: CompanyDetailRow = sqlx::query_as(
        r#"
        SELECT id, legal_name, trade_name, tax_regime, state_registration, municipal_registration,
               cnae, website, email, phone, zip_code, street, number, complement, district,
               city, city_ibge_code, state, logo_path, created_at
        FROM public.company
        WHERE id = $1
        "#,
    )
    .bind(tenant)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;

    Ok(CompanyDetailView {
        cnpj: row.id.clone(),
        id: row.id,
        legal_name: row.legal_name,
        trade_name: row.trade_name,
        tax_regime: row.tax_regime,
        state_registration: row.state_registration,
        municipal_registration: row.municipal_registration,
        cnae: row.cnae,
        website: row.website,
        email: row.email,
        phone: row.phone,
        zip_code: row.zip_code,
        street: row.street,
        number: row.number,
        complement: row.complement,
        district: row.district,
        city: row.city,
        city_ibge_code: row.city_ibge_code,
        state: row.state,
        logo_url: state.images.url(row.logo_path.as_deref()),
        logo_thumb_url: state.images.thumbnail_url(row.logo_path.as_deref()),
        created_at: row.created_at,
    })
}

fn trimmed(s: Option<&str>) -> Option<String> {
    s.map(str::trim)
        .filter(|v| !v.is_empty())
        .map(ToOwned::to_owned)
}

fn normalize_site(raw: Option<String>) -> Result<Option<String>, ()> {
    let Some(mut site) = raw else {
        return Ok(None);
    };
    let lower = site.to_ascii_lowercase();
    if !lower.starts_with("http://") && !lower.starts_with("https://") {
        site = format!("https://{site}");
    }
    let parsed = reqwest::Url::parse(&site).map_err(|_| ())?;
    if (parsed.scheme() != "http" && parsed.scheme() != "https")
        || !parsed.username().is_empty()
        || parsed.password().is_some()
        || site.len() > 255
    {
        return Err(());
    }
    let Some(host) = parsed.host_str() else {
        return Err(());
    };
    if !host.contains('.') {
        return Err(());
    }
    Ok(Some(site))
}

#[utoipa::path(
    get,
    path = "/v1/companies/current",
    tag = "company",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Dados da empresa atual", body = CompanyDetailView))
)]
pub async fn get_company(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<CompanyDetailView>> {
    let tenant = caller.allow("company.read")?;
    Ok(Json(load_company_detail(&state, tenant).await?))
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UpdateCompanyRequest {
    pub legal_name: Option<String>,
    pub trade_name: Option<String>,
    pub tax_regime: Option<String>,
    pub state_registration: Option<String>,
    pub municipal_registration: Option<String>,
    pub cnae: Option<String>,
    pub website: Option<String>,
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
}

fn check_len(errs: &mut ValidationErrors, field: &str, value: Option<&str>, max: usize) {
    if let Some(v) = value {
        if v.chars().count() > max {
            errs.add(field, format!("deve ter no máximo {max} caracteres"));
        }
    }
}

#[utoipa::path(
    put,
    path = "/v1/companies/current",
    tag = "company",
    security(("bearerAuth" = [])),
    request_body = UpdateCompanyRequest,
    responses((status = 200, description = "Empresa atualizada", body = CompanyDetailView))
)]
pub async fn put_company(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<UpdateCompanyRequest>,
) -> AppResult<Json<CompanyDetailView>> {
    let tenant = caller.allow("company.update")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    let legal_name = trimmed(req.legal_name.as_deref());
    match &legal_name {
        None => errs.add("legalName", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("legalName", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let trade_name = trimmed(req.trade_name.as_deref());
    match &trade_name {
        None => errs.add("tradeName", "obrigatório"),
        Some(v) if v.chars().count() > 255 => errs.add("tradeName", "deve ter no máximo 255 caracteres"),
        _ => {}
    }
    let email = trimmed(req.email.as_deref()).map(|e| normalize_email(&e));
    if let Some(e) = &email {
        if !is_valid_email(e) {
            errs.add("email", "e-mail inválido");
        }
        check_len(&mut errs, "email", Some(e), 255);
    }
    check_len(&mut errs, "stateRegistration", req.state_registration.as_deref(), 255);
    check_len(&mut errs, "municipalRegistration", req.municipal_registration.as_deref(), 50);
    check_len(&mut errs, "phone", req.phone.as_deref(), 30);
    check_len(&mut errs, "zipCode", req.zip_code.as_deref(), 8);
    check_len(&mut errs, "street", req.street.as_deref(), 255);
    check_len(&mut errs, "number", req.number.as_deref(), 255);
    check_len(&mut errs, "complement", req.complement.as_deref(), 255);
    check_len(&mut errs, "district", req.district.as_deref(), 255);
    check_len(&mut errs, "city", req.city.as_deref(), 255);
    check_len(&mut errs, "cityIbgeCode", req.city_ibge_code.as_deref(), 7);
    check_len(&mut errs, "state", req.state.as_deref(), 2);

    let tax_regime = req
        .tax_regime
        .as_deref()
        .unwrap_or("simples_nacional")
        .to_string();
    if !TAX_REGIMES.contains(&tax_regime.as_str()) {
        errs.add("taxRegime", "Regime tributário inválido.");
    }

    let cnae = trimmed(req.cnae.as_deref()).map(|s| {
        s.chars()
            .filter(|c| !matches!(c, '.' | '-' | '/' | ' '))
            .collect::<String>()
    });
    if let Some(c) = &cnae {
        if c.len() != 7 || !c.bytes().all(|b| b.is_ascii_digit()) {
            errs.add("cnae", "Informe o CNAE com 7 dígitos (4751-2/01).");
        }
    }

    let website = match normalize_site(trimmed(req.website.as_deref())) {
        Ok(w) => w,
        Err(()) => {
            errs.add(
                "website",
                "Informe um endereço válido (ex.: loja.com.br), com até 255 caracteres.",
            );
            None
        }
    };
    errs.check()?;

    let uf = trimmed(req.state.as_deref()).map(|s| s.to_ascii_uppercase());
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    sqlx::query(
        r#"
        UPDATE public.company
        SET legal_name = $2, trade_name = $3, tax_regime = $4, state_registration = $5,
            municipal_registration = $6, email = $7, phone = $8, zip_code = $9, street = $10,
            number = $11, complement = $12, district = $13, city = $14, city_ibge_code = $15,
            state = $16, cnae = $17, website = $18, updated_at = $19, updated_by = $20
        WHERE id = $1
        "#,
    )
    .bind(tenant)
    .bind(legal_name.unwrap())
    .bind(trade_name.unwrap())
    .bind(&tax_regime)
    .bind(trimmed(req.state_registration.as_deref()))
    .bind(trimmed(req.municipal_registration.as_deref()))
    .bind(&email)
    .bind(trimmed(req.phone.as_deref()))
    .bind(trimmed(req.zip_code.as_deref()))
    .bind(trimmed(req.street.as_deref()))
    .bind(trimmed(req.number.as_deref()))
    .bind(trimmed(req.complement.as_deref()))
    .bind(trimmed(req.district.as_deref()))
    .bind(trimmed(req.city.as_deref()))
    .bind(trimmed(req.city_ibge_code.as_deref()))
    .bind(&uf)
    .bind(&cnae)
    .bind(&website)
    .bind(now)
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    // Force ACBr resync on next fiscal operation.
    sqlx::query("UPDATE public.fiscal_settings SET acbr_synced_at = NULL WHERE tenant_id = $1")
        .bind(tenant)
        .execute(&mut *tx)
        .await?;

    tx.commit().await?;
    Ok(Json(load_company_detail(&state, tenant).await?))
}

#[utoipa::path(
    put,
    path = "/v1/companies/current/logo",
    tag = "company",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Logo atualizado", body = CompanyView))
)]
pub async fn put_logo(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    multipart: Multipart,
) -> AppResult<Json<CompanyView>> {
    let tenant = caller.allow("company.update")?;
    caller.require_writable()?;
    let (data, _) = read_multipart_file(multipart).await?;
    let prefix = format!("{tenant}/company/logo");
    let new_key = state.images.upload_image(&prefix, data).await?;

    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> =
        sqlx::query_scalar("SELECT logo_path FROM public.company WHERE id = $1 FOR UPDATE")
            .bind(tenant)
            .fetch_optional(&mut *tx)
            .await?;
    let res = sqlx::query("UPDATE public.company SET logo_path = $1, updated_at = $2 WHERE id = $3")
        .bind(&new_key)
        .bind(now_utc())
        .bind(tenant)
        .execute(&mut *tx)
        .await;
    if let Err(err) = res {
        state.images.delete(&new_key).await;
        return Err(err.into());
    }
    if let Err(err) = tx.commit().await {
        state.images.delete(&new_key).await;
        return Err(err.into());
    }
    if let Some(Some(old)) = prev {
        state.images.delete(&old).await;
    }

    let row: CompanyBasicRow = sqlx::query_as(
        "SELECT id, legal_name, trade_name, status, logo_path FROM public.company WHERE id = $1",
    )
    .bind(tenant)
    .fetch_optional(&state.db)
    .await?
    .ok_or_else(AppError::not_found)?;
    Ok(Json(company_view(&state, &row)))
}

#[utoipa::path(
    delete,
    path = "/v1/companies/current/logo",
    tag = "company",
    security(("bearerAuth" = [])),
    responses((status = 204, description = "Logo removido"))
)]
pub async fn delete_logo(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<StatusCode> {
    let tenant = caller.allow("company.update")?;
    caller.require_writable()?;
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> =
        sqlx::query_scalar("SELECT logo_path FROM public.company WHERE id = $1 FOR UPDATE")
            .bind(tenant)
            .fetch_optional(&mut *tx)
            .await?;
    sqlx::query("UPDATE public.company SET logo_path = NULL, updated_at = $1 WHERE id = $2")
        .bind(now_utc())
        .bind(tenant)
        .execute(&mut *tx)
        .await?;
    tx.commit().await?;
    if let Some(Some(old)) = prev {
        state.images.delete(&old).await;
    }
    Ok(StatusCode::NO_CONTENT)
}

// ---- Company settings (/v1/companies/current/settings)

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UpdateCompanySettingsRequest {
    pub max_discount_percent_without_approval: Option<Decimal>,
    pub quote_validity_days: Option<i64>,
    pub default_warranty_days: Option<i64>,
    pub allow_negative_stock: Option<bool>,
    pub require_cash_session: Option<bool>,
}

#[utoipa::path(
    get,
    path = "/v1/companies/current/settings",
    tag = "company",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Configurações da empresa", body = CompanySettings))
)]
pub async fn get_settings(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<Value>> {
    let tenant = caller.active_company()?;
    let settings = CompanySettings::load(&state.db, tenant).await?;
    Ok(Json(settings.to_json_value()))
}

#[utoipa::path(
    put,
    path = "/v1/companies/current/settings",
    tag = "company",
    security(("bearerAuth" = [])),
    request_body = UpdateCompanySettingsRequest,
    responses((status = 200, description = "Configurações atualizadas", body = CompanySettings))
)]
pub async fn put_settings(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<UpdateCompanySettingsRequest>,
) -> AppResult<Json<Value>> {
    let tenant = caller.allow("settings.update")?;
    caller.require_writable()?;

    let mut errs = ValidationErrors::new();
    if let Some(v) = req.max_discount_percent_without_approval {
        if v.is_sign_negative() || v > Decimal::from(100) || v != v.round_dp(2) {
            errs.add(
                "maxDiscountPercentWithoutApproval",
                "Informe um percentual de 0 a 100, com até 2 casas.",
            );
        }
    }
    if let Some(v) = req.quote_validity_days {
        if !(1..=365).contains(&v) {
            errs.add("quoteValidityDays", "Informe de 1 a 365 dias.");
        }
    }
    if let Some(v) = req.default_warranty_days {
        if !(0..=3650).contains(&v) {
            errs.add("defaultWarrantyDays", "Informe de 0 a 3650 dias.");
        }
    }
    errs.check()?;

    let mut tx = state.db.begin().await?;
    let raw: Value =
        sqlx::query_scalar("SELECT settings FROM public.company WHERE id = $1 FOR UPDATE")
            .bind(tenant)
            .fetch_one(&mut *tx)
            .await?;

    let mut settings = CompanySettings::parse_json(&raw);
    if let Some(v) = req.max_discount_percent_without_approval {
        settings.max_discount_percent_without_approval = v.round_dp(2);
    }
    if let Some(v) = req.quote_validity_days {
        settings.quote_validity_days = v as i32;
    }
    if let Some(v) = req.default_warranty_days {
        settings.default_warranty_days = v as i32;
    }
    if let Some(v) = req.allow_negative_stock {
        settings.allow_negative_stock = v;
    }
    if let Some(v) = req.require_cash_session {
        settings.require_cash_session = v;
    }

    let json_val = settings.to_json_value();
    sqlx::query(
        "UPDATE public.company SET settings = $2, updated_at = $3, updated_by = $4 WHERE id = $1",
    )
    .bind(tenant)
    .bind(&json_val)
    .bind(now_utc())
    .bind(caller.user_id)
    .execute(&mut *tx)
    .await?;

    tx.commit().await?;
    Ok(Json(json_val))
}

// ---- Manager discount override approval (/v1/auth/verify-approval)

#[derive(Debug, Deserialize, ToSchema)]
pub struct VerifyApprovalRequest {
    pub email: Option<String>,
    pub password: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct VerifyApprovalResponse {
    pub approval_token: String,
    pub approved_by: String,
    pub approver_name: String,
    pub expires_at: DateTime<Utc>,
}

fn approval_denied() -> AppError {
    AppError::forbidden(
        "approval_denied",
        "E-mail ou senha do aprovador inválidos, ou ele não pode aprovar descontos nesta empresa.",
    )
}

#[utoipa::path(
    post,
    path = "/v1/auth/verify-approval",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = VerifyApprovalRequest,
    responses(
        (status = 200, description = "Token de aprovação de desconto emitido", body = VerifyApprovalResponse),
        (status = 403, description = "Aprovação negada")
    )
)]
pub async fn verify_approval(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<VerifyApprovalRequest>,
) -> AppResult<Json<VerifyApprovalResponse>> {
    let tenant = caller.active_company()?;

    let mut errs = ValidationErrors::new();
    if req.email.as_deref().is_none_or(|s| s.trim().is_empty()) {
        errs.add("email", "obrigatório");
    }
    if req.password.as_deref().is_none_or(|s| s.trim().is_empty()) {
        errs.add("password", "obrigatório");
    }
    errs.check()?;

    let email = normalize_email(req.email.as_deref().unwrap());
    let password = req.password.unwrap();
    let now = now_utc();

    let found = {
        let mut conn = state.db.acquire().await?;
        load_user_by_email(&mut conn, &email).await?
    };
    let Some(found) = found else {
        state.passwords.dummy_verify().await;
        return Err(approval_denied());
    };
    if found.locked_until.is_some_and(|t| t > now) {
        state.passwords.dummy_verify().await;
        return Err(approval_denied());
    }

    let (matches, _) = state
        .passwords
        .verify(password, found.password_hash.clone())
        .await
        .map_err(AppError::Internal)?;

    let mut tx = state.db.begin().await?;
    let user = load_user_by_id(&mut tx, found.id, true).await?;
    if !matches {
        record_failed_login(&mut tx, &user, now).await?;
        tx.commit().await?;
        return Err(approval_denied());
    }
    if user.blocked_at.is_some() {
        return Err(approval_denied());
    }

    let membership_id: Option<Uuid> = sqlx::query_scalar(
        "SELECT id FROM public.membership WHERE tenant_id = $1 AND user_id = $2",
    )
    .bind(tenant)
    .bind(user.id)
    .fetch_optional(&mut *tx)
    .await?;
    let Some(membership_id) = membership_id else {
        return Err(approval_denied());
    };

    let access = state
        .access_cache
        .load(&state.db, tenant, membership_id)
        .await?;
    if !access.active || !(access.owner || access.permissions.contains("sales.discount_override")) {
        return Err(approval_denied());
    }
    tx.commit().await?;

    let (token, expires_at) = state
        .jwt
        .issue_approval(user.id, caller.user_id, tenant, now)
        .map_err(AppError::Internal)?;

    Ok(Json(VerifyApprovalResponse {
        approval_token: token,
        approved_by: user.id.to_string(),
        approver_name: user.name,
        expires_at,
    }))
}
