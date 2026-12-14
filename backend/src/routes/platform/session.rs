use std::sync::Arc;

use axum::{
    Json, Router,
    extract::State,
    http::{HeaderMap, StatusCode},
    routing::{get, post, put},
};
use chrono::{DateTime, Duration, Utc};
use serde::{Deserialize, Serialize};
use serde_json::json;
use sqlx::{FromRow, Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    audit::record_platform_audit,
    auth::PlatformCaller,
    crypto::{
        Passwords, check_totp, generate_totp_secret, new_opaque_token, password_policy_errors,
        sha256_hex, totp_url,
    },
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc},
};

const MAX_FAILED: i32 = 5;
const CHALLENGE_TTL_MINS: i64 = 5;
const REFRESH_TTL_HOURS: i64 = 12;
const TOTP_ISSUER: &str = "Decisão";
const LOCKED_MSG: &str =
    "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.";

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/platform/auth/signin", post(platform_signin))
        .route("/v1/platform/auth/verify", post(platform_verify))
        .route("/v1/platform/auth/refresh", post(platform_refresh))
        .route("/v1/platform/auth/signout", post(platform_signout))
        .route("/v1/platform/auth/me", get(platform_me))
        .route("/v1/platform/auth/password", put(platform_change_password))
}

#[derive(Debug, Clone, FromRow)]
pub struct PlatformAccountRow {
    pub id: Uuid,
    pub email: String,
    pub name: String,
    pub password_hash: String,
    pub role: String,
    pub status: String,
    pub partner_id: Option<Uuid>,
    pub totp_secret: Option<String>,
    pub totp_enabled_at: Option<DateTime<Utc>>,
    pub totp_last_step: i64,
    pub failed_login_count: i32,
    pub locked_until: Option<DateTime<Utc>>,
    pub last_login_at: Option<DateTime<Utc>>,
    pub created_at: DateTime<Utc>,
}

pub const ACCOUNT_COLUMNS: &str = "id, email, name, password_hash, role, status, partner_id, \
    totp_secret, totp_enabled_at, totp_last_step, failed_login_count, locked_until, last_login_at, created_at";

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformAccountView {
    pub id: Uuid,
    pub email: String,
    pub name: String,
    pub role: String,
    pub status: String,
    pub partner_id: Option<Uuid>,
    pub mfa_enabled: bool,
    pub last_login_at: Option<DateTime<Utc>>,
    pub created_at: DateTime<Utc>,
}

