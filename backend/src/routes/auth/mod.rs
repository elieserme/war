pub mod company;
pub mod mfa;
pub mod seeder;

use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{Multipart, Path, State},
    http::{HeaderMap, StatusCode},
    routing::{delete, get, post, put},
};
use chrono::{DateTime, Duration, Utc};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{FromRow, Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::{Caller, OptionalCaller, client_ip, is_valid_tenant_id, read_access_conn},
    billing_limits::{check_user_limit, refer_company, start_trial_subscription},
    crypto::{new_opaque_token, password_policy_errors, sha256_hex},
    error::{AppError, AppResult, ValidationErrors},
    ids::{is_valid_cnpj, is_valid_email, new_id, normalize_cnpj, normalize_email, now_utc},
    mail::Mailer,
    storage::read_multipart_file,
};
use crate::routes::users::{create_membership, existing_roles, existing_stores};

pub const MAX_FAILED_LOGINS: i32 = 5;
const TERMS_VERSION: &str = "1";
pub const TAX_REGIMES: &[&str] = &[
    "mei",
    "simples_nacional",
    "simples_excesso",
    "lucro_presumido",
    "lucro_real",
];

pub fn routes() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/auth/signup", post(signup))
        .route("/v1/auth/signin", post(signin))
        .route("/v1/auth/refresh", post(refresh))
        .route("/v1/auth/signout", post(signout))
        .route("/v1/auth/recover-password", post(recover_password))
        .route("/v1/auth/reset-password", post(reset_password))
        .route("/v1/auth/change-password", post(change_password))
        .route("/v1/auth/verify-approval", post(company::verify_approval))
        .route("/v1/auth/me", get(me).put(update_me))
        .route("/v1/auth/me/avatar", put(put_avatar).delete(delete_avatar))
        .route("/v1/auth/switch-tenant", post(switch_tenant))
        .route("/v1/auth/sessions", get(list_sessions))
        .route("/v1/auth/sessions/{familyId}", delete(end_session))
        .route("/v1/auth/mfa/verify", post(mfa::mfa_verify))
        .route("/v1/auth/mfa", get(mfa::mfa_status))
        .route("/v1/auth/mfa/setup", post(mfa::mfa_setup))
        .route("/v1/auth/mfa/enable", post(mfa::mfa_enable))
        .route("/v1/auth/mfa/disable", post(mfa::mfa_disable))
        .route("/v1/auth/mfa/recovery-codes", post(mfa::mfa_recovery_codes))
        .route("/v1/auth/invitations/{token}", get(get_invitation))
        .route("/v1/auth/invitations/{token}/accept", post(accept_invitation))
        .route(
            "/v1/companies/current",
            get(company::get_company).put(company::put_company),
        )
        .route(
            "/v1/companies/current/logo",
            put(company::put_logo).delete(company::delete_logo),
        )
        .route(
            "/v1/companies/current/settings",
            get(company::get_settings).put(company::put_settings),
        )
}

#[derive(Debug, Clone)]
pub struct ClientInfo {
    pub ip: Option<String>,
    pub user_agent: Option<String>,
}

pub fn client_info(headers: &HeaderMap) -> ClientInfo {
    let ip = client_ip(headers);
    let user_agent = headers
        .get(axum::http::header::USER_AGENT)
        .and_then(|v| v.to_str().ok())
        .filter(|s| !s.is_empty())
        .map(|s| s.chars().take(500).collect::<String>());
    ClientInfo { ip, user_agent }
}

#[derive(Debug, Clone, FromRow)]
pub struct UserRow {
    pub id: Uuid,
    pub name: String,
    pub email: String,
    pub password_hash: String,
    pub phone: Option<String>,
    pub locale: String,
    pub avatar_path: Option<String>,
    pub last_tenant_id: Option<String>,
    pub failed_login_count: i32,
    pub locked_until: Option<DateTime<Utc>>,
    pub blocked_at: Option<DateTime<Utc>>,
    pub mfa_enabled: bool,
}

#[derive(Debug, Clone, FromRow)]
pub struct CompanyBasicRow {
    pub id: String,
    pub legal_name: String,
    pub trade_name: String,
    pub status: String,
    pub logo_path: Option<String>,
}

