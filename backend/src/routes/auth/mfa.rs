use std::sync::Arc;

use axum::{
    Json,
    extract::State,
    http::{HeaderMap, StatusCode},
    response::{IntoResponse, Response},
};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sqlx::{Postgres, Transaction};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    crypto::{
        check_totp, generate_totp_secret, is_recovery_code, new_recovery_codes, take_recovery_code,
        totp_url,
    },
    error::{AppError, AppResult, ValidationErrors},
    ids::now_utc,
    mail::Mailer,
};
use crate::routes::auth::{
    AuthResponse, UserRow, choose_company, client_info, issue_tokens, load_user_by_id,
    record_failed_login, revoke_user_sessions,
};

const TOTP_ISSUER: &str = "Decisão";

struct MfaState {
    secret: Option<String>,
    enabled_at: Option<DateTime<Utc>>,
    last_step: i64,
    codes: Vec<String>,
}

async fn load_mfa(tx: &mut Transaction<'_, Postgres>, user_id: Uuid) -> AppResult<MfaState> {
    let row: Option<(Option<String>, Option<DateTime<Utc>>, i64, Vec<String>)> = sqlx::query_as(
        r#"
        SELECT totp_secret, totp_enabled_at, totp_last_step, totp_recovery_codes
        FROM public.custom_user
        WHERE id = $1
        FOR UPDATE
        "#,
    )
    .bind(user_id)
    .fetch_optional(&mut **tx)
    .await?;

    let Some((secret, enabled_at, last_step, codes)) = row else {
        return Err(AppError::not_found());
    };
    Ok(MfaState {
        secret,
        enabled_at,
        last_step,
        codes,
    })
}

async fn verify_code(
    state: &AppState,
    tx: &mut Transaction<'_, Postgres>,
    user_id: Uuid,
    m: &mut MfaState,
    code: &str,
    now: DateTime<Utc>,
) -> AppResult<(bool, bool)> {
    if is_recovery_code(code) {
        let Some(remaining) = take_recovery_code(&m.codes, code) else {
            return Ok((false, true));
        };
        m.codes = remaining.clone();
        sqlx::query("UPDATE public.custom_user SET totp_recovery_codes = $2 WHERE id = $1")
            .bind(user_id)
            .bind(&remaining)
            .execute(&mut **tx)
            .await?;
        return Ok((true, true));
    }

    let Some(sealed) = &m.secret else {
        return Ok((false, false));
    };
    let secret = state.sealer.open(sealed).map_err(AppError::Internal)?;
    let Some(step) = check_totp(&secret, code, now.timestamp(), m.last_step) else {
        return Ok((false, false));
    };
    m.last_step = step;
    sqlx::query("UPDATE public.custom_user SET totp_last_step = $2 WHERE id = $1")
        .bind(user_id)
        .bind(step)
        .execute(&mut **tx)
        .await?;
    Ok((true, false))
}

pub fn issue_mfa_challenge(
    state: &AppState,
    user_id: Uuid,
    tenant: Option<&str>,
) -> AppResult<Value> {
    let now = now_utc();
    let (token, expires) = state
        .jwt
        .issue_mfa(user_id, tenant.unwrap_or_default(), now)
        .map_err(AppError::Internal)?;
    Ok(json!({
        "mfaRequired": true,
        "challenge": token,
        "challengeExpiresAt": expires,
    }))
}