impl From<&PlatformAccountRow> for PlatformAccountView {
    fn from(a: &PlatformAccountRow) -> Self {
        Self {
            id: a.id,
            email: a.email.clone(),
            name: a.name.clone(),
            role: a.role.clone(),
            status: a.status.clone(),
            partner_id: a.partner_id,
            mfa_enabled: a.totp_enabled_at.is_some(),
            last_login_at: a.last_login_at,
            created_at: a.created_at,
        }
    }
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformSigninInput {
    pub email: String,
    pub password: String,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformSigninResponse {
    pub step: &'static str,
    pub challenge: String,
    pub challenge_expires_at: DateTime<Utc>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub secret: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub otpauth_url: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformVerifyInput {
    pub challenge: String,
    pub code: String,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformAuthResponse {
    pub access_token: String,
    pub access_token_expires_at: DateTime<Utc>,
    pub refresh_token: String,
    pub refresh_token_expires_at: DateTime<Utc>,
    pub account: PlatformAccountView,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformRefreshInput {
    pub refresh_token: String,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PlatformChangePasswordInput {
    pub current_password: String,
    pub new_password: String,
}

pub fn normalize_email(raw: &str) -> String {
    raw.trim().to_lowercase()
}

pub fn extract_client_meta(headers: &HeaderMap) -> (Option<String>, Option<String>) {
    let ip = headers
        .get("cf-connecting-ip")
        .or_else(|| headers.get("x-forwarded-for"))
        .and_then(|v| v.to_str().ok())
        .and_then(|s| s.split(',').next())
        .map(|s| s.trim().chars().take(45).collect::<String>())
        .filter(|s| !s.is_empty());
    let ua = headers
        .get(axum::http::header::USER_AGENT)
        .and_then(|v| v.to_str().ok())
        .map(|s| s.trim().chars().take(500).collect::<String>())
        .filter(|s| !s.is_empty());
    (ip, ua)
}

/// Creates a platform account (used both by POST /v1/platform/accounts and CLI `platform-operator`).
#[allow(clippy::too_many_arguments)]
pub async fn create_platform_account(
    tx: &mut Transaction<'_, Postgres>,
    actor: Option<Uuid>,
    ip: Option<&str>,
    passwords: &Passwords,
    email: &str,
    name: &str,
    password: &str,
    role: &str,
    partner_id: Option<Uuid>,
    now: DateTime<Utc>,
) -> AppResult<Uuid> {
    let taken: bool =
        sqlx::query_scalar("SELECT EXISTS(SELECT 1 FROM public.platform_account WHERE email = $1)")
            .bind(email)
            .fetch_one(&mut **tx)
            .await?;
    if taken {
        return Err(AppError::conflict(
            "email_already_registered",
            "E-mail já cadastrado.",
        ));
    }
    let id = new_id();
    let hash = passwords
        .hash(password.to_string())
        .await
        .map_err(AppError::Internal)?;

    sqlx::query(
        r#"
        INSERT INTO public.platform_account (
            id, email, name, password_hash, role, partner_id, created_at, created_by
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        "#,
    )
    .bind(id)
    .bind(email)
    .bind(name)
    .bind(&hash)
    .bind(role)
    .bind(partner_id)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    record_platform_audit(
        tx,
        actor,
        ip,
        now,
        "account.created",
        "account",
        &id.to_string(),
        &json!({ "email": email, "role": role, "partnerId": partner_id }),
    )
    .await?;
    Ok(id)
}

async fn record_fail_and_commit(
    mut tx: Transaction<'_, Postgres>,
    acc: &PlatformAccountRow,
    now: DateTime<Utc>,
    err: AppError,
) -> AppError {
    let (count, locked) = if acc.failed_login_count + 1 >= MAX_FAILED {
        (0, Some(now + Duration::minutes(15)))
    } else {
        (acc.failed_login_count + 1, acc.locked_until)
    };
    if sqlx::query(
        "UPDATE public.platform_account SET failed_login_count = $1, locked_until = $2 WHERE id = $3",
    )
    .bind(count)
    .bind(locked)
    .bind(acc.id)
    .execute(&mut *tx)
    .await
    .is_ok()
    {
        let _ = tx.commit().await;
    }
    err
}

async fn issue_session(
    state: &AppState,
    tx: &mut Transaction<'_, Postgres>,
    headers: &HeaderMap,
    acc: &PlatformAccountRow,
    family_id: Uuid,
    now: DateTime<Utc>,
) -> AppResult<PlatformAuthResponse> {
    let (refresh_token, token_hash) = new_opaque_token();
    let refresh_expires = now + Duration::hours(REFRESH_TTL_HOURS);
    let (ip, ua) = extract_client_meta(headers);

    sqlx::query(
        r#"
        INSERT INTO public.platform_session (
            id, account_id, family_id, token_hash, expires_at, user_agent, ip, created_at
        )
        VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
        "#,
    )
    .bind(new_id())
    .bind(acc.id)
    .bind(family_id)
    .bind(&token_hash)
    .bind(refresh_expires)
    .bind(&ua)
    .bind(&ip)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    let access_expires = now + Duration::seconds(state.settings.access_token_ttl_seconds);
    let access_token = state
        .jwt
        .issue_platform(
            acc.id,
            &acc.email,
            &acc.role,
            family_id,
            false,
            now,
            access_expires,
        )
        .map_err(AppError::Internal)?;

    Ok(PlatformAuthResponse {
        access_token,
        access_token_expires_at: access_expires,
        refresh_token,
        refresh_token_expires_at: refresh_expires,
        account: PlatformAccountView::from(acc),
    })
}

#[utoipa::path(
    post,
    path = "/v1/platform/auth/signin",
    tag = "platform",
    request_body = PlatformSigninInput,
    responses((status = 200, body = PlatformSigninResponse))
)]
pub async fn platform_signin(
    State(state): State<Arc<AppState>>,
    Json(input): Json<PlatformSigninInput>,
) -> AppResult<Json<PlatformSigninResponse>> {
    let mut errs = ValidationErrors::default();
    if input.email.trim().is_empty() {
        errs.add("email", "Informe o e-mail.");
    }
    if input.password.is_empty() {
        errs.add("password", "Informe a senha.");
    }
    errs.check()?;

    let now = now_utc();
    let email = normalize_email(&input.email);
    let mut tx = state.db.begin().await?;
    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE email = $1 FOR UPDATE");
    let acc: Option<PlatformAccountRow> = sqlx::query_as(&sql)
        .bind(&email)
        .fetch_optional(&mut *tx)
        .await?;

    let Some(acc) = acc else {
        state.passwords.dummy_verify().await;
        return Err(AppError::unauthorized(
            "invalid_credentials",
            "E-mail ou senha inválidos.",
        ));
    };
    if acc.locked_until.is_some_and(|l| l > now) {
        return Err(AppError::unauthorized("account_locked", LOCKED_MSG));
    }

    let (ok, needs_rehash) = state
        .passwords
        .verify(input.password.clone(), acc.password_hash.clone())
        .await
        .map_err(AppError::Internal)?;
    if !ok {
        return Err(record_fail_and_commit(
            tx,
            &acc,
            now,
            AppError::unauthorized("invalid_credentials", "E-mail ou senha inválidos."),
        )
        .await);
    }
    if acc.status != "active" {
        return Err(AppError::forbidden(
            "account_blocked",
            "Esta conta está bloqueada.",
        ));
    }
    if needs_rehash {
        if let Ok(rehashed) = state.passwords.hash(input.password).await {
            let _ = sqlx::query(
                "UPDATE public.platform_account SET password_hash = $2 WHERE id = $1",
            )
            .bind(acc.id)
            .bind(&rehashed)
            .execute(&mut *tx)
            .await;
        }
    }

    let (step, secret, otpauth_url) = if acc.totp_enabled_at.is_none() {
        let sec = generate_totp_secret();
        let sealed = state.sealer.seal(&sec).map_err(AppError::Internal)?;
        sqlx::query("UPDATE public.platform_account SET totp_secret = $1 WHERE id = $2")
            .bind(&sealed)
            .bind(acc.id)
            .execute(&mut *tx)
            .await?;
        let url = totp_url(TOTP_ISSUER, &acc.email, &sec);
        ("setup", Some(sec), Some(url))
    } else {
        ("totp", None, None)
    };

    let expires = now + Duration::minutes(CHALLENGE_TTL_MINS);
    let challenge = state
        .jwt
        .issue_platform(acc.id, &acc.email, &acc.role, new_id(), true, now, expires)
        .map_err(AppError::Internal)?;
    tx.commit().await?;

    Ok(Json(PlatformSigninResponse {
        step,
        challenge,
        challenge_expires_at: expires,
        secret,
        otpauth_url,
    }))
}

#[utoipa::path(
    post,
    path = "/v1/platform/auth/verify",
    tag = "platform",
    request_body = PlatformVerifyInput,
    responses((status = 200, body = PlatformAuthResponse))
)]
pub async fn platform_verify(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(input): Json<PlatformVerifyInput>,
) -> AppResult<Json<PlatformAuthResponse>> {
    let mut errs = ValidationErrors::default();
    if input.challenge.trim().is_empty() {
        errs.add("challenge", "Informe o desafio.");
    }
    if input.code.trim().is_empty() {
        errs.add("code", "Informe o código.");
    }
    errs.check()?;

    let claims = state
        .jwt
        .validate_platform(input.challenge.trim(), true)
        .map_err(|code| {
            AppError::unauthorized(code, "O tempo para o código acabou. Entre de novo.")
        })?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE id = $1 FOR UPDATE");
    let mut acc: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(claims.account_id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(|| AppError::unauthorized("token_invalid", "Entre de novo."))?;

    let Some(ref sealed) = acc.totp_secret else {
        return Err(AppError::unauthorized("token_invalid", "Entre de novo."));
    };
    if acc.locked_until.is_some_and(|l| l > now) {
        return Err(AppError::unauthorized("account_locked", LOCKED_MSG));
    }
    if acc.status != "active" {
        return Err(AppError::forbidden(
            "account_blocked",
            "Esta conta está bloqueada.",
        ));
    }
    let secret = state.sealer.open(sealed).map_err(AppError::Internal)?;
    let Some(step) = check_totp(&secret, &input.code, now.timestamp(), acc.totp_last_step) else {
        return Err(record_fail_and_commit(
            tx,
            &acc,
            now,
            AppError::unauthorized(
                "invalid_code",
                "Código inválido. Confira o horário do celular e tente o próximo.",
            ),
        )
        .await);
    };

    let was_setup = acc.totp_enabled_at.is_none();
    sqlx::query(
        r#"
        UPDATE public.platform_account
        SET totp_last_step = $1,
            totp_enabled_at = COALESCE(totp_enabled_at, $2),
            failed_login_count = 0,
            locked_until = NULL,
            last_login_at = $2
        WHERE id = $3
        "#,
    )
    .bind(step)
    .bind(now)
    .bind(acc.id)
    .execute(&mut *tx)
    .await?;

    acc.totp_enabled_at = acc.totp_enabled_at.or(Some(now));
    acc.last_login_at = Some(now);
    let (ip, _) = extract_client_meta(&headers);

    if was_setup {
        record_platform_audit(
            &mut tx,
            Some(acc.id),
            ip.as_deref(),
            now,
            "mfa.enabled",
            "account",
            &acc.id.to_string(),
            &json!({}),
        )
        .await?;
    }
    record_platform_audit(
        &mut tx,
        Some(acc.id),
        ip.as_deref(),
        now,
        "signin",
        "account",
        &acc.id.to_string(),
        &json!({}),
    )
    .await?;

    let resp = issue_session(&state, &mut tx, &headers, &acc, new_id(), now).await?;
    tx.commit().await?;
    Ok(Json(resp))
}

#[utoipa::path(
    post,
    path = "/v1/platform/auth/refresh",
    tag = "platform",
    request_body = PlatformRefreshInput,
    responses((status = 200, body = PlatformAuthResponse))
)]
pub async fn platform_refresh(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(input): Json<PlatformRefreshInput>,
) -> AppResult<Json<PlatformAuthResponse>> {
    if input.refresh_token.trim().is_empty() {
        return Err(AppError::invalid("refreshToken", "Informe o token."));
    }
    let hash = sha256_hex(input.refresh_token.trim());
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let row: Option<(Uuid, Uuid, Uuid, DateTime<Utc>, Option<DateTime<Utc>>)> = sqlx::query_as(
        r#"
        SELECT id, account_id, family_id, expires_at, revoked_at
        FROM public.platform_session
        WHERE token_hash = $1
        FOR UPDATE
        "#,
    )
    .bind(&hash)
    .fetch_optional(&mut *tx)
    .await?;

    let Some((sess_id, account_id, family_id, expires_at, revoked_at)) = row else {
        return Err(AppError::unauthorized(
            "token_invalid",
            "Sessão inválida. Entre de novo.",
        ));
    };
    if revoked_at.is_some() {
        // Reuse detection: revoke entire session family
        sqlx::query(
            "UPDATE public.platform_session SET revoked_at = $2 WHERE family_id = $1 AND revoked_at IS NULL",
        )
        .bind(family_id)
        .bind(now)
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;
        return Err(AppError::unauthorized(
            "token_invalid",
            "Sessão inválida. Entre de novo.",
        ));
    }
    if expires_at <= now {
        return Err(AppError::unauthorized(
            "token_expired",
            "Sessão expirada. Entre de novo.",
        ));
    }

    sqlx::query("UPDATE public.platform_session SET revoked_at = $2 WHERE id = $1")
        .bind(sess_id)
        .bind(now)
        .execute(&mut *tx)
        .await?;

    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE id = $1");
    let acc: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(account_id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(|| AppError::unauthorized("token_invalid", "Sessão inválida."))?;
    if acc.status != "active" {
        return Err(AppError::forbidden(
            "account_blocked",
            "Esta conta está bloqueada.",
        ));
    }

    let resp = issue_session(&state, &mut tx, &headers, &acc, family_id, now).await?;
    tx.commit().await?;
    Ok(Json(resp))
}

#[utoipa::path(
    post,
    path = "/v1/platform/auth/signout",
    tag = "platform",
    request_body = PlatformRefreshInput,
    responses((status = 204))
)]
pub async fn platform_signout(
    State(state): State<Arc<AppState>>,
    Json(input): Json<PlatformRefreshInput>,
) -> AppResult<StatusCode> {
    if !input.refresh_token.trim().is_empty() {
        let hash = sha256_hex(input.refresh_token.trim());
        let now = now_utc();
        sqlx::query(
            r#"
            UPDATE public.platform_session
            SET revoked_at = $2
            WHERE family_id = (SELECT family_id FROM public.platform_session WHERE token_hash = $1)
              AND revoked_at IS NULL
            "#,
        )
        .bind(&hash)
        .bind(now)
        .execute(&state.db)
        .await?;
    }
    Ok(StatusCode::NO_CONTENT)
}

#[utoipa::path(
    get,
    path = "/v1/platform/auth/me",
    tag = "platform",
    responses((status = 200, body = PlatformAccountView)),
    security(("platformAuth" = []))
)]
pub async fn platform_me(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
) -> AppResult<Json<PlatformAccountView>> {
    let sql = format!("SELECT {ACCOUNT_COLUMNS} FROM public.platform_account WHERE id = $1");
    let acc: PlatformAccountRow = sqlx::query_as(&sql)
        .bind(caller.account_id)
        .fetch_optional(&state.db)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(PlatformAccountView::from(&acc)))
}