#[derive(Debug, Clone, FromRow)]
pub struct ActiveCompanyRow {
    pub id: String,
    pub trade_name: String,
    pub roles: Vec<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct UserView {
    pub id: String,
    pub name: String,
    pub email: String,
    pub phone: Option<String>,
    pub locale: String,
    pub mfa_enabled: bool,
    pub avatar_url: Option<String>,
    pub avatar_thumb_url: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyView {
    pub id: String,
    pub cnpj: String,
    pub legal_name: String,
    pub trade_name: String,
    pub logo_url: Option<String>,
    pub logo_thumb_url: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanyOptionView {
    pub tenant_id: String,
    pub cnpj: String,
    pub trade_name: String,
    pub roles: Vec<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct AuthResponse {
    pub access_token: String,
    pub access_token_expires_at: DateTime<Utc>,
    pub refresh_token: String,
    pub refresh_token_expires_at: DateTime<Utc>,
    pub user: UserView,
    pub company: CompanyView,
    pub roles: Vec<String>,
    pub permissions: Vec<String>,
    pub companies: Vec<CompanyOptionView>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MeResponse {
    pub user: UserView,
    pub company: CompanyView,
    pub roles: Vec<String>,
    pub permissions: Vec<String>,
    pub stores: Vec<String>,
    pub companies: Vec<CompanyOptionView>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SessionView {
    pub family_id: String,
    pub company_id: String,
    pub company_name: Option<String>,
    pub started_at: DateTime<Utc>,
    pub last_used_at: DateTime<Utc>,
    pub expires_at: DateTime<Utc>,
    pub user_agent: Option<String>,
    pub ip: Option<String>,
    pub current: bool,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PublicInvitationView {
    pub company_name: String,
    pub email: String,
    pub has_account: bool,
    pub expires_at: DateTime<Utc>,
}

pub fn user_view(state: &AppState, u: &UserRow) -> UserView {
    UserView {
        id: u.id.to_string(),
        name: u.name.clone(),
        email: u.email.clone(),
        phone: u.phone.clone(),
        locale: u.locale.clone(),
        mfa_enabled: u.mfa_enabled,
        avatar_url: state.images.url(u.avatar_path.as_deref()),
        avatar_thumb_url: state.images.thumbnail_url(u.avatar_path.as_deref()),
    }
}

pub fn company_view(state: &AppState, c: &CompanyBasicRow) -> CompanyView {
    CompanyView {
        id: c.id.clone(),
        cnpj: c.id.clone(),
        legal_name: c.legal_name.clone(),
        trade_name: c.trade_name.clone(),
        logo_url: state.images.url(c.logo_path.as_deref()),
        logo_thumb_url: state.images.thumbnail_url(c.logo_path.as_deref()),
    }
}

pub fn companies_view(list: Vec<ActiveCompanyRow>) -> Vec<CompanyOptionView> {
    list.into_iter()
        .map(|c| CompanyOptionView {
            tenant_id: c.id.clone(),
            cnpj: c.id,
            trade_name: c.trade_name,
            roles: c.roles,
        })
        .collect()
}

pub fn err_inactive() -> AppError {
    AppError::forbidden("membership_inactive", "O acesso a esta empresa está suspenso.")
}

pub fn err_company_blocked() -> AppError {
    AppError::forbidden(
        "company_blocked",
        "O acesso a esta empresa está bloqueado. Fale com o suporte.",
    )
}

pub fn err_account_blocked() -> AppError {
    AppError::forbidden(
        "account_blocked",
        "Esta conta está bloqueada. Fale com o suporte.",
    )
}

pub fn err_invalid_credentials() -> AppError {
    AppError::unauthorized("invalid_credentials", "E-mail ou senha inválidos.")
}

pub fn err_invalid_refresh() -> AppError {
    AppError::unauthorized("token_invalid", "Sessão inválida. Entre de novo.")
}

pub async fn load_user_by_id(
    conn: &mut sqlx::PgConnection,
    user_id: Uuid,
    for_update: bool,
) -> AppResult<UserRow> {
    let sql = if for_update {
        r#"
        SELECT id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
               failed_login_count, locked_until, blocked_at, (totp_enabled_at IS NOT NULL) AS mfa_enabled
        FROM public.custom_user
        WHERE id = $1
        FOR UPDATE
        "#
    } else {
        r#"
        SELECT id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
               failed_login_count, locked_until, blocked_at, (totp_enabled_at IS NOT NULL) AS mfa_enabled
        FROM public.custom_user
        WHERE id = $1
        "#
    };
    sqlx::query_as(sql)
        .bind(user_id)
        .fetch_optional(&mut *conn)
        .await?
        .ok_or_else(AppError::not_found)
}

pub async fn load_user_by_email(
    conn: &mut sqlx::PgConnection,
    email: &str,
) -> AppResult<Option<UserRow>> {
    let row = sqlx::query_as(
        r#"
        SELECT id, name, email, password_hash, phone, locale, avatar_path, last_tenant_id,
               failed_login_count, locked_until, blocked_at, (totp_enabled_at IS NOT NULL) AS mfa_enabled
        FROM public.custom_user
        WHERE email = $1
        "#,
    )
    .bind(email)
    .fetch_optional(&mut *conn)
    .await?;
    Ok(row)
}

pub async fn active_companies(
    conn: &mut sqlx::PgConnection,
    user_id: Uuid,
) -> AppResult<Vec<ActiveCompanyRow>> {
    let rows = sqlx::query_as(
        r#"
        SELECT c.id, c.trade_name, uc.roles
        FROM public.user_company uc
        JOIN public.company c ON c.id = uc.company_id
        WHERE uc.user_id = $1 AND uc.status = 'active' AND c.status = 'active'
        ORDER BY c.trade_name, c.id
        "#,
    )
    .bind(user_id)
    .fetch_all(&mut *conn)
    .await?;
    Ok(rows)
}

pub async fn choose_company(
    tx: &mut Transaction<'_, Postgres>,
    user: &UserRow,
    requested_tenant: Option<&str>,
) -> AppResult<String> {
    let list = active_companies(&mut *tx, user.id).await?;
    let ids: Vec<String> = list.iter().map(|c| c.id.clone()).collect();
    if ids.is_empty() {
        let blocked: bool = sqlx::query_scalar(
            r#"
            SELECT EXISTS (
                SELECT 1 FROM public.user_company uc
                JOIN public.company c ON c.id = uc.company_id
                WHERE uc.user_id = $1 AND uc.status = 'active' AND c.status = 'suspended'
            )
            "#,
        )
        .bind(user.id)
        .fetch_one(&mut **tx)
        .await?;
        if blocked {
            return Err(err_company_blocked());
        }
        return Err(AppError::forbidden(
            "membership_inactive",
            "Este usuário não tem acesso a nenhuma empresa ativa.",
        ));
    }
    if let Some(t) = requested_tenant {
        if ids.iter().any(|id| id == t) {
            return Ok(t.to_string());
        }
        return Err(err_inactive());
    }
    if let Some(last) = &user.last_tenant_id {
        if ids.iter().any(|id| id == last) {
            return Ok(last.clone());
        }
    }
    Ok(ids[0].clone())
}

pub async fn issue_tokens(
    state: &AppState,
    tx: &mut Transaction<'_, Postgres>,
    user: &UserRow,
    company_id: &str,
    family_id: Option<Uuid>,
    client: &ClientInfo,
) -> AppResult<(AuthResponse, Uuid)> {
    let membership_id: Option<Uuid> = sqlx::query_scalar(
        r#"
        SELECT membership_id FROM public.user_company
        WHERE user_id = $1 AND company_id = $2 AND status = 'active'
        "#,
    )
    .bind(user.id)
    .bind(company_id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(membership_id) = membership_id else {
        return Err(err_inactive());
    };

    let company: Option<CompanyBasicRow> = sqlx::query_as(
        "SELECT id, legal_name, trade_name, status, logo_path FROM public.company WHERE id = $1",
    )
    .bind(company_id)
    .fetch_optional(&mut **tx)
    .await?;
    let Some(company) = company else {
        return Err(err_inactive());
    };
    if company.status == "cancelled" {
        return Err(err_inactive());
    }
    if company.status == "suspended" {
        return Err(err_company_blocked());
    }
    if user.blocked_at.is_some() {
        return Err(err_account_blocked());
    }

    let access = read_access_conn(&mut *tx, company_id, membership_id).await?;
    if !access.active {
        return Err(err_inactive());
    }

    let now = now_utc();
    let (refresh_plain, refresh_hash) = new_opaque_token();
    let refresh_id = new_id();
    let session_id = family_id.unwrap_or_else(new_id);
    let refresh_expires = now + Duration::days(state.settings.refresh_token_ttl_days);

    sqlx::query(
        r#"
        INSERT INTO public.refresh_token (id, user_id, company_id, family_id, token_hash, expires_at, user_agent, ip, created_at)
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
        "#,
    )
    .bind(refresh_id)
    .bind(user.id)
    .bind(company_id)
    .bind(session_id)
    .bind(&refresh_hash)
    .bind(refresh_expires)
    .bind(&client.user_agent)
    .bind(&client.ip)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    sqlx::query("UPDATE public.custom_user SET last_tenant_id = $1 WHERE id = $2")
        .bind(company_id)
        .bind(user.id)
        .execute(&mut **tx)
        .await?;

    sqlx::query(
        r#"
        UPDATE public.company
        SET last_access_at = $1, inactivity_warnings = 0, inactivity_warned_at = NULL
        WHERE id = $2
        "#,
    )
    .bind(now)
    .bind(company_id)
    .execute(&mut **tx)
    .await?;

    let access_expires = now + Duration::seconds(state.settings.access_token_ttl_seconds);
    let access_token = state
        .jwt
        .issue(
            user.id,
            &user.email,
            access.roles.clone(),
            company_id,
            membership_id,
            session_id,
            now,
            access_expires,
        )
        .map_err(AppError::Internal)?;

    let companies = companies_view(active_companies(&mut *tx, user.id).await?);

    let resp = AuthResponse {
        access_token,
        access_token_expires_at: access_expires,
        refresh_token: refresh_plain,
        refresh_token_expires_at: refresh_expires,
        user: user_view(state, user),
        company: company_view(state, &company),
        roles: access.roles.clone(),
        permissions: access.visible_permissions(),
        companies,
    };
    Ok((resp, refresh_id))
}

pub async fn revoke_user_sessions(
    tx: &mut Transaction<'_, Postgres>,
    user_id: Uuid,
    kept_family: Option<Uuid>,
    now: DateTime<Utc>,
) -> AppResult<()> {
    sqlx::query(
        r#"
        UPDATE public.refresh_token
        SET revoked_at = $2
        WHERE user_id = $1 AND revoked_at IS NULL AND ($3::uuid IS NULL OR family_id <> $3)
        "#,
    )
    .bind(user_id)
    .bind(now)
    .bind(kept_family)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

pub async fn record_failed_login(
    tx: &mut Transaction<'_, Postgres>,
    user: &UserRow,
    now: DateTime<Utc>,
) -> AppResult<()> {
    let mut count = user.failed_login_count + 1;
    let mut locked = user.locked_until;
    if count >= MAX_FAILED_LOGINS {
        count = 0;
        locked = Some(now + Duration::minutes(15));
    }
    sqlx::query(
        "UPDATE public.custom_user SET failed_login_count = $1, locked_until = $2 WHERE id = $3",
    )
    .bind(count)
    .bind(locked)
    .bind(user.id)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

// ---- Signup & Signin

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SignupUserInput {
    pub name: Option<String>,
    pub email: Option<String>,
    pub password: Option<String>,
    pub phone: Option<String>,
    pub accept_terms: Option<bool>,
}

#[derive(Debug, Default, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SignupAddressInput {
    pub zip_code: Option<String>,
    pub street: Option<String>,
    pub number: Option<String>,
    pub complement: Option<String>,
    pub district: Option<String>,
    pub city: Option<String>,
    pub city_ibge_code: Option<String>,
    pub state: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SignupCompanyInput {
    pub cnpj: Option<String>,
    pub legal_name: Option<String>,
    pub trade_name: Option<String>,
    pub tax_regime: Option<String>,
    pub state_registration: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub address: Option<SignupAddressInput>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SignupRequest {
    pub user: Option<SignupUserInput>,
    pub company: Option<SignupCompanyInput>,
    pub referral_code: Option<String>,
}

fn check_max(errs: &mut ValidationErrors, field: &str, value: Option<&str>, max: usize) {
    if let Some(v) = value {
        if v.chars().count() > max {
            errs.add(field, format!("deve ter no máximo {max} caracteres"));
        }
    }
}

fn check_not_blank_max(errs: &mut ValidationErrors, field: &str, value: Option<&str>, max: usize) {
    match value {
        Some(v) if !v.trim().is_empty() => {
            if v.chars().count() > max {
                errs.add(field, format!("deve ter no máximo {max} caracteres"));
            }
        }
        _ => errs.add(field, "obrigatório"),
    }
}

#[utoipa::path(
    post,
    path = "/v1/auth/signup",
    tag = "auth",
    request_body = SignupRequest,
    responses(
        (status = 201, description = "Empresa e usuário criados", body = AuthResponse),
        (status = 409, description = "CNPJ ou e-mail já cadastrado"),
        (status = 422, description = "Dados inválidos")
    )
)]
pub async fn signup(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<SignupRequest>,
) -> AppResult<(StatusCode, Json<AuthResponse>)> {
    let mut errs = ValidationErrors::new();
    match &req.user {
        None => errs.add("user", "não deve ser nulo"),
        Some(u) => {
            check_not_blank_max(&mut errs, "user.name", u.name.as_deref(), 255);
            match u.email.as_deref() {
                Some(e) if !e.trim().is_empty() => {
                    if !is_valid_email(e) {
                        errs.add("user.email", "e-mail inválido");
                    }
                    check_max(&mut errs, "user.email", Some(e), 255);
                }
                _ => errs.add("user.email", "obrigatório"),
            }
            if u.password.is_none() {
                errs.add("user.password", "não deve ser nulo");
            }
            check_max(&mut errs, "user.phone", u.phone.as_deref(), 30);
        }
    }
    match &req.company {
        None => errs.add("company", "não deve ser nulo"),
        Some(c) => {
            if c.cnpj.as_deref().is_none_or(|s| s.trim().is_empty()) {
                errs.add("company.cnpj", "obrigatório");
            }
            check_not_blank_max(&mut errs, "company.legalName", c.legal_name.as_deref(), 255);
            check_not_blank_max(&mut errs, "company.tradeName", c.trade_name.as_deref(), 255);
            check_max(
                &mut errs,
                "company.stateRegistration",
                c.state_registration.as_deref(),
                255,
            );
            if let Some(e) = c.email.as_deref() {
                if !e.trim().is_empty() && !is_valid_email(e) {
                    errs.add("company.email", "e-mail inválido");
                }
                check_max(&mut errs, "company.email", Some(e), 255);
            }
            check_max(&mut errs, "company.phone", c.phone.as_deref(), 30);
            if let Some(a) = &c.address {
                check_max(&mut errs, "company.address.zipCode", a.zip_code.as_deref(), 8);
                check_max(&mut errs, "company.address.street", a.street.as_deref(), 255);
                check_max(&mut errs, "company.address.number", a.number.as_deref(), 255);
                check_max(&mut errs, "company.address.complement", a.complement.as_deref(), 255);
                check_max(&mut errs, "company.address.district", a.district.as_deref(), 255);
                check_max(&mut errs, "company.address.city", a.city.as_deref(), 255);
                check_max(&mut errs, "company.address.cityIbgeCode", a.city_ibge_code.as_deref(), 7);
                check_max(&mut errs, "company.address.state", a.state.as_deref(), 2);
            }
        }
    }
    errs.check()?;

    let u = req.user.unwrap();
    let company = req.company.unwrap();
    let address = company.address.unwrap_or_default();
    let cnpj = normalize_cnpj(company.cnpj.as_deref().unwrap_or_default());
    let email = normalize_email(u.email.as_deref().unwrap_or_default());

    let mut errs2 = ValidationErrors::new();
    if !is_valid_cnpj(&cnpj) {
        errs2.add("company.cnpj", "CNPJ inválido.");
    }
    if u.accept_terms != Some(true) {
        errs2.add("user.acceptTerms", "É preciso aceitar os termos de uso.");
    }
    for msg in password_policy_errors(u.password.as_deref(), &email) {
        errs2.add("user.password", msg);
    }
    let tax_regime = company
        .tax_regime
        .as_deref()
        .unwrap_or("simples_nacional")
        .to_string();
    if !TAX_REGIMES.contains(&tax_regime.as_str()) {
        errs2.add("company.taxRegime", "Regime tributário inválido.");
    }
    errs2.check()?;

    let company_exists: bool =
        sqlx::query_scalar("SELECT EXISTS (SELECT 1 FROM public.company WHERE id = $1)")
            .bind(&cnpj)
            .fetch_one(&state.db)
            .await?;
    if company_exists {
        return Err(AppError::conflict(
            "company_already_registered",
            "Empresa já cadastrada.",
        ));
    }
    let email_exists: bool =
        sqlx::query_scalar("SELECT EXISTS (SELECT 1 FROM public.custom_user WHERE email = $1)")
            .bind(&email)
            .fetch_one(&state.db)
            .await?;
    if email_exists {
        return Err(AppError::conflict(
            "email_already_registered",
            "E-mail já cadastrado.",
        ));
    }

    let user_id = new_id();
    let hash = state
        .passwords
        .hash(u.password.unwrap())
        .await
        .map_err(AppError::Internal)?;
    let company_email = company.email.as_deref().map(normalize_email);
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    sqlx::query(
        r#"
        INSERT INTO public.company (
            id, created_at, updated_at, legal_name, trade_name, tax_regime, state_registration,
            email, phone, zip_code, street, number, complement, district, city, city_ibge_code, state, terms_version
        )
        VALUES ($1, $2, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17)
        "#,
    )
    .bind(&cnpj)
    .bind(now)
    .bind(company.legal_name.as_deref().unwrap_or_default())
    .bind(company.trade_name.as_deref().unwrap_or_default())
    .bind(&tax_regime)
    .bind(&company.state_registration)
    .bind(&company_email)
    .bind(&company.phone)
    .bind(&address.zip_code)
    .bind(&address.street)
    .bind(&address.number)
    .bind(&address.complement)
    .bind(&address.district)
    .bind(&address.city)
    .bind(&address.city_ibge_code)
    .bind(&address.state)
    .bind(TERMS_VERSION)
    .execute(&mut *tx)
    .await?;

    sqlx::query(
        r#"
        INSERT INTO public.custom_user (id, created_at, updated_at, name, email, password_hash, phone, terms_accepted_at)
        VALUES ($1, $2, $2, $3, $4, $5, $6, $2)
        "#,
    )
    .bind(user_id)
    .bind(now)
    .bind(u.name.as_deref().unwrap_or_default())
    .bind(&email)
    .bind(&hash)
    .bind(&u.phone)
    .execute(&mut *tx)
    .await?;

    start_trial_subscription(&mut tx, &cnpj, state.settings.billing_trial_days, now).await?;
    if let Some(ref_code) = req.referral_code.as_deref() {
        refer_company(&mut tx, &cnpj, ref_code, now).await?;
    }

    let owner_role = seeder::seed_company(&mut tx, &cnpj, None, now).await?;
    let mut rev_id = None;
    create_membership(
        &mut tx,
        &mut rev_id,
        &cnpj,
        None,
        now,
        user_id,
        vec![owner_role],
        vec![],
        true,
    )
    .await?;

    Mailer::enqueue(
        &mut *tx,
        Some(&cnpj),
        &email,
        "welcome",
        &json!({
            "name": u.name.as_deref().unwrap_or_default(),
            "company": company.trade_name.as_deref().unwrap_or_default(),
            "link": state.settings.web_url,
        }),
    )
    .await?;

    tx.commit().await?;

    let mut issue_tx = state.db.begin().await?;
    let user_row = load_user_by_id(&mut issue_tx, user_id, false).await?;
    let (resp, _) = issue_tokens(
        &state,
        &mut issue_tx,
        &user_row,
        &cnpj,
        None,
        &client_info(&headers),
    )
    .await?;
    issue_tx.commit().await?;
    Ok((StatusCode::CREATED, Json(resp)))
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SigninRequest {
    pub email: Option<String>,
    pub password: Option<String>,
    pub tenant_id: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/signin",
    tag = "auth",
    request_body = SigninRequest,
    responses(
        (status = 200, description = "Autenticado (ou desafio MFA)", body = Value),
        (status = 401, description = "Credenciais inválidas ou conta bloqueada")
    )
)]
pub async fn signin(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<SigninRequest>,
) -> AppResult<Json<Value>> {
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

    let found: Option<UserRow> = {
        let mut conn = state.db.acquire().await?;
        load_user_by_email(&mut conn, &email).await?
    };
    let Some(found) = found else {
        state.passwords.dummy_verify().await;
        return Err(err_invalid_credentials());
    };
    if found.locked_until.is_some_and(|t| t > now) {
        return Err(AppError::unauthorized(
            "account_locked",
            "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.",
        ));
    }

    let (matches, needs_rehash) = state
        .passwords
        .verify(password.clone(), found.password_hash.clone())
        .await
        .map_err(AppError::Internal)?;

    let mut tx = state.db.begin().await?;
    let mut user = load_user_by_id(&mut tx, found.id, true).await?;

    if !matches {
        record_failed_login(&mut tx, &user, now).await?;
        tx.commit().await?;
        return Err(err_invalid_credentials());
    }

    if needs_rehash {
        user.password_hash = state
            .passwords
            .hash(password)
            .await
            .map_err(AppError::Internal)?;
    }

    if user.mfa_enabled {
        sqlx::query("UPDATE public.custom_user SET password_hash = $2 WHERE id = $1")
            .bind(user.id)
            .bind(&user.password_hash)
            .execute(&mut *tx)
            .await?;
        if user.blocked_at.is_some() {
            return Err(err_account_blocked());
        }
        let challenge = mfa::issue_mfa_challenge(&state, user.id, req.tenant_id.as_deref())?;
        tx.commit().await?;
        return Ok(Json(challenge));
    }

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET password_hash = $1, last_login_at = $2, failed_login_count = 0, locked_until = NULL
        WHERE id = $3
        "#,
    )
    .bind(&user.password_hash)
    .bind(now)
    .bind(user.id)
    .execute(&mut *tx)
    .await?;

    if user.blocked_at.is_some() {
        return Err(err_account_blocked());
    }

    let company_id = choose_company(&mut tx, &user, req.tenant_id.as_deref()).await?;
    let (resp, _) = issue_tokens(
        &state,
        &mut tx,
        &user,
        &company_id,
        None,
        &client_info(&headers),
    )
    .await?;
    tx.commit().await?;
    Ok(Json(serde_json::to_value(resp).unwrap()))
}

// ---- Refresh, Signout, Switch Tenant, Sessions

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RefreshRequest {
    pub refresh_token: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/refresh",
    tag = "auth",
    request_body = RefreshRequest,
    responses(
        (status = 200, description = "Tokens rotacionados", body = AuthResponse),
        (status = 401, description = "Refresh token inválido ou expirado")
    )
)]
pub async fn refresh(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<RefreshRequest>,
) -> AppResult<Json<AuthResponse>> {
    let raw = req
        .refresh_token
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .ok_or_else(|| AppError::invalid("refreshToken", "obrigatório"))?;

    let mut tx = state.db.begin().await?;
    let token_row: Option<(Uuid, Uuid, String, Uuid, DateTime<Utc>, Option<DateTime<Utc>>)> =
        sqlx::query_as(
            r#"
            SELECT id, user_id, company_id, family_id, expires_at, revoked_at
            FROM public.refresh_token
            WHERE token_hash = $1
            FOR UPDATE
            "#,
        )
        .bind(sha256_hex(raw))
        .fetch_optional(&mut *tx)
        .await?;

    let Some((token_id, user_id, company_id, family_id, expires_at, revoked_at)) = token_row else {
        return Err(err_invalid_refresh());
    };

    let now = now_utc();
    if revoked_at.is_some() {
        // Reuse of a rotated token revokes the entire session family.
        sqlx::query(
            "UPDATE public.refresh_token SET revoked_at = $2 WHERE family_id = $1 AND revoked_at IS NULL",
        )
        .bind(family_id)
        .bind(now)
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;
        return Err(err_invalid_refresh());
    }
    if expires_at <= now {
        return Err(AppError::unauthorized(
            "token_expired",
            "Sessão expirada. Entre de novo.",
        ));
    }

    sqlx::query("UPDATE public.refresh_token SET revoked_at = $2 WHERE id = $1")
        .bind(token_id)
        .bind(now)
        .execute(&mut *tx)
        .await?;

    let user = load_user_by_id(&mut tx, user_id, false).await?;
    let (resp, next_id) = issue_tokens(
        &state,
        &mut tx,
        &user,
        &company_id,
        Some(family_id),
        &client_info(&headers),
    )
    .await?;

    sqlx::query("UPDATE public.refresh_token SET replaced_by = $1 WHERE id = $2")
        .bind(next_id)
        .bind(token_id)
        .execute(&mut *tx)
        .await?;

    tx.commit().await?;
    Ok(Json(resp))
}

#[derive(Debug, Default, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SignoutRequest {
    pub refresh_token: Option<String>,
    pub all_devices: Option<bool>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/signout",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = Option<SignoutRequest>,
    responses((status = 204, description = "Sessão encerrada"))
)]
pub async fn signout(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    body: Option<Json<SignoutRequest>>,
) -> AppResult<StatusCode> {
    let req = body.map(|b| b.0).unwrap_or_default();
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    if req.all_devices == Some(true) {
        revoke_user_sessions(&mut tx, caller.user_id, None, now).await?;
    } else {
        let mut family = caller.session_id;
        if let Some(rt) = req.refresh_token.as_deref() {
            let owner: Option<(Uuid, Uuid)> = sqlx::query_as(
                "SELECT user_id, family_id FROM public.refresh_token WHERE token_hash = $1",
            )
            .bind(sha256_hex(rt))
            .fetch_optional(&mut *tx)
            .await?;
            if let Some((uid, fid)) = owner {
                if uid == caller.user_id {
                    family = Some(fid);
                }
            }
        }
        if let Some(fid) = family {
            sqlx::query(
                "UPDATE public.refresh_token SET revoked_at = $2 WHERE family_id = $1 AND revoked_at IS NULL",
            )
            .bind(fid)
            .bind(now)
            .execute(&mut *tx)
            .await?;
        }
    }

    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/auth/sessions",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Sessões ativas", body = [SessionView]))
)]
pub async fn list_sessions(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<Vec<SessionView>>> {
    let rows: Vec<(
        Uuid,
        String,
        Option<String>,
        DateTime<Utc>,
        DateTime<Utc>,
        DateTime<Utc>,
        Option<String>,
        Option<String>,
    )> = sqlx::query_as(
        r#"
        SELECT t.family_id, t.company_id, c.trade_name,
               (SELECT MIN(s.created_at) FROM public.refresh_token s WHERE s.user_id = t.user_id AND s.family_id = t.family_id) AS started_at,
               t.created_at, t.expires_at, t.user_agent, t.ip
        FROM public.refresh_token t
        LEFT JOIN public.company c ON c.id = t.company_id
        WHERE t.user_id = $1 AND t.revoked_at IS NULL AND t.expires_at > now()
        ORDER BY t.created_at DESC
        "#,
    )
    .bind(caller.user_id)
    .fetch_all(&state.db)
    .await?;

    let list = rows
        .into_iter()
        .map(
            |(family_id, company_id, company_name, started_at, created_at, expires_at, user_agent, ip)| {
                SessionView {
                    current: caller.session_id == Some(family_id),
                    family_id: family_id.to_string(),
                    company_id,
                    company_name,
                    started_at,
                    last_used_at: created_at,
                    expires_at,
                    user_agent,
                    ip,
                }
            },
        )
        .collect();
    Ok(Json(list))
}

#[utoipa::path(
    delete,
    path = "/v1/auth/sessions/{familyId}",
    tag = "auth",
    security(("bearerAuth" = [])),
    params(("familyId" = Uuid, Path, description = "ID da sessão")),
    responses((status = 204, description = "Sessão encerrada"), (status = 404, description = "Não encontrada"))
)]
pub async fn end_session(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Path(family_id): Path<Uuid>,
) -> AppResult<StatusCode> {
    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let live: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.refresh_token WHERE user_id = $1 AND family_id = $2 AND revoked_at IS NULL)",
    )
    .bind(caller.user_id)
    .bind(family_id)
    .fetch_one(&mut *tx)
    .await?;
    if !live {
        return Err(AppError::not_found());
    }
    sqlx::query(
        "UPDATE public.refresh_token SET revoked_at = $2 WHERE family_id = $1 AND revoked_at IS NULL",
    )
    .bind(family_id)
    .bind(now)
    .execute(&mut *tx)
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct SwitchTenantRequest {
    pub tenant_id: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/switch-tenant",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = SwitchTenantRequest,
    responses((status = 200, description = "Novos tokens na empresa selecionada", body = AuthResponse))
)]
pub async fn switch_tenant(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<SwitchTenantRequest>,
) -> AppResult<Json<AuthResponse>> {
    let tenant = req
        .tenant_id
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .ok_or_else(|| AppError::invalid("tenantId", "obrigatório"))?;

    let Some(current_session) = caller.session_id else {
        return Err(AppError::unauthorized("token_invalid", "Sessão inválida."));
    };

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let live: bool = sqlx::query_scalar(
        "SELECT EXISTS (SELECT 1 FROM public.refresh_token WHERE user_id = $1 AND family_id = $2 AND revoked_at IS NULL AND expires_at > $3)",
    )
    .bind(caller.user_id)
    .bind(current_session)
    .bind(now)
    .fetch_one(&mut *tx)
    .await?;
    if !live {
        return Err(AppError::unauthorized("token_invalid", "Sessão encerrada."));
    }

    if !is_valid_tenant_id(tenant) {
        return Err(err_inactive());
    }

    let user = load_user_by_id(&mut tx, caller.user_id, false).await?;
    let (resp, _) = issue_tokens(&state, &mut tx, &user, tenant, None, &client_info(&headers)).await?;

    sqlx::query(
        "UPDATE public.refresh_token SET revoked_at = $2 WHERE family_id = $1 AND revoked_at IS NULL",
    )
    .bind(current_session)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    tx.commit().await?;
    Ok(Json(resp))
}