/// Resets MFA for a user (used by company owner or platform support) and revokes all sessions.
/// Returns `true` if MFA was enabled before the reset.
pub async fn reset_user_mfa(
    tx: &mut Transaction<'_, Postgres>,
    user_id: Uuid,
    now: DateTime<Utc>,
) -> AppResult<bool> {
    let enabled: Option<bool> = sqlx::query_scalar(
        "SELECT totp_enabled_at IS NOT NULL FROM public.custom_user WHERE id = $1 FOR UPDATE",
    )
    .bind(user_id)
    .fetch_optional(&mut **tx)
    .await?;

    let Some(is_on) = enabled else {
        return Err(AppError::not_found());
    };
    if !is_on {
        return Ok(false);
    }

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET totp_secret = NULL, totp_enabled_at = NULL, totp_last_step = 0,
            totp_recovery_codes = '{}', updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(user_id)
    .bind(now)
    .execute(&mut **tx)
    .await?;

    revoke_user_sessions(tx, user_id, None, now).await?;
    Ok(true)
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct MfaVerifyRequest {
    pub challenge: Option<String>,
    pub code: Option<String>,
}

#[utoipa::path(
    post,
    path = "/v1/auth/mfa/verify",
    tag = "auth",
    request_body = MfaVerifyRequest,
    responses(
        (status = 200, description = "Segundo fator confirmado", body = AuthResponse),
        (status = 401, description = "Desafio expirado ou código inválido")
    )
)]
pub async fn mfa_verify(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Json(req): Json<MfaVerifyRequest>,
) -> AppResult<Json<AuthResponse>> {
    let mut errs = ValidationErrors::new();
    if req.challenge.as_deref().is_none_or(|s| s.trim().is_empty()) {
        errs.add("challenge", "obrigatório");
    }
    if req.code.as_deref().is_none_or(|s| s.trim().is_empty()) {
        errs.add("code", "obrigatório");
    }
    errs.check()?;

    let claims = state
        .jwt
        .validate_mfa(req.challenge.as_deref().unwrap())
        .map_err(|code| {
            AppError::unauthorized(code, "O desafio expirou. Entre de novo com a senha.")
        })?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let user = load_user_by_id(&mut tx, claims.user_id, true).await?;
    if user.locked_until.is_some_and(|t| t > now) {
        return Err(AppError::unauthorized(
            "account_locked",
            "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.",
        ));
    }

    let mut mfa = load_mfa(&mut tx, user.id).await?;
    if mfa.enabled_at.is_none() {
        return Err(AppError::unauthorized(
            "token_invalid",
            "O desafio não vale mais. Entre de novo com a senha.",
        ));
    }

    let (ok, used_recovery) =
        verify_code(&state, &mut tx, user.id, &mut mfa, req.code.as_deref().unwrap(), now).await?;
    if !ok {
        record_failed_login(&mut tx, &user, now).await?;
        tx.commit().await?;
        return Err(AppError::unauthorized(
            "invalid_code",
            "Código inválido ou já usado.",
        ));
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

    let requested = if claims.tenant.is_empty() {
        None
    } else {
        Some(claims.tenant.as_str())
    };
    let company_id = choose_company(&mut tx, &user, requested).await?;
    let (resp, _) = issue_tokens(
        &state,
        &mut tx,
        &user,
        &company_id,
        None,
        &client_info(&headers),
    )
    .await?;

    if used_recovery {
        Mailer::enqueue(
            &mut *tx,
            Some(&company_id),
            &user.email,
            "mfa_recovery_used",
            &json!({
                "name": user.name,
                "left": mfa.codes.len().to_string(),
                "link": format!("{}/account/security", state.settings.web_url.trim_end_matches('/')),
            }),
        )
        .await?;
    }

    tx.commit().await?;
    Ok(Json(resp))
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MfaStatusResponse {
    pub enabled: bool,
    pub enabled_at: Option<DateTime<Utc>>,
    pub recovery_codes_left: i32,
}

#[utoipa::path(
    get,
    path = "/v1/auth/mfa",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses((status = 200, description = "Status do segundo fator", body = MfaStatusResponse))
)]
pub async fn mfa_status(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<MfaStatusResponse>> {
    let (enabled_at, left): (Option<DateTime<Utc>>, i32) = sqlx::query_as(
        "SELECT totp_enabled_at, COALESCE(cardinality(totp_recovery_codes), 0) FROM public.custom_user WHERE id = $1",
    )
    .bind(caller.user_id)
    .fetch_one(&state.db)
    .await?;

    Ok(Json(MfaStatusResponse {
        enabled: enabled_at.is_some(),
        enabled_at,
        recovery_codes_left: if enabled_at.is_some() { left } else { 0 },
    }))
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct MfaSetupResponse {
    pub secret: String,
    pub otpauth_url: String,
}

#[utoipa::path(
    post,
    path = "/v1/auth/mfa/setup",
    tag = "auth",
    security(("bearerAuth" = [])),
    responses(
        (status = 200, description = "Segredo TOTP gerado", body = MfaSetupResponse),
        (status = 409, description = "Segundo fator já ativo")
    )
)]
pub async fn mfa_setup(
    caller: Caller,
    State(state): State<Arc<AppState>>,
) -> AppResult<Json<MfaSetupResponse>> {
    let mut tx = state.db.begin().await?;
    let mfa = load_mfa(&mut tx, caller.user_id).await?;
    if mfa.enabled_at.is_some() {
        return Err(AppError::conflict(
            "mfa_enabled",
            "O segundo fator já está ativo.",
        ));
    }
    let secret = generate_totp_secret();
    let sealed = state.sealer.seal(&secret).map_err(AppError::Internal)?;
    sqlx::query(
        "UPDATE public.custom_user SET totp_secret = $2, totp_last_step = 0 WHERE id = $1",
    )
    .bind(caller.user_id)
    .bind(&sealed)
    .execute(&mut *tx)
    .await?;
    tx.commit().await?;

    Ok(Json(MfaSetupResponse {
        otpauth_url: totp_url(TOTP_ISSUER, &caller.email, &secret),
        secret,
    }))
}