#[utoipa::path(
    put,
    path = "/v1/platform/auth/password",
    tag = "platform",
    request_body = PlatformChangePasswordInput,
    responses((status = 204)),
    security(("platformAuth" = []))
)]
pub async fn platform_change_password(
    State(state): State<Arc<AppState>>,
    caller: PlatformCaller,
    Json(input): Json<PlatformChangePasswordInput>,
) -> AppResult<StatusCode> {
    let mut errs = ValidationErrors::default();
    if input.current_password.is_empty() {
        errs.add("currentPassword", "Informe a senha atual.");
    }
    for msg in password_policy_errors(Some(&input.new_password), &caller.email) {
        errs.add("newPassword", msg);
    }
    errs.check()?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let hash: String = sqlx::query_scalar(
        "SELECT password_hash FROM public.platform_account WHERE id = $1 FOR UPDATE",
    )
    .bind(caller.account_id)
    .fetch_one(&mut *tx)
    .await?;

    let (ok, _) = state
        .passwords
        .verify(input.current_password, hash)
        .await
        .map_err(AppError::Internal)?;
    if !ok {
        return Err(AppError::invalid("currentPassword", "Senha atual incorreta."));
    }

    let next_hash = state
        .passwords
        .hash(input.new_password)
        .await
        .map_err(AppError::Internal)?;
    sqlx::query(
        "UPDATE public.platform_account SET password_hash = $2, updated_at = $3 WHERE id = $1",
    )
    .bind(caller.account_id)
    .bind(&next_hash)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    // End other sessions
    sqlx::query(
        "UPDATE public.platform_session SET revoked_at = $2 WHERE account_id = $1 AND family_id <> $3 AND revoked_at IS NULL",
    )
    .bind(caller.account_id)
    .bind(now)
    .bind(caller.session_id)
    .execute(&mut *tx)
    .await?;

    record_platform_audit(
        &mut tx,
        Some(caller.account_id),
        caller.ip.as_deref(),
        now,
        "password.changed",
        "account",
        &caller.account_id.to_string(),
        &json!({}),
    )
    .await?;
    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT)
}