// ---- Passwords

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ChangePasswordRequest {
    pub current_password: Option<String>,
    pub new_password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/change-password",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = ChangePasswordRequest,
    responses((status = 204, description = "Senha alterada"))
)]
pub async fn change_password(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<ChangePasswordRequest>,
) -> AppResult<StatusCode> {
    let mut errs = ValidationErrors::new();
    if req.current_password.is_none() {
        errs.add("currentPassword", "não deve ser nulo");
    }
    if req.new_password.is_none() {
        errs.add("newPassword", "não deve ser nulo");
    }
    errs.check()?;

    let current = req.current_password.unwrap();
    let new_pw = req.new_password.unwrap();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let user = load_user_by_id(&mut tx, caller.user_id, true).await?;

    let (ok, _) = state
        .passwords
        .verify(current, user.password_hash.clone())
        .await
        .map_err(AppError::Internal)?;
    if !ok {
        return Err(AppError::invalid("currentPassword", "Senha atual incorreta."));
    }

    let policy = password_policy_errors(Some(&new_pw), &user.email);
    if !policy.is_empty() {
        let mut ve = ValidationErrors::new();
        for msg in policy {
            ve.add("newPassword", msg);
        }
        ve.check()?;
    }

    let hash = state
        .passwords
        .hash(new_pw)
        .await
        .map_err(AppError::Internal)?;
    sqlx::query(
        "UPDATE public.custom_user SET password_hash = $1, password_changed_at = $2, updated_at = $2 WHERE id = $3",
    )
    .bind(&hash)
    .bind(now)
    .bind(user.id)
    .execute(&mut *tx)
    .await?;

    revoke_user_sessions(&mut tx, user.id, caller.session_id, now).await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct RecoverPasswordRequest {
    pub email: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/recover-password",
    tag = "auth",
    request_body = RecoverPasswordRequest,
    responses((status = 202, description = "Solicitação aceita"))
)]
pub async fn recover_password(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<RecoverPasswordRequest>,
) -> AppResult<StatusCode> {
    let raw = req.email.as_deref().unwrap_or_default().trim();
    if raw.is_empty() {
        return Err(AppError::invalid("email", "obrigatório"));
    }
    if !is_valid_email(raw) {
        return Err(AppError::invalid("email", "e-mail inválido"));
    }
    let email = normalize_email(raw);
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    if let Some(user) = load_user_by_email(&mut tx, &email).await? {
        let (token, hash) = new_opaque_token();
        let minutes = state.settings.password_reset_ttl_minutes;
        let expires = now + Duration::minutes(minutes);
        let client = client_info(&headers);
        sqlx::query(
            r#"
            INSERT INTO public.password_reset_token (id, user_id, token_hash, expires_at, ip, created_at)
            VALUES ($1, $2, $3, $4, $5, $6)
            "#,
        )
        .bind(new_id())
        .bind(user.id)
        .bind(&hash)
        .bind(expires)
        .bind(&client.ip)
        .bind(now)
        .execute(&mut *tx)
        .await?;

        Mailer::enqueue(
            &mut *tx,
            None,
            &user.email,
            "reset_password",
            &json!({
                "name": user.name,
                "link": format!("{}/auth/change-password?token={token}", state.settings.web_url.trim_end_matches('/')),
                "minutes": minutes.to_string(),
            }),
        )
        .await?;
    }
    tx.commit().await?;
    Ok(StatusCode::ACCEPTED)
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ResetPasswordRequest {
    pub token: Option<String>,
    pub new_password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/reset-password",
    tag = "auth",
    request_body = ResetPasswordRequest,
    responses((status = 204, description = "Senha redefinida"))
)]
pub async fn reset_password(
    State(state): State<Arc<AppState>>,
    Json(req): Json<ResetPasswordRequest>,
) -> AppResult<StatusCode> {
    let mut errs = ValidationErrors::new();
    if req.token.as_deref().is_none_or(|s| s.trim().is_empty()) {
        errs.add("token", "obrigatório");
    }
    if req.new_password.is_none() {
        errs.add("newPassword", "não deve ser nulo");
    }
    errs.check()?;

    let token = req.token.unwrap();
    let new_pw = req.new_password.unwrap();
    let now = now_utc();

    let mut tx = state.db.begin().await?;
    let reset: Option<(Uuid, Uuid)> = sqlx::query_as(
        r#"
        SELECT id, user_id FROM public.password_reset_token
        WHERE token_hash = $1 AND used_at IS NULL AND expires_at > $2
        FOR UPDATE
        "#,
    )
    .bind(sha256_hex(&token))
    .bind(now)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((reset_id, user_id)) = reset else {
        return Err(AppError::invalid("token", "Link inválido ou expirado."));
    };

    let user = load_user_by_id(&mut tx, user_id, true).await?;
    let policy = password_policy_errors(Some(&new_pw), &user.email);
    if !policy.is_empty() {
        let mut ve = ValidationErrors::new();
        for msg in policy {
            ve.add("newPassword", msg);
        }
        ve.check()?;
    }

    let hash = state
        .passwords
        .hash(new_pw)
        .await
        .map_err(AppError::Internal)?;

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET password_hash = $1, password_changed_at = $2, failed_login_count = 0, locked_until = NULL, updated_at = $2
        WHERE id = $3
        "#,
    )
    .bind(&hash)
    .bind(now)
    .bind(user.id)
    .execute(&mut *tx)
    .await?;

    sqlx::query("UPDATE public.password_reset_token SET used_at = $1 WHERE id = $2")
        .bind(now)
        .bind(reset_id)
        .execute(&mut *tx)
        .await?;
    sqlx::query(
        "UPDATE public.password_reset_token SET used_at = $1 WHERE user_id = $2 AND used_at IS NULL",
    )
    .bind(now)
    .bind(user.id)
    .execute(&mut *tx)
    .await?;

    revoke_user_sessions(&mut tx, user.id, None, now).await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}