#[derive(Debug, Deserialize, ToSchema)]
pub struct MfaCodeRequest {
    pub code: Option<String>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct RecoveryCodesResponse {
    pub recovery_codes: Vec<String>,
}

async fn prepare_mfa_change(
    state: &AppState,
    caller: &Caller,
    req: MfaCodeRequest,
    app_only: bool,
    precheck: impl FnOnce(&MfaState) -> AppResult<()>,
) -> AppResult<(Transaction<'static, Postgres>, UserRow, DateTime<Utc>)> {
    let code = req
        .code
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .ok_or_else(|| AppError::invalid("code", "obrigatório"))?;

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let user = load_user_by_id(&mut tx, caller.user_id, true).await?;
    if user.locked_until.is_some_and(|t| t > now) {
        return Err(AppError::unauthorized(
            "account_locked",
            "Conta bloqueada por excesso de tentativas. Tente de novo em alguns minutos.",
        ));
    }
    let mut mfa = load_mfa(&mut tx, user.id).await?;
    precheck(&mfa)?;

    if app_only && is_recovery_code(code) {
        return Err(AppError::invalid("code", "Código inválido ou já usado."));
    }
    let (ok, _) = verify_code(state, &mut tx, user.id, &mut mfa, code, now).await?;
    if !ok {
        record_failed_login(&mut tx, &user, now).await?;
        tx.commit().await?;
        return Err(AppError::invalid("code", "Código inválido ou já usado."));
    }

    Ok((tx, user, now))
}

#[utoipa::path(
    post,
    path = "/v1/auth/mfa/enable",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = MfaCodeRequest,
    responses(
        (status = 200, description = "Segundo fator ativado", body = RecoveryCodesResponse),
        (status = 409, description = "Já ativo ou setup pendente")
    )
)]
pub async fn mfa_enable(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<MfaCodeRequest>,
) -> AppResult<Response> {
    let (mut tx, user, now) = prepare_mfa_change(&state, &caller, req, true, |m| {
        if m.enabled_at.is_some() {
            return Err(AppError::conflict(
                "mfa_enabled",
                "O segundo fator já está ativo.",
            ));
        }
        if m.secret.is_none() {
            return Err(AppError::conflict(
                "mfa_setup_required",
                "Comece pela leitura do QR code (setup).",
            ));
        }
        Ok(())
    })
    .await?;

    let (codes, hashes) = new_recovery_codes();
    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET totp_enabled_at = $2, totp_recovery_codes = $3, updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(user.id)
    .bind(now)
    .bind(&hashes)
    .execute(&mut *tx)
    .await?;

    revoke_user_sessions(&mut tx, user.id, caller.session_id, now).await?;
    let tid = if caller.company_id.is_empty() {
        None
    } else {
        Some(caller.company_id.as_str())
    };
    Mailer::enqueue(
        &mut *tx,
        tid,
        &user.email,
        "mfa_enabled",
        &json!({
            "name": user.name,
            "link": format!("{}/account/security", state.settings.web_url.trim_end_matches('/')),
        }),
    )
    .await?;

    tx.commit().await?;
    Ok((StatusCode::OK, Json(RecoveryCodesResponse { recovery_codes: codes })).into_response())
}

#[utoipa::path(
    post,
    path = "/v1/auth/mfa/disable",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = MfaCodeRequest,
    responses(
        (status = 204, description = "Segundo fator desativado"),
        (status = 409, description = "Segundo fator não está ativo")
    )
)]
pub async fn mfa_disable(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<MfaCodeRequest>,
) -> AppResult<Response> {
    let (mut tx, user, now) = prepare_mfa_change(&state, &caller, req, false, |m| {
        if m.enabled_at.is_none() {
            return Err(AppError::conflict(
                "mfa_disabled",
                "O segundo fator não está ativo.",
            ));
        }
        Ok(())
    })
    .await?;

    sqlx::query(
        r#"
        UPDATE public.custom_user
        SET totp_secret = NULL, totp_enabled_at = NULL, totp_last_step = 0,
            totp_recovery_codes = '{}', updated_at = $2
        WHERE id = $1
        "#,
    )
    .bind(user.id)
    .bind(now)
    .execute(&mut *tx)
    .await?;

    let tid = if caller.company_id.is_empty() {
        None
    } else {
        Some(caller.company_id.as_str())
    };
    Mailer::enqueue(
        &mut *tx,
        tid,
        &user.email,
        "mfa_disabled",
        &json!({
            "name": user.name,
            "by": "você mesmo",
            "link": format!("{}/account/security", state.settings.web_url.trim_end_matches('/')),
        }),
    )
    .await?;

    tx.commit().await?;
    Ok(StatusCode::NO_CONTENT.into_response())
}

#[utoipa::path(
    post,
    path = "/v1/auth/mfa/recovery-codes",
    tag = "auth",
    security(("bearerAuth" = [])),
    request_body = MfaCodeRequest,
    responses(
        (status = 200, description = "Novos códigos de recuperação", body = RecoveryCodesResponse),
        (status = 409, description = "Segundo fator não está ativo")
    )
)]
pub async fn mfa_recovery_codes(
    caller: Caller,
    State(state): State<Arc<AppState>>,
    Json(req): Json<MfaCodeRequest>,
) -> AppResult<Response> {
    let (mut tx, user, _now) = prepare_mfa_change(&state, &caller, req, true, |m| {
        if m.enabled_at.is_none() {
            return Err(AppError::conflict(
                "mfa_disabled",
                "O segundo fator não está ativo.",
            ));
        }
        Ok(())
    })
    .await?;

    let (codes, hashes) = new_recovery_codes();
    sqlx::query("UPDATE public.custom_user SET totp_recovery_codes = $2 WHERE id = $1")
        .bind(user.id)
        .bind(&hashes)
        .execute(&mut *tx)
        .await?;

    tx.commit().await?;
    Ok((StatusCode::OK, Json(RecoveryCodesResponse { recovery_codes: codes })).into_response())
}