// ---- Profile (/v1/auth/me)

async fn build_me_response(state: &AppState, caller: &Caller) -> AppResult<MeResponse> {
    if caller.company_id.is_empty() {
        return Err(AppError::unauthorized(
            "token_invalid",
            "Token de acesso inválido ou expirado.",
        ));
    }
    let Some(mid) = caller.membership_id else {
        return Err(AppError::unauthorized(
            "token_invalid",
            "Token de acesso inválido ou expirado.",
        ));
    };
    let access = state
        .access_cache
        .load(&state.db, &caller.company_id, mid)
        .await?;

    let mut conn = state.db.acquire().await?;
    let user = load_user_by_id(&mut conn, caller.user_id, false).await?;
    let company: CompanyBasicRow = sqlx::query_as(
        "SELECT id, legal_name, trade_name, status, logo_path FROM public.company WHERE id = $1",
    )
    .bind(&caller.company_id)
    .fetch_optional(&mut *conn)
    .await?
    .ok_or_else(err_inactive)?;
    let companies = companies_view(active_companies(&mut conn, caller.user_id).await?);

    Ok(MeResponse {
        user: user_view(state, &user),
        company: company_view(state, &company),
        roles: access.roles.clone(),
        permissions: access.visible_permissions(),
        stores: access.store_ids.iter().map(Uuid::to_string).collect(),
        companies,
    })
}

#[utoipa::path(
    get,
    path = "/v1/auth/me",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Perfil do usuário autenticado", body = MeResponse))
)]
pub async fn me(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<MeResponse>> {
    Ok(Json(build_me_response(&state, &caller).await?))
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct UpdateMeRequest {
    pub name: Option<String>,
    pub phone: Option<String>,
    pub locale: Option<String>,
}

#[utoipa::path(
    put,
    path = "/v1/auth/me",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = UpdateMeRequest,
    responses((status = 200, description = "Perfil atualizado", body = MeResponse))
)]
pub async fn update_me(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<UpdateMeRequest>,
) -> AppResult<Json<MeResponse>> {
    let mut errs = ValidationErrors::new();
    check_not_blank_max(&mut errs, "name", req.name.as_deref(), 255);
    check_max(&mut errs, "phone", req.phone.as_deref(), 30);
    check_max(&mut errs, "locale", req.locale.as_deref(), 10);
    errs.check()?;

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET name = $1, phone = $2, locale = COALESCE($3, locale), updated_at = $4
        WHERE id = $5
        "#,
    )
    .bind(req.name.unwrap())
    .bind(&req.phone)
    .bind(&req.locale)
    .bind(now_utc())
    .bind(caller.user_id)
    .execute(&state.db)
    .await?;

    Ok(Json(build_me_response(&state, &caller).await?))
}

#[utoipa::path(
    put,
    path = "/v1/auth/me/avatar",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Avatar atualizado", body = MeResponse))
)]
pub async fn put_avatar(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    multipart: Multipart,
) -> AppResult<Json<MeResponse>> {
    let (data, _) = read_multipart_file(multipart).await?;
    let prefix = format!("users/{}/avatar", caller.user_id);
    let new_key = state.images.upload_image(&prefix, data).await?;

    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> =
        sqlx::query_scalar("SELECT avatar_path FROM public.custom_user WHERE id = $1 FOR UPDATE")
            .bind(caller.user_id)
            .fetch_optional(&mut *tx)
            .await?;
    let res = sqlx::query(
        "UPDATE public.custom_user SET avatar_path = $1, updated_at = $2 WHERE id = $3",
    )
    .bind(&new_key)
    .bind(now_utc())
    .bind(caller.user_id)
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

    Ok(Json(build_me_response(&state, &caller).await?))
}

#[utoipa::path(
    delete,
    path = "/v1/auth/me/avatar",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses((status = 204, description = "Avatar removido"))
)]
pub async fn delete_avatar(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<StatusCode> {
    let mut tx = state.db.begin().await?;
    let prev: Option<Option<String>> =
        sqlx::query_scalar("SELECT avatar_path FROM public.custom_user WHERE id = $1 FOR UPDATE")
            .bind(caller.user_id)
            .fetch_optional(&mut *tx)
            .await?;
    sqlx::query("UPDATE public.custom_user SET avatar_path = NULL, updated_at = $1 WHERE id = $2")
        .bind(now_utc())
        .bind(caller.user_id)
        .execute(&mut *tx)
        .await?;
    tx.commit().await?;
    if let Some(Some(old)) = prev {
        state.images.delete(&old).await;
    }
    Ok(StatusCode::NO_CONTENT)
}

// ---- Public invitations

#[derive(Debug, FromRow)]
struct PendingInvitationRow {
    id: Uuid,
    company_id: String,
    email: String,
    role_ids: Vec<Uuid>,
    store_ids: Vec<Uuid>,
    expires_at: DateTime<Utc>,
}

async fn load_pending_invitation(
    conn: &mut sqlx::PgConnection,
    raw_token: &str,
) -> AppResult<PendingInvitationRow> {
    sqlx::query_as(
        r#"
        SELECT id, company_id, email, role_ids, store_ids, expires_at
        FROM public.invitation
        WHERE token_hash = $1 AND status = 'pending' AND expires_at > now()
        "#,
    )
    .bind(sha256_hex(raw_token))
    .fetch_optional(&mut *conn)
    .await?
    .ok_or_else(AppError::not_found)
}

#[utoipa::path(
    get,
    path = "/v1/auth/invitations/{token}",
    tag = "auth",
    params(("token" = String, Path, description = "Token do convite")),
    responses(
        (status = 200, description = "Convite pendente", body = PublicInvitationView),
        (status = 404, description = "Convite inválido ou expirado")
    )
)]
pub async fn get_invitation(
    State(state): State<Arc<AppState>>,
    Path(token): Path<String>,
) -> AppResult<Json<PublicInvitationView>> {
    let mut conn = state.db.acquire().await?;
    let inv = load_pending_invitation(&mut conn, &token).await?;
    let trade_name: String =
        sqlx::query_scalar("SELECT trade_name FROM public.company WHERE id = $1")
            .bind(&inv.company_id)
            .fetch_optional(&mut *conn)
            .await?
            .ok_or_else(AppError::not_found)?;
    let has_account: bool =
        sqlx::query_scalar("SELECT EXISTS (SELECT 1 FROM public.custom_user WHERE email = $1)")
            .bind(&inv.email)
            .fetch_one(&mut *conn)
            .await?;
    Ok(Json(PublicInvitationView {
        company_name: trade_name,
        email: inv.email,
        has_account,
        expires_at: inv.expires_at,
    }))
}

#[derive(Debug, Default, Deserialize, ToSchema)]
pub struct AcceptInvitationRequest {
    pub name: Option<String>,
    pub password: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/invitations/{token}/accept",
    tag = "auth",
    params(("token" = String, Path, description = "Token do convite")),
    request_body = Option<AcceptInvitationRequest>,
    responses(
        (status = 200, description = "Convite aceito", body = Value),
        (status = 404, description = "Convite inválido ou expirado"),
        (status = 409, description = "Usuário já faz parte da empresa")
    )
)]
pub async fn accept_invitation(
    OptionalCaller(caller): OptionalCaller,
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Path(token): Path<String>,
    body: Option<Json<AcceptInvitationRequest>>,
) -> AppResult<Json<Value>> {
    let req = body.map(|b| b.0).unwrap_or_default();

    let (inv, existing) = {
        let mut conn = state.db.acquire().await?;
        let inv = load_pending_invitation(&mut conn, &token).await?;
        let existing = load_user_by_email(&mut conn, &inv.email).await?;
        (inv, existing)
    };

    let signed_in_id = caller.as_ref().map(|c| c.user_id);
    let user_id: Uuid;
    let new_hash: Option<String>;
    let by_password: bool;

    if let Some(ex) = existing {
        by_password = signed_in_id != Some(ex.id);
        if by_password {
            let Some(pw) = req.password.as_deref() else {
                return Err(err_invalid_credentials());
            };
            let (ok, _) = state
                .passwords
                .verify(pw.to_string(), ex.password_hash.clone())
                .await
                .map_err(AppError::Internal)?;
            if !ok {
                return Err(err_invalid_credentials());
            }
        }
        let already_member: bool = sqlx::query_scalar(
            "SELECT EXISTS (SELECT 1 FROM public.user_company WHERE user_id = $1 AND company_id = $2)",
        )
        .bind(ex.id)
        .bind(&inv.company_id)
        .fetch_one(&state.db)
        .await?;
        if already_member {
            return Err(AppError::conflict(
                "duplicate",
                "Você já faz parte desta empresa.",
            ));
        }
        user_id = ex.id;
        new_hash = None;
    } else {
        by_password = false;
        let mut errs = ValidationErrors::new();
        if req.name.as_deref().is_none_or(|s| s.trim().is_empty()) {
            errs.add("name", "Informe o nome.");
        }
        for msg in password_policy_errors(req.password.as_deref(), &inv.email) {
            errs.add("password", msg);
        }
        errs.check()?;
        user_id = new_id();
        new_hash = Some(
            state
                .passwords
                .hash(req.password.unwrap())
                .await
                .map_err(AppError::Internal)?,
        );
    }

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    if let Some(hash) = new_hash {
        sqlx::query(
            r#"
            INSERT INTO public.custom_user (id, created_at, updated_at, name, email, password_hash)
            VALUES ($1, $2, $2, $3, $4, $5)
            "#,
        )
        .bind(user_id)
        .bind(now)
        .bind(req.name.as_deref().unwrap().trim())
        .bind(&inv.email)
        .bind(&hash)
        .execute(&mut *tx)
        .await?;
    }

    let status: String =
        sqlx::query_scalar("SELECT status FROM public.invitation WHERE id = $1 FOR UPDATE")
            .bind(inv.id)
            .fetch_one(&mut *tx)
            .await?;
    if status != "pending" {
        return Err(AppError::not_found());
    }

    sqlx::query(
        r#"
        UPDATE public.invitation
        SET status = 'accepted', accepted_at = $1, accepted_user_id = $2
        WHERE id = $3
        "#,
    )
    .bind(now)
    .bind(user_id)
    .bind(inv.id)
    .execute(&mut *tx)
    .await?;

    let roles = existing_roles(&mut tx, &inv.company_id, &inv.role_ids).await?;
    let stores = existing_stores(&mut tx, &inv.company_id, &inv.store_ids).await?;
    let mut rev_id = None;
    create_membership(
        &mut tx,
        &mut rev_id,
        &inv.company_id,
        signed_in_id,
        now,
        user_id,
        roles,
        stores,
        false,
    )
    .await?;

    check_user_limit(&mut tx, &inv.company_id).await?;
    tx.commit().await?;

    state
        .access_cache
        .invalidate_tenant(&state.db, &inv.company_id)
        .await;

    if by_password {
        let has_mfa: bool = sqlx::query_scalar(
            "SELECT totp_enabled_at IS NOT NULL FROM public.custom_user WHERE id = $1",
        )
        .bind(user_id)
        .fetch_one(&state.db)
        .await?;
        if has_mfa {
            return Ok(Json(mfa::issue_mfa_challenge(
                &state,
                user_id,
                Some(&inv.company_id),
            )?));
        }
    }

    let mut issue_tx = state.db.begin().await?;
    let user_row = load_user_by_id(&mut issue_tx, user_id, false).await?;
    let (resp, _) = issue_tokens(
        &state,
        &mut issue_tx,
        &user_row,
        &inv.company_id,
        None,
        &client_info(&headers),
    )
    .await?;
    issue_tx.commit().await?;
    Ok(Json(serde_json::to_value(resp).unwrap()))
}
